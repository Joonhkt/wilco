using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Pure core of the target storage of the local disks of a migration (<c>with-local-disks=1</c>, <c>targetstorage</c>). Proxmox copies a
///     local disk to the storage of the same name on the target node, or to the one given by <c>targetstorage</c> (a single identifier: all
///     disks go there). A node without the local storage of the source is therefore only refused if it has no possible target storage: active,
///     shared or local to the node, accepting the content of the disks (<c>images</c> for a VM, <c>rootdir</c> for a container).
///     Proxmox copies a <b>running</b> VM to any type of storage (drive-mirror), but a <b>stopped</b> VM only to a
///     storage of the same type as the source (zfspool to zfspool: a ZFS cannot be exported to NFS, nor to RBD).
/// </summary>
/// <summary>A VM with local disks leaving for <paramref name="Target" /> (destination storages to choose).</summary>
internal sealed record ArrivalMove(string Target, int VmId, bool Running, IReadOnlyList<string> LocalStorages, long LocalDiskTotal);

internal static class MigrationStorageRules
{
    /// <summary>Storages of the local disks to copy ("local-zfs:vm-100-disk-0" → "local-zfs"): neither unused disk, nor CD drive.</summary>
    public static IReadOnlyList<string> LocalStorageIds(IEnumerable<PveLocalDisk>? disks) =>
        (disks ?? [])
        .Where(d => d.IsUnused != 1 && d.Cdrom != 1 && d.VolId is { } volId && volId.Contains(':', StringComparison.Ordinal))
        .Select(d => d.VolId![..d.VolId!.IndexOf(':', StringComparison.Ordinal)])
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>
    ///     ISOs mounted from a non-shared storage (CD drive in "local_disks", excluding cloud-init): Proxmox refuses the migration as long
    ///     as they are there ("can't migrate local cdrom drive"); "Remove the CD then migrate" of maintenance.
    /// </summary>
    public static IReadOnlyList<string> LocalCds(IEnumerable<PveLocalDisk>? disks) =>
        [.. (disks ?? [])
            .Where(d => d.Cdrom == 1 && d.IsUnused != 1 && d.VolId is { } volId && volId.Contains(':', StringComparison.Ordinal)
                        && !volId.Contains("cloudinit", StringComparison.Ordinal))
            .Select(d => d.VolId!)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Snapshots that cover a local disk (neither CD drive, nor RAM state): Proxmox then refuses to copy the disk live
    ///     ("online storage migration not possible if non-replicated snapshot exists"), and to another type of storage.
    /// </summary>
    public static IReadOnlyList<string> Snapshots(IEnumerable<PveLocalDisk>? disks) =>
        (disks ?? [])
        .Where(d => d.Cdrom != 1 && d.IsVmState != 1 && d.ReferencedInSnapshot is not null)
        .SelectMany(d => d.ReferencedInSnapshot!.Keys)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToList();

    /// <summary>
    ///     Migration refused because of a snapshot on a local disk: running VM (live copy), or storage that cannot send its snapshots
    ///     (<see cref="SnapshotsStuck" />). Otherwise a stopped VM leaves with them: it only goes to a storage of the same type.
    /// </summary>
    public static bool SnapshotsBlock(IReadOnlyList<string> snapshots, bool running, bool stuck = false) =>
        snapshots.Count > 0 && (running || stuck);

    /// <summary>
    ///     A local disk with a snapshot on a storage whose snapshots Proxmox cannot move, even with a stopped VM and to a storage of the
    ///     same type: "non-migratable snapshot exists" (QemuMigrate.pm of Proxmox 9.2: seen on local-lvm, towards local-lvm as well as
    ///     towards a shared storage). Only ZFS, raw btrfs and qcow2 files get through. A storage whose type is not known, or a
    ///     qcow2 (which may be a volume chain, which the plan does not see), is not declared blocked: Proxmox decides.
    /// </summary>
    public static bool SnapshotsStuck(IEnumerable<PveLocalDisk>? disks, string node, IReadOnlyList<StorageSummary> storages) =>
        (disks ?? [])
        .Any(d => d.Cdrom != 1 && d.IsVmState != 1 && d.ReferencedInSnapshot is { Count: > 0 } && KeepsSnapshotsHere(d, node, storages));

    /// <summary>Volume on a storage whose snapshots Proxmox cannot send to another node (everything but ZFS, btrfs and qcow2); unknown type: no, Proxmox decides.</summary>
    public static bool KeepsSnapshotsHere(PveLocalDisk disk, string node, IReadOnlyList<StorageSummary> storages)
    {
        if (disk.VolId is not { } volId || !volId.Contains(':', StringComparison.Ordinal))
            return false;
        var storage = volId[..volId.IndexOf(':', StringComparison.Ordinal)];
        var type = storages.FirstOrDefault(s => s.Node == node && s.Storage == storage)?.Type;
        return !string.IsNullOrEmpty(type)
               && !(type == "zfspool" || volId.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase) || type == "btrfs");
    }

