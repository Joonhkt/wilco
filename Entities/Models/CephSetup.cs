using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>State of Ceph on a node, as reported by GET /nodes/{node}/ceph/status.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephNodeState>))]
public enum CephNodeState
{
    /// <summary>Node offline: nothing is offered on it.</summary>
    Offline,

    /// <summary>"binary not installed": Ceph packages missing.</summary>
    NotInstalled,

    /// <summary>Packages installed, Ceph cluster not initialized yet ("not initialized").</summary>
    Installed,

    /// <summary>Initialized (ceph.conf), no monitor yet ("not fully configured").</summary>
    Initialized,

    /// <summary>Ceph responds.</summary>
    Ready,

    /// <summary>Other error (rights, Ceph not responding): the reason is given.</summary>
    Unknown
}

/// <summary>Free disk of a node (GET /nodes/{node}/disks/list, no usage and no OSD), offered for an OSD.</summary>
public sealed record CephFreeDiskDto
{
    public required string DevPath { get; init; }
    public long? Size { get; init; }

    /// <summary>hdd, ssd, nvme…</summary>
    public string? Type { get; init; }

    public string? Model { get; init; }
    public string? Serial { get; init; }
}

/// <summary>
///     Disk marked osd.N although that OSD does not exist in the cluster (leftover of an old OSD): offered as "to wipe, then OSD" (never
///     ticked by default) if wiping is safe (Entities.Services.CephOrphanRules), otherwise reported with the reasons.
/// </summary>
public sealed record CephOrphanDiskDto
{
    public required string DevPath { get; init; }
    public int OsdId { get; init; }

    /// <summary>LVM group "ceph-…" to delete to free the disk, null if there is no safe one.</summary>
    public string? VolumeGroup { get; init; }

    /// <summary>Reasons not to wipe it (all of them), empty if it can be wiped.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];
}

/// <summary>"Wipe" window of an orphan OSD (node page): disk, LVM group to delete, reasons for a refusal, Ceph operation in progress.</summary>
public sealed record CephOrphanInfoDto
{
    public required string Node { get; init; }
    public required string DevPath { get; init; }

    /// <summary>OSD that Proxmox still reads on the disk (osd.N missing from the cluster).</summary>
    public IReadOnlyList<int> OsdIds { get; init; } = [];

    /// <summary>LVM group "ceph-…" deleted (DELETE disks/lvm, cleanup-disks=1), null if there is no safe one.</summary>
    public string? VolumeGroup { get; init; }

    /// <summary>Reasons to refuse (all of them), empty if wiping is possible.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    public string? RunningJobId { get; init; }
    public string? RunningJobTitle { get; init; }
}

/// <summary>"Wipe" the disk of an orphan OSD (a deletion): disk name as typed ("sdd"), compared by the API.</summary>
public sealed record CephOrphanWipeRequest
{
    public string? Confirm { get; init; }
}

/// <summary>Node of the "Configure Ceph" wizard: state, roles in place, free disks, and what is offered by default.</summary>
public sealed record CephSetupNodeDto
{
    public required string Name { get; init; }
    public CephNodeState State { get; init; }

    /// <summary>Reason for an <see cref="CephNodeState.Unknown" /> state, or unreadable disks.</summary>
    public string? Error { get; init; }

    public bool Monitor { get; init; }
    public bool Manager { get; init; }
    public int Osds { get; init; }
    public IReadOnlyList<CephFreeDiskDto> FreeDisks { get; init; } = [];

    /// <summary>Disques d'OSD orphelins (Entities.Services.CephSetupRules.OrphanOsd).</summary>
    public IReadOnlyList<CephOrphanDiskDto> OrphanDisks { get; init; } = [];

    /// <summary>OSDs created with the maintenance SSH key (Entities.Services.CephSetupRules.OsdBySsh), otherwise by a manual step.</summary>
    public bool OsdBySsh { get; init; }

    // Ticked by default (Entities.Services.CephSetupRules).
    public bool ProposeInstall { get; init; }
    public bool ProposeMonitor { get; init; }
    public bool ProposeManager { get; init; }
}

