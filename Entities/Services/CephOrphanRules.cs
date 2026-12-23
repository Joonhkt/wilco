using System.Text.RegularExpressions;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>LVM volume group of a node (GET /nodes/{node}/disks/lvm): its name and its physical volumes (/dev/sdd…).</summary>
public sealed record LvmGroup(string Name, IReadOnlyList<string> Devices);

/// <summary>Group to delete to free the disk of an orphan OSD (null: none that is safe), and all the reasons to refuse.</summary>
public sealed record CephOrphanCheck(string? Group, IReadOnlyList<string> Reasons)
{
    /// <summary>Wipe possible: no reason to refuse.</summary>
    public bool Allowed => Reasons.Count == 0 && Group is not null;
}

/// <summary>
///     Orphan OSD (pure core): a disk marked osd.N whose OSD is no longer in Ceph keeps ceph-volume's "ceph-…" LVM group, and Proxmox's
///     "Wipe Disk" fails ("has a holder"). It is freed by deleting that group (DELETE /nodes/{node}/disks/lvm/{vg}
///     ?cleanup-disks=1), only if: it is a Ceph group, carried by this disk alone, and no OSD of the disk is still in the cluster (an OSD
///     missing from the map is not running; Proxmox also refuses to delete an open volume).
/// </summary>
public static partial class CephOrphanRules
{
    /// <summary>Volume group created by ceph-volume: "ceph-&lt;uuid&gt;" (letters, digits, hyphens).</summary>
    public static bool IsCephGroup(string? name) => name is not null && CephGroupRegex().IsMatch(name);

    /// <summary>
    ///     OSDs of the cluster, from the Ceph view: empty if Ceph is not installed or not initialized (any disk marked osd.N is then an orphan);
    ///     null if Ceph is unreadable or if the OSD tree shows fewer of them than the status (we don't know: nothing is wiped).
    /// </summary>
    public static IReadOnlySet<int>? ClusterOsds(bool installed, string? error, int statusTotal, IEnumerable<int> treeIds)
    {
        if (!installed)
            return error is null ? new HashSet<int>() : null;
        if (error is not null)
            return null;
        var ids = treeIds.ToHashSet();
        return ids.Count < statusTotal ? null : ids;
    }

    /// <summary>
    ///     What wiping the disk <paramref name="devPath" /> would do: the Ceph group to delete, and all the reasons to refuse
    ///     (disk without an OSD, Ceph or LVM unreadable, OSD still in the cluster, no group or several, group not from Ceph, group on other
    ///     disks).
    /// </summary>
    /// <param name="devPath">Target disk (/dev/sdd).</param>
    /// <param name="osdsOnDisk">OSDs Proxmox reads on this disk (osdid, osdid-list).</param>
    /// <param name="clusterOsds">OSDs of the cluster (<see cref="ClusterOsds" />); null: unreadable.</param>
    /// <param name="groups">LVM groups of the node; null: unreadable.</param>
    public static CephOrphanCheck Check(string devPath, IReadOnlyList<int> osdsOnDisk, IReadOnlySet<int>? clusterOsds, IReadOnlyList<LvmGroup>? groups)
    {
        ArgumentNullException.ThrowIfNull(osdsOnDisk);
        var disk = NodePlanRules.ShortDevice(devPath);
        var reasons = new List<string>();
        if (osdsOnDisk.Count == 0)
            reasons.Add(F(Messages.CephOrphan_NoOsd, disk));
        if (clusterOsds is null)
            reasons.Add(Messages.CephOrphan_CephUnreadable);
        else
            reasons.AddRange(osdsOnDisk.Where(clusterOsds.Contains).Select(id => F(Messages.CephOrphan_OsdExists, CephSetupRules.OsdName(id))));

        string? group = null;
        if (groups is null)
            reasons.Add(Messages.CephOrphan_LvmUnreadable);
        else
        {
            var on = groups.Where(g => g.Devices.Contains(devPath, StringComparer.Ordinal)).ToList();
            if (on.Count == 0)
                reasons.Add(F(Messages.CephOrphan_NoGroup, disk));
            else if (on.Count > 1)
                reasons.Add(F(Messages.CephOrphan_ManyGroups, disk, ObjectList.Block(on.Select(g => g.Name))));
            else if (!IsCephGroup(on[0].Name))
                reasons.Add(F(Messages.CephOrphan_NotCeph, disk, on[0].Name));
            else if (on[0].Devices.Any(d => d != devPath))
                reasons.Add(F(Messages.CephOrphan_OtherDisks, on[0].Name, ObjectList.Block(on[0].Devices.Where(d => d != devPath).Select(NodePlanRules.ShortDevice))));
            else
                group = on[0].Name;
        }

        return new CephOrphanCheck(group, reasons);
    }

    /// <summary>Disk name typed ("sdd") before wiping it: shared rule <see cref="ConfirmNameRules" />.</summary>
    public static bool IsConfirmed(string? typed, string devPath) => ConfirmNameRules.Matches(typed, NodePlanRules.ShortDevice(devPath));

    /// <summary>Disk passed in a URL ("sdd"): whole disk sdX, vdX or nvmeXnY; null otherwise.</summary>
    public static string? DevPathOf(string? disk) => NodeSshRules.OsdDiskArgument("/dev/" + disk) is { } name ? "/dev/" + name : null;

    [GeneratedRegex(@"^ceph-[0-9A-Za-z][0-9A-Za-z-]{0,126}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CephGroupRegex();
}