    /// <summary>Blocking snapshots all accepted for deletion (none forgotten); none blocking: false, there is nothing to delete.</summary>
    public static bool CoversSnapshots(IReadOnlyList<string> blocking, IReadOnlyList<string>? accepted) =>
        blocking.Count > 0 && accepted is { Count: > 0 } && blocking.All(s => accepted.Contains(s, StringComparer.Ordinal));

    /// <summary>Types of the source storages (a storage has the same type on all nodes); an unknown type is ignored.</summary>
    public static IReadOnlyList<string> SourceTypes(IEnumerable<string> localStorages, IReadOnlyList<StorageSummary> storages) =>
        localStorages.Select(id => TypeOf(id, storages)).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Storages of the local disks missing (or inactive) on the node: they need to be given a target storage.</summary>
    public static IReadOnlyList<string> Missing(string node, IReadOnlyList<string> localStorages, IReadOnlyList<StorageSummary> storages) =>
        localStorages.Where(id => !storages.Any(s => s.Node == node && s.Storage == id && s.Active)).ToList();

    /// <summary>
    ///     Possible target storages on the node (shared and local, active, with the wanted content), freest first. Stopped VM:
    ///     <paramref name="onlyTypes" /> (types of the source storages) keeps only the storages of these types; null or empty: all.
    /// </summary>
    public static IReadOnlyList<string> Targets(string node, IReadOnlyList<StorageSummary> storages, string content, IReadOnlyCollection<string>? onlyTypes = null) =>
        Candidates(node, storages, content, onlyTypes).Select(s => s.Storage).ToList();

    /// <summary>
    ///     Storage chosen by default when nothing is requested, null when the storages of the local disks are all on the node (Proxmox then
    ///     keeps the same storage) or none is possible. Running VM: Ceph (<c>rbd</c>) first, then another shared storage, then a
    ///     local one of the same type as the source, then the rest, the freest at equal rank. Stopped VM: the freest of the same type as the
    ///     missing storage; if the types differ, a "source:target,…" map (<c>targetstorage</c> format).
    /// </summary>
    public static string? DefaultTarget(string node, IReadOnlyList<string> localStorages, IReadOnlyList<StorageSummary> storages, string content,
        bool running = true)
    {
        var missing = Missing(node, localStorages, storages);
        if (missing.Count == 0)
            return null;
        if (running)
        {
            var types = SourceTypes(localStorages, storages);
            return Candidates(node, storages, content, null)
                .OrderBy(s => Rank(s, types)).Select(s => s.Storage).FirstOrDefault();
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var id in missing)
        {
            if (TargetOfSameType(node, id, storages, content) is not { } target)
                return null;
            map[id] = target;
        }

        return TargetStorageValue(map, localStorages, null);
    }

    /// <summary>
    ///     The node can receive the local disks: their storages are there, or a target storage is possible there (stopped VM: of the same type
    ///     as each missing storage).
    /// </summary>
    public static bool CanReceive(string node, IReadOnlyList<string> localStorages, IReadOnlyList<StorageSummary> storages, string content,
        bool running = true)
    {
        var missing = Missing(node, localStorages, storages);
        return missing.Count == 0
               || (running ? Targets(node, storages, content).Count > 0 : missing.All(id => TargetOfSameType(node, id, storages, content) is not null));
    }

