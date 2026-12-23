using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Step of a move of several disks: container stop, one move, restart.</summary>
public enum DiskMoveStepKind
{
    Stop,
    Move,
    Start
}

/// <summary>A step of the job: its kind, and for a move the disk and its target storage.</summary>
public sealed record DiskMoveStep(DiskMoveStepKind Kind, string? Disk = null, string? TargetStorage = null);

/// <summary>
///     Move of several disks of a VM (pure core, tested), shared by the dialog and the API: check
///     of the request (movable disks, different storage that the node has, free space), and the steps of the job, one after the other. A
///     running container does not move its volumes: it is stopped first (if requested), then restarted at the end, even if a
///     move fails.
/// </summary>
public static class DiskMovePlanner
{
    /// <summary>Free space of a node storage (total minus used), never negative.</summary>
    public static long Free(StorageSummary storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return Math.Max(0, storage.Total - storage.Used);
    }

    /// <summary>Bytes that the chosen disks add to a storage (those already there do not count, unknown size: 0).</summary>
    public static long Incoming(string storage, IReadOnlyList<GuestDisk> disks, IReadOnlyList<DiskMoveItem> moves)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(moves);
        return moves.Where(m => m.TargetStorage == storage)
            .Select(m => disks.FirstOrDefault(d => d.Key == m.Disk))
            .Where(d => d is not null && d.Storage != storage)
            .Sum(d => d!.SizeBytes ?? 0);
    }

    /// <summary>The storage receives these bytes on top of what it already holds.</summary>
    public static bool Fits(StorageSummary storage, long incoming) => incoming <= Free(storage);

    /// <summary>The container must be stopped to move its volumes (running).</summary>
    public static bool NeedsStop(GuestType type, bool running) => type == GuestType.Lxc && running;

    /// <summary>
    ///     Reason for refusing the request (null: allowed): no disk, duplicate, unknown or non-movable disk, already on this
    ///     storage, storage absent from the node, insufficient space, running container without consent to stop it.
    /// </summary>
    public static string? Refusal(GuestType type, bool running, string guestName, IReadOnlyList<GuestDisk> disks, IReadOnlyList<StorageSummary> storages,
        MoveDisksRequest request)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(storages);
        ArgumentNullException.ThrowIfNull(request);
        var c = CultureInfo.CurrentCulture;
        if (request.Moves.Count == 0)
            return Messages.Error_Disk_NoMove;
        if (request.Moves.GroupBy(m => m.Disk, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return string.Format(c, Messages.Error_Disk_Twice, twice.Key);
        foreach (var move in request.Moves)
        {
            var disk = disks.FirstOrDefault(d => d.Key == move.Disk);
            if (disk is null)
                return string.Format(c, Messages.Error_Disk_NotFound, move.Disk);
            if (!disk.Movable)
                return string.Format(c, Messages.Error_Disk_NotMovable, move.Disk);
            if (disk.Storage == move.TargetStorage)
                return string.Format(c, Messages.Error_Disk_SameStorage, move.Disk, disk.Storage);
            if (storages.All(s => s.Storage != move.TargetStorage))
                return string.Format(c, Messages.Error_Disk_StorageUnavailable, move.TargetStorage, (storages.Count > 0 ? storages[0].Node : ""));
        }

        foreach (var storage in storages.Where(s => request.Moves.Any(m => m.TargetStorage == s.Storage)).DistinctBy(s => s.Storage))
        {
            var incoming = Incoming(storage.Storage, disks, request.Moves);
            if (!Fits(storage, incoming))
                return string.Format(c, Messages.Error_Disk_TooSmall, storage.Storage, DisplayFormat.Bytes(Free(storage)), DisplayFormat.Bytes(incoming));
        }

        return NeedsStop(type, running) && !request.StopAndRestart ? string.Format(c, Messages.Error_Disk_RunningContainer, guestName) : null;
    }

    /// <summary>Steps of the job: stop (running container), one move per disk in the requested order, restart.</summary>
    public static IReadOnlyList<DiskMoveStep> Steps(GuestType type, bool running, MoveDisksRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stop = NeedsStop(type, running) && request.StopAndRestart;
        var steps = new List<DiskMoveStep>();
        if (stop)
            steps.Add(new DiskMoveStep(DiskMoveStepKind.Stop));
        steps.AddRange(request.Moves.Select(m => new DiskMoveStep(DiskMoveStepKind.Move, m.Disk, m.TargetStorage)));
        if (stop)
            steps.Add(new DiskMoveStep(DiskMoveStepKind.Start));
        return steps;
    }

    /// <summary>
    ///     What the passkey signs for "Move the disks" of a VM or a container: the <see cref="ToolIds.DiskMove" /> job, a single
    ///     action and a single operation, limited to this guest; its steps (snapshots, stop, moves, start) reuse the job number.
    /// </summary>
    public static PasskeyPlan Passkey(GuestType type, int vmId) => PasskeyPlan.ForTool(ToolIds.DiskMove, [PasskeyPlan.GuestTarget(type, vmId)]);
}
