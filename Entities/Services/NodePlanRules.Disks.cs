using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

public static partial class NodePlanRules
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Type of a physical disk as written: HDD, SSD, NVMe, USB, or "disk" if Proxmox does not say.</summary>
    public static string DiskKind(string? type) => type switch
    {
        "hdd" => "HDD",
        "ssd" => "SSD",
        "nvme" => "NVMe",
        "usb" => "USB",
        _ => Messages.Node_Disk_Generic
    };

    /// <summary>
    ///     Size of a disk in the unit of the rest of the application (binary, like the disks table and the storages):
    ///     2,000,398,934,016 bytes make "1.8 TB", 500,107,862,016 "465.8 GB"; unknown: "?".
    /// </summary>
    public static string DiskSize(long bytes) => bytes > 0 ? DisplayFormat.Bytes(bytes) : "?";

    /// <summary>
    ///     Disk marked <c>osd.N</c> while that OSD is not (or no longer) in Ceph for this node: leftover of a removed OSD, to clean up.
    ///     Never reported if Ceph could not be read (unknown).
    /// </summary>
    public static bool IsOrphanOsd(NodeDiskDto disk, NodeDisksDto disks) =>
        disk.OsdId is { } id && disks.CephError is null && disks.Osds.All(o => o.Id != id);

    /// <summary>Usage of a disk, the same on its tile and in the table: "orphan OSD (osd.8)", "osd.3", "ZFS", "free".</summary>
    public static string DiskUse(NodeDiskDto disk, NodeDisksDto disks)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(disks);
        if (disk.OsdId is { } osd)
            return IsOrphanOsd(disk, disks)
                ? string.Format(CultureInfo.CurrentCulture, Messages.Node_Disk_OrphanOsd, osd)
                : $"osd.{osd.ToString(CultureInfo.InvariantCulture)}";
        return string.IsNullOrWhiteSpace(disk.Used) ? Messages.Node_Disk_Free : disk.Used;
    }

    /// <summary>
    ///     Physical disks of a node on one line, grouped by type and size: "4 × NVMe 1.8 TB · 2 × HDD 7.3 TB" (the most numerous
    ///     groups first, then the largest); empty without disks.
    /// </summary>
    public static string DiskSummary(IEnumerable<NodeDiskDto> disks) =>
        string.Join(" · ", disks
            .GroupBy(d => (Kind: DiskKind(d.Type), Size: DiskSize(d.Size)))
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Max(d => d.Size))
            .ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
            .Select(g => string.Create(_Culture, $"{g.Count()} × {g.Key.Kind} {g.Key.Size}")));
}