    /// <summary>The possible target storages of the node (<see cref="Targets" />), with their space and sharing, in the same order.</summary>
    public static IReadOnlyList<StorageSummary> Choices(string node, IReadOnlyList<StorageSummary> storages, string content,
        IReadOnlyCollection<string>? onlyTypes = null) =>
        Candidates(node, storages, content, onlyTypes);

    /// <summary>
    ///     VM under HA: Proxmox hands the move to the HA manager, which ignores <c>targetstorage</c> and copies each local disk to the storage of
    ///     the same name. True: the move would not do what was asked (another storage chosen, or a storage missing on the target).
    /// </summary>
    public static bool HaIgnoresChoice(IReadOnlyList<string> localStorages, IReadOnlyList<string> missing, string? chosen, IReadOnlyDictionary<string, string>? map)
    {
        ArgumentNullException.ThrowIfNull(localStorages);
        ArgumentNullException.ThrowIfNull(missing);
        return missing.Count > 0 || localStorages.Any(s => (map?.GetValueOrDefault(s) ?? TextRules.NullIfBlank(chosen) ?? s) != s);
    }

    /// <summary>
    ///     Destination storage of the local disks (<c>targetstorage</c>), never chosen by default: the requested map (completed for
    ///     the storages missing on the target), otherwise the requested identifier, otherwise the evacuation's target. Without a local disk, or
    ///     with all storages present on the target (Proxmox keeps the same), null. <c>Unchosen</c>: a storage is missing on the target and nothing is chosen.
    /// </summary>
    public static (string? Value, bool Unchosen) Arrival(IReadOnlyList<string> localStorages, IReadOnlyList<string> missingOnTarget, string? requested,
        IReadOnlyDictionary<string, string>? map, string? evacuationTarget)
    {
        if (localStorages.Count == 0)
            return (null, false);
        if (map is { Count: > 0 })
            return missingOnTarget.All(map.ContainsKey) ? (TargetStorageValue(map, localStorages, null), false) : (null, true);
        if (!string.IsNullOrWhiteSpace(requested))
            return (requested, false);
        return evacuationTarget is not null ? (evacuationTarget, false) : (null, missingOnTarget.Count > 0);
    }

    /// <summary>
    ///     Evacuation (maintenance): the destination storage chosen for the target node only applies to the VMs that can receive it; a VM
    ///     that cannot (stopped VM, storage of another type) and whose local storages are all present on the target keeps them
    ///     (null: no <c>targetstorage</c>), instead of a refusal. Outside evacuation, or source storage missing on the target: the request as is.
    /// </summary>
    public static string? EvacuationArrival(string? requested, bool evacuate, IReadOnlyCollection<string> possible, IReadOnlyCollection<string> missingOnTarget) =>
        evacuate && !string.IsNullOrWhiteSpace(requested) && missingOnTarget.Count == 0 && !possible.Contains(requested, StringComparer.Ordinal) ? null : requested;

    /// <summary>
    ///     Readable destination storage(s) of a migration: the targets of <c>targetstorage</c> ("a:x,b:y" → "x, y"), or the local
    ///     storages kept on the target; null without a local disk.
    /// </summary>
    public static string? ArrivalText(string? targetStorage, IReadOnlyList<string> localStorages)
    {
        if (localStorages.Count == 0)
            return null;
        if (string.IsNullOrWhiteSpace(targetStorage))
            return string.Join(", ", localStorages);
        return string.Join(", ", targetStorage.Split(',').Select(p => p.Contains(':', StringComparison.Ordinal) ? p[(p.IndexOf(':', StringComparison.Ordinal) + 1)..] : p)
            .Distinct(StringComparer.Ordinal));
    }

    /// <summary>Label of a migration (task, audit, banner): "Migration of X to N", plus ", disks on S" if there are local disks.</summary>
    public static string TaskLabel(string guest, string node, string? arrival) =>
        F(Messages.Task_Migrate, guest, node)
        + (arrival is null ? "" : F(Messages.Migration_DisksOn, arrival));

