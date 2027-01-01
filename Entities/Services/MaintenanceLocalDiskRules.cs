using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What becomes of a VM during the maintenance of all nodes, as far as its local disks are concerned.</summary>
public enum MaintenanceLocalDiskOutcome
{
    /// <summary>It leaves (local disks copied if any), then comes back like the other VMs.</summary>
    Migrate,

    /// <summary>Left on its server and cleanly shut down before the server restarts, powered back on at its return, without a question.</summary>
    ShutDown,

    /// <summary>Stopped: it stays where it is.</summary>
    Stay,

    /// <summary>Running, left on its server which stays on ("Move only"): it is not shut down.</summary>
    StayRunning,

    /// <summary>Blocked for another reason (lock, RAM, device): the three-choice question remains asked.</summary>
    Ask
}

/// <summary>
///     VMs on a local disk, maintenance of all nodes, pure core, tested: the choice made at launch ("Migrate them with their
///     disks" or "Leave them and shut them down") applies without a question; a locked VM keeps the question (a shutdown would wait for it).
/// </summary>
public static class MaintenanceLocalDiskRules
{
    /// <summary>Left on its server by the choice "Leave them and shut them down": a local disk, without a lock.</summary>
    public static bool Stays(bool hasLocalDisk, bool locked, MaintenanceLocalDisks choice) =>
        choice == MaintenanceLocalDisks.Shutdown && hasLocalDisk && !locked;

