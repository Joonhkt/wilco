using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Short lists of a VM's Summary: four lines at most (Real space, Disks, Network), the rest behind
///     "+ N others · See all", in the order wanted for each card.
/// </summary>
public static class GuestResourceLists
{
    /// <summary>Lines shown by default in a Summary card.</summary>
    public const int MaxShown = 4;

    /// <summary>The first lines (at most <paramref name="max" />) and the number of those left.</summary>
    public static (IReadOnlyList<T> Shown, int Hidden) Split<T>(IReadOnlyList<T> ordered, int max = MaxShown)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var shown = ordered.Take(Math.Max(0, max)).ToList();
        return (shown, ordered.Count - shown.Count);
    }

    /// <summary>Volumes seen by the agent, from fullest to least full (on a tie: by mount point).</summary>
    public static IReadOnlyList<GuestFileSystemDto> FileSystems(IEnumerable<GuestFileSystemDto> volumes)
    {
        ArgumentNullException.ThrowIfNull(volumes);
        return volumes.OrderByDescending(v => v.Percent).ThenBy(v => v.Mount, StringComparer.Ordinal).ToList();
    }

    /// <summary>Data disks in bus order (scsi0, scsi1, scsi10, virtio0…), "scsi2" before "scsi10"; the root disk of a container (rootfs) first.</summary>
    public static IReadOnlyList<GuestDisk> Disks(IEnumerable<GuestDisk> disks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        return disks.Where(GuestFacts.IsDataDisk).OrderBy(d => d.Key == "rootfs" ? 0 : 1).ThenBy(d => Bus(d.Key), StringComparer.Ordinal).ThenBy(d => Index(d.Key)).ToList();
    }

    /// <summary>Old volumes kept after a disk move (unused0, unused1…), in the order of their number.</summary>
    public static IReadOnlyList<GuestDisk> UnusedVolumes(IEnumerable<GuestDisk> disks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        return disks.Where(d => d.IsUnused).OrderBy(d => Index(d.Key)).ToList();
    }

    /// <summary>Network cards: disconnected first, then without an address, then the others; each group in order (net0, net1, net10).</summary>
    public static IReadOnlyList<GuestNetwork> Networks(IEnumerable<GuestNetwork> networks)
    {
        ArgumentNullException.ThrowIfNull(networks);
        return networks
            .OrderBy(n => n.LinkDown ? 0 : string.IsNullOrEmpty(n.Ip) ? 1 : 2)
            .ThenBy(n => Bus(n.Key), StringComparer.Ordinal)
            .ThenBy(n => Index(n.Key))
            .ToList();
    }

    private static string Bus(string key) => key.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');

    private static int Index(string key) =>
        int.TryParse(key.AsSpan(Bus(key).Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : int.MaxValue;
}