/// <summary>What the "Configure Ceph" wizard finds on a datacenter, and what it offers.</summary>
public sealed record CephSetupPlanDto
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Ceph cluster already initialized (ceph.conf present): the network is no longer asked for.</summary>
    public bool Initialized { get; init; }

    public IReadOnlyList<CephSetupNodeDto> Nodes { get; init; } = [];

    /// <summary>Repository for "pveceph install" (setting "ceph.installation.depot").</summary>
    public string Repository { get; init; } = "";

    /// <summary>The cluster already has a data pool (other than .mgr): no pool offered.</summary>
    public bool HasDataPool { get; init; }

    /// <summary>Name of the pool (and of its storage) offered when there is none (setting "ceph.pool.nom").</summary>
    public string PoolName { get; init; } = "";

    /// <summary>
    ///     Ceph operation already in progress on this datacenter (Configure Ceph, action on an OSD, node maintenance: only one at a time),
    ///     otherwise null.
    /// </summary>
    public string? RunningJobId { get; init; }

    /// <summary>Title of the operation in progress.</summary>
    public string? RunningJobTitle { get; init; }

    /// <summary>The operation in progress is a "Configure Ceph" (the panel follows it in place).</summary>
    public bool RunningIsSetup { get; init; }
}

/// <summary>Disk chosen for an OSD.</summary>
public sealed record CephDiskRef
{
    public string Node { get; init; } = "";
    public string DevPath { get; init; } = "";

    /// <summary>Serial number shown with the disk: refused if another disk now has this name; null: not compared.</summary>
    public string? Serial { get; init; }
}

/// <summary>"Configure Ceph": nodes to install on, network (if the cluster is not initialized), monitors, managers and disks.</summary>
public sealed record CephSetupRequest
{
    public IReadOnlyList<string> Install { get; init; } = [];

    /// <summary>Ceph public network (CIDR), optional: the nodes' network otherwise.</summary>
    public string? Network { get; init; }

    public IReadOnlyList<string> Monitors { get; init; } = [];
    public IReadOnlyList<string> Managers { get; init; } = [];
    public IReadOnlyList<CephDiskRef> Disks { get; init; } = [];

    /// <summary>Create a data pool and its RBD storage (cluster without a pool).</summary>
    public bool CreatePool { get; init; }

    /// <summary>Explicit decision to start despite the consistency issues (<see cref="CephConsistencyIssue" />), recorded in the audit.</summary>
    public bool IgnoreConsistency { get; init; }
}

/// <summary>"Add disks" (Ceph page): free disks of several nodes, one OSD each, created one by one.</summary>
public sealed record CephOsdBatchRequest
{
    public IReadOnlyList<CephDiskRef> Disks { get; init; } = [];

    /// <summary>Disk class (hdd, ssd, nvme); empty: the one Ceph detects.</summary>
    public string? DeviceClass { get; init; }

    /// <summary>OSDs encrypted by Ceph (--encrypted 1, dm-crypt).</summary>
    public bool Encrypted { get; init; }

    /// <summary>
    ///     "Hardware (SED)" chosen: each disk already encrypts by itself (Opal or Enterprise, locking enabled), read again by the API; the OSD
    ///     is created without dm-crypt. Never together with <see cref="Encrypted" />.
    /// </summary>
    public bool Hardware { get; init; }

    /// <summary>
    ///     "Hardware (SED)": the person confirms that the global range of each disk locks on power loss. TCG discovery only says "locking
    ///     enabled"; the range can only be read with the disk password, never by wilco.
    /// </summary>
    public bool HardwareRangeConfirmed { get; init; }

    /// <summary>Whole disk that holds the database (DB) of each OSD on its node ("/dev/nvme0n1", --db_dev); empty: on the OSD's disk.</summary>
    public string? DbDevice { get; init; }

    /// <summary>Whole disk that holds the journal (WAL) of each OSD (--wal_dev); empty: with the database.</summary>
    public string? WalDevice { get; init; }

    /// <summary>Explicit decision to start despite the consistency issues, recorded in the audit.</summary>
    public bool IgnoreConsistency { get; init; }
}

/// <summary>"Recreate" an OSD: arming the datacenter is enough (typing a name is reserved for deletions).</summary>
public sealed record CephOsdRecreateRequest
{
    /// <summary>Explicit decision to start despite the consistency issues, recorded in the audit.</summary>
    public bool IgnoreConsistency { get; init; }
}

/// <summary>"Remove" an OSD: its name ("osd.5") typed again, since the removal wipes the disk.</summary>
public sealed record CephOsdRemoveRequest
{
    public string? Confirm { get; init; }

    /// <summary>Explicit decision to start despite the consistency issues, recorded in the audit.</summary>
    public bool IgnoreConsistency { get; init; }
}

/// <summary>Disk of an OSD, as the API will use it to recreate the OSD.</summary>
public sealed record CephOsdDiskDto
{
    public required string DevPath { get; init; }
    public string? Model { get; init; }
    public string? Serial { get; init; }
    public long? Size { get; init; }
}