    /// <summary>Storages proposed for the local disks of a bulk migration: possible targets of the node that have room for <paramref name="bytes" />.</summary>
    public static IReadOnlyList<StorageSummary> FittingChoices(string node, IReadOnlyList<StorageSummary> storages, long bytes) =>
        [.. Choices(node, storages, "images").Where(s => DiskMovePlanner.Fits(s, bytes))];

    /// <summary>
    ///     Target nodes that receive VMs with local disks whose storage they lack: possible storages with room for all these disks
    ///     (stopped VM: of the same type as its own). The person chooses in the launch window: maintenance of a node,
    ///     of the cluster, network card alignment.
    /// </summary>
    public static IReadOnlyList<ArrivalChoiceDto> ArrivalChoices(IEnumerable<ArrivalMove> moves, IReadOnlyList<StorageSummary> storages) =>
    [
        .. moves.Where(m => m.LocalStorages.Count > 0 && Missing(m.Target, m.LocalStorages, storages).Count > 0)
            .DistinctBy(m => (m.Target, m.VmId))
            .GroupBy(m => m.Target, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ArrivalChoiceDto
            {
                Node = g.Key, VmIds = [.. g.Select(m => m.VmId)],
                Storages =
                [
                    .. FittingChoices(g.Key, storages, g.Sum(m => m.LocalDiskTotal))
                        .Where(s => g.All(m => m.Running || SourceTypes(m.LocalStorages, storages).Contains(s.Type)))
                ]
            })
    ];

    /// <summary>First target node whose destination storage is missing or is not one of its own; null: everything is chosen (the API revalidates).</summary>
    public static string? MissingArrival(IReadOnlyList<ArrivalChoiceDto> choices, IReadOnlyDictionary<string, string> arrivals) =>
        choices.FirstOrDefault(c => !c.Storages.Any(s => s.Storage == arrivals.GetValueOrDefault(c.Node)))?.Node;

    /// <summary>
    ///     RAM reserve of a migration requested by a person (public API, bulk): that of placements, or none only with the
    ///     explicit "Migrate anyway" flag; the real RAM of the node always limits (<c>Fits</c> without reserve).
    /// </summary>
    public static MigrateReserve UserReserve(bool overrideReserve) => overrideReserve ? MigrateReserve.None : MigrateReserve.Placement;

    /// <summary>Audit note of a migration without reserve: "; RAM reserve exceeded: 92 % expected", empty otherwise.</summary>
    public static string ReserveNote(MigrateReserve reserve, double memUsageAfter) =>
        reserve is MigrateReserve.None or MigrateReserve.GuardRail ? string.Format(CultureInfo.InvariantCulture, "; réserve de RAM outrepassée : {0:0} % prévu", memUsageAfter * 100) : "";

    /// <summary>Bytes of the local disks copied (neither unused, nor CD drive).</summary>
    public static long LocalBytes(IEnumerable<PveLocalDisk>? disks) =>
        disks?.Where(d => d.IsUnused != 1 && d.Cdrom != 1 && d.VolId is not null).Sum(d => d.Size ?? 0) ?? 0;

    /// <summary>
    ///     Value of <c>targetstorage</c> for a "source storage → target" map: null without a map (nor default choice); a single identifier
    ///     when all local storages go to the same one; otherwise "source:target,…" (Proxmox format). A local storage missing from the map
    ///     takes <paramref name="fallback" /> (default choice of the node), or stays the same if there is none.
    /// </summary>
    public static string? TargetStorageValue(IReadOnlyDictionary<string, string>? map, IReadOnlyList<string> localStorages, string? fallback)
    {
        if (map is null || map.Count == 0)
            return fallback;
        var pairs = localStorages.Select(source => (Source: source, Target: map.GetValueOrDefault(source) ?? fallback ?? source)).ToList();
        if (pairs.Count == 0)
            return null;
        return pairs.Select(p => p.Target).Distinct(StringComparer.Ordinal).Count() == 1
            ? pairs[0].Target
            : string.Join(',', pairs.Select(p => $"{p.Source}:{p.Target}"));
    }

