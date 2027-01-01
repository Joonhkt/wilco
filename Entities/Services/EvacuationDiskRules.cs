using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the local disks of an evacuation: at evacuation, a local disk goes to a shared storage of the target;
///     its origin storage is noted, and "Bring back" returns it there if it still exists on the node, active, and has the room. Otherwise the
///     disk stays where it is, with the reason (never a job failure).
/// </summary>
public static partial class EvacuationDiskRules
{
    /// <summary>Line of a migration log: volume copied, and its name on the target ("volume 'local-lvm:vm-1' is 'ceph-vm:vm-1' on the target").</summary>
    [GeneratedRegex(@"volume '(?<from>[^':]+):[^']+' is '(?<to>[^']+)' on the target", RegexOptions.CultureInvariant)]
    private static partial Regex CopiedVolume();

    /// <summary>
    ///     Local disks that a finished migration copied to another storage, with their original one: read in its log (<paramref name="log" />) and
    ///     recognized among the current disks by their volume. A disk moved again since is not recognized: it stays where it is.
    /// </summary>
    public static IReadOnlyList<EvacuatedDisk> Copied(IEnumerable<string> log, IEnumerable<GuestDisk> now)
    {
        ArgumentNullException.ThrowIfNull(log);
        var from = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var match in log.Select(l => CopiedVolume().Match(l)).Where(m => m.Success))
            from[match.Groups["to"].Value] = match.Groups["from"].Value;
        return [.. (now ?? []).Where(d => d.Storage is not null && from.TryGetValue(d.VolumeId, out var origin) && origin != d.Storage)
            .Select(d => new EvacuatedDisk(d.Key, from[d.VolumeId]))];
    }

    /// <summary>Movable disks of the VM on a local storage of its node (not shared): those the evacuation will copy.</summary>
    public static IReadOnlyList<EvacuatedDisk> Local(IEnumerable<GuestDisk> disks, string node, IReadOnlyList<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(disks);
        ArgumentNullException.ThrowIfNull(storages);
        return disks.Where(d => d is { Movable: true, Storage: { } storage } && storages.Any(s => s.Node == node && s.Storage == storage && !s.Shared))
            .Select(d => new EvacuatedDisk(d.Key, d.Storage!))
            .ToList();
    }

    /// <summary>Bytes of the local disks of the VM (non-shared storage of its node), by storage: what a migration will copy.</summary>
    public static IReadOnlyDictionary<string, long> LocalBytes(IEnumerable<GuestDisk> disks, string node, IReadOnlyList<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var all = disks.ToList();
        return Local(all, node, storages).GroupBy(d => d.Storage, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(d => all.First(x => x.Key == d.Disk).SizeBytes ?? 0), StringComparer.Ordinal);
    }

    /// <summary>
    ///     Return of VMs with local disks to <paramref name="target" />: their disks arrive on the storage
    ///     of the same name on the target, which must have the room, like the RAM. VMs are taken in order: a VM that fits takes its room,
    ///     the next one sees what is left. Returns the shortfall of each VM that does not fit; storage shared or absent from the target: nothing to
    ///     check here (the migration says it).
    /// </summary>
    public static IReadOnlyDictionary<int, ReturnRoomShortfall> ReturnRoom(IEnumerable<(int VmId, IReadOnlyDictionary<string, long> LocalBytes)> vms,
        string target, IReadOnlyList<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(vms);
        ArgumentNullException.ThrowIfNull(storages);
        var claimed = new Dictionary<string, long>(StringComparer.Ordinal);
        var result = new Dictionary<int, ReturnRoomShortfall>();
        foreach (var (vmId, bytes) in vms)
        {
            ReturnRoomShortfall? missing = null;
            foreach (var (storage, needed) in bytes.Where(b => b.Value > 0).OrderBy(b => b.Key, StringComparer.Ordinal))
            {
                if (storages.FirstOrDefault(s => s.Node == target && s.Storage == storage && !s.Shared) is not { } arrival)
                    continue;
                var free = Math.Max(0, DiskMovePlanner.Free(arrival) - claimed.GetValueOrDefault(storage));
                if (needed > free)
                {
                    missing = new ReturnRoomShortfall(storage, free, needed);
                    break;
                }
            }

            if (missing is not null)
            {
                result[vmId] = missing;
                continue;
            }

            foreach (var (storage, needed) in bytes)
                claimed[storage] = claimed.GetValueOrDefault(storage) + needed;
        }

        return result;
    }

    /// <summary>Disks noted before the evacuation that are no longer on their storage afterwards (copied elsewhere): those to send back at return.</summary>
    public static IReadOnlyList<EvacuatedDisk> Moved(IReadOnlyList<EvacuatedDisk> before, IEnumerable<GuestDisk> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        var now = (after ?? []).ToList();
        return before.Where(o => now.FirstOrDefault(d => d.Key == o.Disk) is { Storage: { } storage } && storage != o.Storage).ToList();
    }

    /// <summary>
    ///     Return of an evacuated disk to <paramref name="node" />: already on its origin storage, to send back there (storage present on the
    ///     node, active, which accepts disks and has the room), or to leave with the reason. Null: the disk no longer exists (removed since).
    /// </summary>
    public static EvacuatedDiskPlan? Plan(EvacuatedDisk disk, IEnumerable<GuestDisk> current, string node, IReadOnlyList<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(storages);
        if ((current ?? []).FirstOrDefault(d => d.Key == disk.Disk) is not { Storage: { } from } now)
            return null;
        if (from == disk.Storage)
            return new EvacuatedDiskPlan(disk.Disk, from, disk.Storage, EvacuatedDiskVerdict.Back);

        var origin = storages.FirstOrDefault(s => s.Node == node && s.Storage == disk.Storage && s.Active
                                                  && s.Accepts("images"));
        if (origin is null)
            return Leave(disk, from, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_Missing, disk.Storage, node));
        var size = now.SizeBytes ?? 0;
        if (!DiskMovePlanner.Fits(origin, size))
        {
            return Leave(disk, from, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_DiskBack_NoRoom, disk.Storage,
                DisplayFormat.Bytes(DiskMovePlanner.Free(origin)), DisplayFormat.Bytes(size)));
        }

        return now.Movable
            ? new EvacuatedDiskPlan(disk.Disk, from, disk.Storage, EvacuatedDiskVerdict.Move)
            : Leave(disk, from, string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotMovable, disk.Disk));
    }

    private static EvacuatedDiskPlan Leave(EvacuatedDisk disk, string from, string reason) =>
        new(disk.Disk, from, disk.Storage, EvacuatedDiskVerdict.Leave, reason);
}
