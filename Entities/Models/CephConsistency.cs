using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Ceph actions that first go through the consistency check.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephGesture>))]
public enum CephGesture
{
    /// <summary>"Configure Ceph" and "Add disks": create or remove a monitor, a manager or an OSD.</summary>
    Setup,

    /// <summary>Restart, recreate or remove an OSD.</summary>
    Osd,

    /// <summary>"Unblock and restart" a stopped service.</summary>
    Unblock
}

/// <summary>Kind of discrepancy between what Ceph says and what the nodes hold.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephIssueKind>))]
public enum CephIssueKind
{
    /// <summary>ceph.conf keeps the [mon.X] section or the address (mon_host) of a monitor that is no longer in the monmap.</summary>
    ConfStale,

    /// <summary>Directory /var/lib/ceph/mon/ceph-X left on a node although X is not in the monmap and is not running.</summary>
    MonDirOrphan,

    /// <summary>Monitor in the monmap, out of quorum, and its service is no longer running on its node.</summary>
    MonStopped,

    /// <summary>Directory /var/lib/ceph/mgr/ceph-X on a node, but the manager is not declared to Ceph and is not running.</summary>
    MgrDirOrphan,

    /// <summary>Directory of an OSD that is not in the cluster, on a node where it is not running (to be reported only: an OSD is fixed on its disk).</summary>
    OsdDirOrphan
}

/// <summary>What repairs a discrepancy, in the order in which the API does it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephRepairKind>))]
public enum CephRepairKind
{
    /// <summary>Nothing to suggest (or not safely: the reason is given).</summary>
    None,

    /// <summary>ceph.conf rewritten without the extra section or address, the old one kept (SSH key: "ceph-conf-write").</summary>
    ConfWrite,

    /// <summary>Directory set aside (SSH key: "ceph-dir-clean"), never deleted.</summary>
    CleanDir,

    /// <summary>Remove the monitor from the monmap (DELETE ceph/mon), set its directory aside if it remains, then recreate it (POST ceph/mon).</summary>
    RecreateMonitor,

    /// <summary>Restart the service (SSH key: "ceph-unblock").</summary>
    RestartService
}

/// <summary>Monitor of the monmap ("ceph mon dump"): its name and its IP address, without port.</summary>
public sealed record CephMonmapEntry(string Name, string? Host, bool InQuorum);

/// <summary>
///     What the SSH key reads in read-only mode on a node ("ceph-layout"): directories of /var/lib/ceph and running services, in the
///     form "mon.pve-demo3", "mgr.pve-demo1", "osd.4". <see cref="Read" /> false: node not read (no key, old script), nothing is inferred from it.
/// </summary>
public sealed record CephNodeLayout(string Node, bool Read, IReadOnlyList<string> Dirs, IReadOnlySet<string> Active);

/// <summary>Everything the check compares (pure core Entities.Services.CephConsistencyRules).</summary>
public sealed record CephConsistencyInput
{
    /// <summary>Monmap read (ceph mon dump); empty: Ceph unreadable, the check says nothing.</summary>
    public IReadOnlyList<CephMonmapEntry> Monmap { get; init; } = [];

    /// <summary>Managers declared to Ceph (the active one and the standby ones), by the name of their node.</summary>
    public IReadOnlyList<string> Managers { get; init; } = [];

    /// <summary>Numbers of the cluster's OSDs; null: unreadable.</summary>
    public IReadOnlySet<int>? Osds { get; init; }

    /// <summary>Content of /etc/pve/ceph.conf; null: unreadable.</summary>
    public string? Conf { get; init; }

    public IReadOnlyList<CephNodeLayout> Layouts { get; init; } = [];
}

/// <summary>A consistency discrepancy, with its suggested repair.</summary>
public sealed record CephConsistencyIssue
{
    /// <summary>Stable identifier ("conf", "mon-dir:pve-demo3"…): the API runs the check again and finds the discrepancy by it.</summary>
    public required string Id { get; init; }

    public CephIssueKind Kind { get; init; }

    /// <summary>Node where the discrepancy is; null for ceph.conf (shared by the cluster).</summary>
    public string? Node { get; init; }

    /// <summary>Service concerned ("mon.pve-demo3"), null for ceph.conf.</summary>
    public string? Service { get; init; }

    /// <summary>Phrase en clair.</summary>
    public required string Text { get; init; }

    /// <summary>Further detail (what is extra in ceph.conf, reason why a repair is impossible).</summary>
    public string? Detail { get; init; }

    public CephRepairKind Repair { get; init; }

    /// <summary>Label of the repair button ("Remove from ceph.conf").</summary>
    public string? RepairText { get; init; }

    /// <summary>Actions (Configure Ceph, OSD, unblocking) that do not start as long as the discrepancy is there, unless explicitly decided.</summary>
    public IReadOnlyList<CephGesture> Blocks { get; init; } = [];
}

/// <summary>Consistency check of a datacenter (nothing is modified to produce it).</summary>
public sealed record CephConsistencyDto
{
    public DatacenterRef? Datacenter { get; init; }

    /// <summary>Ceph, the monmap and ceph.conf were read; false: no discrepancy is reported, and the reason is in <see cref="Note" />.</summary>
    public bool Checked { get; init; }

    public IReadOnlyList<CephConsistencyIssue> Issues { get; init; } = [];

    /// <summary>Nodes whose directories and services were not read (no SSH key ready), or reason for reporting nothing.</summary>
    public string? Note { get; init; }

    /// <summary>At least one node can receive the repairs that go through the SSH key.</summary>
    public bool CanRepair { get; init; }

    public string? RunningJobId { get; init; }
    public string? RunningJobTitle { get; init; }
}

/// <summary>Repair a discrepancy: its identifier, checked again by the API against Ceph read again.</summary>
public sealed record CephRepairRequest
{
    public string? IssueId { get; init; }
}