    /// <summary>
    ///     Shared disks to move to the target after the migration ("Also migrate the disks"): readable refusal, otherwise null. A disk
    ///     must exist, be movable, not be the TPM state of a VM that runs (Proxmox would refuse it, once the snapshots are deleted and the VM
    ///     migrated), not be local (the migration already copies it), not already be on the targeted storage; that storage must exist on the
    ///     target and have room (shared disks, plus the local ones the map sends there).
    /// </summary>
    public static string? SharedMovesRefusal(IReadOnlyList<GuestDisk> disks, IReadOnlyList<string> localStorages, string targetNode,
        IReadOnlyList<string> targetStorages, IReadOnlyList<DiskMoveItem> moves, IReadOnlyList<StorageSummary> targetChoices,
        IReadOnlyDictionary<string, string>? storageMap, bool running)
    {
        if (moves.Count == 0)
            return Messages.Error_Migration_MovesNone;
        foreach (var move in moves)
        {
            if (disks.FirstOrDefault(d => d.Key == move.Disk) is not { } disk)
                return F(Messages.Error_Disk_NotFound, move.Disk);
            if (!disk.Movable)
                return F(Messages.Error_Disk_NotMovable, move.Disk);
            if (GuestFacts.TpmInUse(disk, running))
                return F(Messages.Error_Disk_TpmRunning, move.Disk);
            if (disk.Storage is { } storage && localStorages.Contains(storage, StringComparer.Ordinal))
                return F(Messages.Error_Migration_MoveLocalDisk, move.Disk);
            if (disk.Storage == move.TargetStorage)
                return F(Messages.Error_Disk_SameStorage, move.Disk, move.TargetStorage);
            if (!targetStorages.Contains(move.TargetStorage, StringComparer.Ordinal))
            {
                return F(Messages.Error_Migration_TargetStorage, move.TargetStorage, targetNode,
                    ObjectList.Block(targetStorages));
            }
        }

        if (moves.DistinctBy(m => m.Disk, StringComparer.Ordinal).Count() != moves.Count)
            return Messages.Error_Validation_Data;

        foreach (var storage in targetChoices.Where(s => moves.Any(m => m.TargetStorage == s.Storage)))
        {
            var incoming = DiskMovePlanner.Incoming(storage.Storage, disks, moves)
                           + disks.Where(d => d.Storage is { } source && localStorages.Contains(source, StringComparer.Ordinal)
                                              && storageMap?.GetValueOrDefault(source) == storage.Storage)
                               .Sum(d => d.SizeBytes ?? 0);
            if (!DiskMovePlanner.Fits(storage, incoming))
            {
                return F(Messages.Error_Disk_TooSmall, storage.Storage, DisplayFormat.Bytes(DiskMovePlanner.Free(storage)),
                    DisplayFormat.Bytes(incoming));
            }
        }

        return null;
    }

    private static List<StorageSummary> Candidates(string node, IReadOnlyList<StorageSummary> storages, string content, IReadOnlyCollection<string>? onlyTypes) =>
        storages.Where(s => s.Node == node && s.Active && s.Accepts(content) && (onlyTypes is not { Count: > 0 } || onlyTypes.Contains(s.Type, StringComparer.Ordinal)))
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderByDescending(s => s.Total - s.Used)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .ToList();

    /// <summary>The freest of the node's storages that have the type of the source storage (stopped VM); unknown type: the freest of all.</summary>
    private static string? TargetOfSameType(string node, string source, IReadOnlyList<StorageSummary> storages, string content)
    {
        var type = TypeOf(source, storages);
        return Candidates(node, storages, content, type.Length == 0 ? null : [type]).Select(s => s.Storage).FirstOrDefault();
    }

    private static string TypeOf(string id, IReadOnlyList<StorageSummary> storages) =>
        storages.Where(s => s.Storage == id && !string.IsNullOrEmpty(s.Type)).Select(s => s.Type).FirstOrDefault() ?? "";

    /// <summary>Rank of a target storage for a running VM: Ceph, other shared, local of the source type, the rest.</summary>
    private static int Rank(StorageSummary storage, IReadOnlyCollection<string> sourceTypes) =>
        storage is { Shared: true, Type: "rbd" } ? 0 : storage.Shared ? 1 : sourceTypes.Contains(storage.Type, StringComparer.Ordinal) ? 2 : 3;
}