    /// <summary>
    ///     The server stays on (no update, restart or shutdown: "Move only"): a VM left in place has
    ///     no reason to be shut down.
    /// </summary>
    public static bool KeepsServerUp(MaintenanceOperations operations) =>
        (operations & (MaintenanceOperations.Update | MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) == 0;

    /// <summary>Running VM left on its server by the choice, when the server stays on: it stays running, without a question.</summary>
    public static bool KeptRunning(bool stays, bool running, MaintenanceOperations operations) => stays && running && KeepsServerUp(operations);

    /// <param name="hasLocalDisk">At least one disk on a local storage.</param>
    /// <param name="running">Running.</param>
    /// <param name="locked">Lock set by Proxmox (backup in progress).</param>
    /// <param name="blockedOtherwise">Cannot leave for another reason (RAM, device, snapshot).</param>
    /// <param name="choice">Choice made at launch.</param>
    /// <param name="serverKeepsUp">The server stays on ("Move only"): a left VM is not shut down.</param>
    public static MaintenanceLocalDiskOutcome Decide(bool hasLocalDisk, bool running, bool locked, bool blockedOtherwise, MaintenanceLocalDisks choice,
        bool serverKeepsUp = false)
    {
        if (Stays(hasLocalDisk, locked, choice))
            return !running ? MaintenanceLocalDiskOutcome.Stay : serverKeepsUp ? MaintenanceLocalDiskOutcome.StayRunning : MaintenanceLocalDiskOutcome.ShutDown;
        if (locked || blockedOtherwise)
            return running ? MaintenanceLocalDiskOutcome.Ask : MaintenanceLocalDiskOutcome.Stay;
        return MaintenanceLocalDiskOutcome.Migrate;
    }

    /// <summary>Known choice (the API revalidates the request).</summary>
    public static bool IsValid(MaintenanceLocalDisks choice) => Enum.IsDefined(choice);

    /// <summary>One gibibyte (the threshold of the setting is in GB).</summary>
    public const long Gib = 1L << 30;

    /// <summary>Default choice: migrated if its local disks are at most the threshold, left and shut down beyond.</summary>
    public static MaintenanceLocalDisks DefaultChoice(long totalBytes, long migrateMaxBytes) =>
        totalBytes <= migrateMaxBytes ? MaintenanceLocalDisks.Migrate : MaintenanceLocalDisks.Shutdown;

    /// <summary>Choice of a VM: the person's (if valid), otherwise the default from the threshold.</summary>
    public static MaintenanceLocalDisks Choice(int vmId, long totalBytes, IReadOnlyDictionary<int, MaintenanceLocalDisks>? chosen, long migrateMaxBytes) =>
        chosen is not null && chosen.TryGetValue(vmId, out var choice) && IsValid(choice) ? choice : DefaultChoice(totalBytes, migrateMaxBytes);

    /// <summary>
    ///     VMs left and shut down, or whose disk is moved, that the plan shown (<paramref name="seen" />) did not announce with this same fate: appeared
    ///     since, grown beyond the threshold, or another VM under the number. "web (101)", none if nothing was given to compare.
    /// </summary>
    public static IReadOnlyList<string> Unseen(IReadOnlyList<ClusterLocalDiskGuestDto>? seen, IEnumerable<ClusterLocalDiskGuestDto> now) =>
        seen is null ? []
        : [.. now.Where(g => g.Choice != MaintenanceLocalDisks.Migrate
                             && !seen.Any(s => s.VmId == g.VmId && s.Name == g.Name && s.Choice == g.Choice && s.MoveStorage == g.MoveStorage))
            .Select(g => $"{g.Name} ({g.VmId})")];

    /// <summary>VMs of the request that are unknown or without a local disk: ignored (noted in the log).</summary>
    public static IReadOnlyList<int> Ignored(IReadOnlyDictionary<int, MaintenanceLocalDisks> chosen, IEnumerable<int> localDiskVmIds)
    {
        var known = localDiskVmIds.ToHashSet();
        return [.. chosen.Keys.Where(id => !known.Contains(id)).Order()];
    }

    /// <summary>
    ///     Line of the job log and the audit: "VM sur disque local : migrées", "… : laissées et éteintes", or both lists;
    ///     plus the ignored VMs, and the chosen storages that no longer had room (<see cref="Replaced" />): stated, never silently replaced.
    /// </summary>
    public static string Line(IReadOnlyList<string> migrated, IReadOnlyList<string> shutDown, IReadOnlyList<int> ignored, IReadOnlyList<string>? moved = null,
        IReadOnlyList<string>? replaced = null)
    {
        moved ??= [];
        var line = (migrated.Count, shutDown.Count) switch
        {
            (0, 0) when moved.Count > 0 => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_Moved, ObjectList.Block(moved)),
            (0, 0) => Messages.Maintenance_LocalDisks_None,
            (_, 0) => Messages.Maintenance_LocalDisks_Migrate,
            (0, _) => Messages.Maintenance_LocalDisks_Shutdown,
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_Mixed, ObjectList.Block(migrated), ObjectList.Block(shutDown))
        };
        if (moved.Count > 0 && (migrated.Count > 0 || shutDown.Count > 0))
            line += string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_MovedMore, ObjectList.Block(moved));
        if (replaced is { Count: > 0 })
            line += string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_ReplacedMore, ObjectList.Block(replaced));
        return ignored.Count == 0
            ? line
            : line + string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_Ignored, ObjectList.Block(ignored));
    }

    /// <summary>
    ///     Chosen storage that no longer has room at launch: "vm (101) : nfs1 → ceph" (replaced by the default), or "vm (101) :
    ///     nfs1 → laissée" (no safe storage: the VM stays on its node).
    /// </summary>
    public static string Replaced(string guest, string chosen, string? storage) =>
        string.Format(CultureInfo.CurrentCulture, storage is null ? Messages.Maintenance_LocalDisks_ReplacedLeft : Messages.Maintenance_LocalDisks_Replaced, guest,
            chosen, storage);

    /// <summary>
    ///     Shared storages where the local disk of a stopped VM can be moved (active on its node, accepting VM disks): Ceph
    ///     (<c>rbd</c>) first, then the one with most free space. A storage is "safe" when the disks (<paramref name="needed" />) fit in its free
    ///     space (margin of <see cref="DiskMovePlanner.Fits" />) once the bytes already planned for other VMs (<paramref name="reserved" />)
    ///     are removed; otherwise it is greyed out, with the reason.
    /// </summary>
    public static IReadOnlyList<ClusterDiskTargetDto> DiskTargets(IReadOnlyList<StorageSummary> shared, long needed, IReadOnlyDictionary<string, long>? reserved = null) =>
        [
            .. shared.Where(s => s.Shared && s.Active)
                .OrderBy(s => s.Type == "rbd" ? 0 : 1).ThenByDescending(DiskMovePlanner.Free).ThenBy(s => s.Storage, StringComparer.Ordinal)
                .Select(s =>
                {
                    var free = Math.Max(0, DiskMovePlanner.Free(s) - (reserved?.GetValueOrDefault(s.Storage) ?? 0));
                    var safe = needed <= free;
                    return new ClusterDiskTargetDto
                    {
                        Storage = s.Storage, Type = s.Type, Free = free, Safe = safe,
                        Reason = safe ? null : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_LocalDisks_NoRoom, DisplayFormat.Bytes(free), DisplayFormat.Bytes(needed))
                    };
                })
        ];

    /// <summary>Storage ticked by default: Ceph (<c>rbd</c>) when room there is safe, otherwise none (the VM is left on its node).</summary>
    public static string? DefaultMoveStorage(IReadOnlyList<ClusterDiskTargetDto> targets) =>
        targets.FirstOrDefault(t => t is { Type: "rbd", Safe: true })?.Storage;

    /// <summary>
    ///     Storage where the disk is to be moved, according to the person's choice: "move" with a safe storage from the list → that storage;
    ///     "move" without a storage (or unknown, or without room) → the default; "leave" → none. No choice: the default.
    /// </summary>
    public static string? MoveStorage(IReadOnlyList<ClusterDiskTargetDto> targets, MaintenanceLocalDisks? choice, string? storage)
    {
        if (choice is MaintenanceLocalDisks.Migrate or MaintenanceLocalDisks.Shutdown)
            return null;
        return storage is not null && targets.Any(t => t.Storage == storage && t.Safe) ? storage : DefaultMoveStorage(targets);
    }

    /// <summary>Stopped VM that can have its disk moved: its size and the shared storages of its node.</summary>
    public sealed record MoveCase(int VmId, long Needed, IReadOnlyList<StorageSummary> Shared);

    /// <summary>
    ///     Resolved choice of a stopped VM: the retained storage (null: left on its node) and the offered list; <paramref name="Replaced" />:
    ///     the storage chosen by the person, when it no longer has room and another one (or none) is retained instead.
    /// </summary>
    public sealed record MovePlan(string? Storage, IReadOnlyList<ClusterDiskTargetDto> Targets, string? Replaced = null);

    /// <summary>
    ///     Choice of each stopped VM, in the given order (the largest first): the room taken by a VM is removed from the following ones, so
    ///     that two disks do not compete for the same "safe" room.
    /// </summary>
    public static IReadOnlyDictionary<int, MovePlan> ResolveMoves(IEnumerable<MoveCase> cases, IReadOnlyDictionary<int, MaintenanceLocalDisks>? choices,
        IReadOnlyDictionary<int, string>? storages)
    {
        var reserved = new Dictionary<string, long>(StringComparer.Ordinal);
        var plans = new Dictionary<int, MovePlan>();
        foreach (var item in cases)
        {
            var targets = DiskTargets(item.Shared, item.Needed, reserved);
            MaintenanceLocalDisks? choice = choices is not null && choices.TryGetValue(item.VmId, out var c) && IsValid(c) ? c : null;
            var chosen = storages?.GetValueOrDefault(item.VmId);
            var storage = MoveStorage(targets, choice, chosen);
            if (storage is not null)
                reserved[storage] = reserved.GetValueOrDefault(storage) + item.Needed;
            var replaced = choice is not (MaintenanceLocalDisks.Migrate or MaintenanceLocalDisks.Shutdown) && chosen is not null && chosen != storage ? chosen : null;
            plans[item.VmId] = new MovePlan(storage, targets, replaced);
        }

        return plans;
    }
}