/// <summary>"Restart" or "Recreate" window of an OSD: its disk, the state of Ceph, and what prevents acting.</summary>
public sealed record CephOsdActionInfoDto
{
    public int OsdId { get; init; }
    public required string Node { get; init; }

    /// <summary>Disk that "Recreate" will use, null if it cannot be found.</summary>
    public CephOsdDiskDto? Disk { get; init; }

    /// <summary>HEALTH_OK, HEALTH_WARN…</summary>
    public string? Health { get; init; }

    /// <summary>Health shown on screen (single rule <see cref="Entities.Services.CephHealthLevel" />).</summary>
    public Entities.Services.CephLevel Level { get; init; }

    /// <summary>Reasons to refuse "Restart" (all of them), empty if it is possible.</summary>
    public IReadOnlyList<string> RestartReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Stop" (all of them: already stopped, stop not safe according to Ceph), empty if it is possible.</summary>
    public IReadOnlyList<string> StopReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Start" (already running), empty if it is possible.</summary>
    public IReadOnlyList<string> StartReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Mark out" (already out, a pool below its min_size), empty if it is possible.</summary>
    public IReadOnlyList<string> OutReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Mark in" (already in the cluster), empty if it is possible.</summary>
    public IReadOnlyList<string> InReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Recreate" (all of them), empty if it is possible.</summary>
    public IReadOnlyList<string> RecreateReasons { get; init; } = [];

    /// <summary>Reasons to refuse "Remove" (all of them), empty if it is possible.</summary>
    public IReadOnlyList<string> RemoveReasons { get; init; } = [];

    /// <summary>"Recreate" deletes and creates the OSD with the maintenance SSH key, otherwise by manual steps (API token: 403).</summary>
    public bool OsdBySsh { get; init; }

    /// <summary>Ceph operation already in progress on this datacenter (action on an OSD, Configure Ceph, node maintenance), otherwise null.</summary>
    public string? RunningJobId { get; init; }

    /// <summary>Title of the operation in progress.</summary>
    public string? RunningJobTitle { get; init; }
}

/// <summary>Encryption chosen in "Add disks".</summary>
public enum CephOsdEncryption
{
    /// <summary>No encryption (as before).</summary>
    None,

    /// <summary>Ceph (dm-crypt): "encrypted" option at creation, slower than an SED.</summary>
    Ceph,

    /// <summary>Hardware (SED): the disk already encrypts by itself, faster.</summary>
    Hardware
}

/// <summary>"Restart Ceph on a node" (Tools › Ceph): the node whose Ceph daemons are restarted one by one.</summary>
public sealed record CephRestartRequest
{
    /// <summary>Node that runs at least one Ceph daemon (monitor, manager, OSD, MDS).</summary>
    public required string Node { get; init; }
}

/// <summary>Ceph's answer for one family of daemons on the node: yes, no or not read, and the sentence to show.</summary>
public sealed record CephRestartStopDto
{
    public Entities.Services.CephStopAnswer Answer { get; init; } = Entities.Services.CephStopAnswer.Unknown;

    /// <summary>Ceph's sentence (no) or reason for the failed reading (not read); null for yes.</summary>
    public string? Text { get; init; }
}

/// <summary>
///     What "Restart Ceph on a node" will do: the daemons in order, what Ceph answers to "can it stop?" for each family the node runs
///     (null: the node has none), a standby MDS ready, and the reasons to refuse. Nothing is changed.
/// </summary>
public sealed record CephRestartPlanDto
{
    public required string Node { get; init; }

    /// <summary>Daemon names in restart order ("mon.pve1", "mgr.pve1", "osd.3", "mds.pve1").</summary>
    public IReadOnlyList<string> Services { get; init; } = [];

    /// <summary>Reasons to refuse (Ceph not healthy, monitor out of quorum, no daemon, missing key); empty: possible if Ceph agrees.</summary>
    public IReadOnlyList<string> Refusals { get; init; } = [];

    public CephRestartStopDto? Monitor { get; init; }

    public CephRestartStopDto? Osds { get; init; }

    public CephRestartStopDto? Mds { get; init; }

    /// <summary>The node runs an active MDS (serving a CephFS).</summary>
    public bool MdsActive { get; init; }

    /// <summary>Another MDS is on standby.</summary>
    public bool MdsStandby { get; init; }

    /// <summary>Maintenance SSH key not usable (its reason), otherwise null.</summary>
    public string? KeyMissing { get; init; }

    /// <summary>Can be started: no refusal and no family of the node at "no" or not read.</summary>
    public bool CanRestart { get; init; }
}
