namespace Entities.Models;

/// <summary>What a page shows live: a datacenter (its nodes and its Ceph), a node or a VM.</summary>
public enum LiveTargetKind
{
    Datacenter,
    Node,
    Guest
}

/// <summary>
///     Subscription of a page to live measurements; <see cref="Node" /> for a node, <see cref="VmId" /> for a VM. <see cref="Detail" />
///     (VM only) adds the series per network interface and per disk, read separately: reserved for the VM detail window.
/// </summary>
public sealed record LiveTarget
{
    public LiveTargetKind Kind { get; init; }
    public required string DatacenterId { get; init; }
    public string? Node { get; init; }
    public int? VmId { get; init; }
    public bool Detail { get; init; }

    public static LiveTarget ForDatacenter(string datacenterId) => new() { Kind = LiveTargetKind.Datacenter, DatacenterId = datacenterId };
    public static LiveTarget ForNode(string datacenterId, string node) => new() { Kind = LiveTargetKind.Node, DatacenterId = datacenterId, Node = node };
    public static LiveTarget ForGuest(string datacenterId, int vmId) => new() { Kind = LiveTargetKind.Guest, DatacenterId = datacenterId, VmId = vmId };

    public static LiveTarget ForGuestDetail(string datacenterId, int vmId) => ForGuest(datacenterId, vmId) with { Detail = true };
}

/// <summary>
///     Measurements of a node or a VM at a given instant: CPU as a fraction (0 to 1), RAM in bytes, network and disk in bytes per second (null
///     on the first reading, for lack of a previous one), I/O wait as a fraction (node only).
/// </summary>
public sealed record LiveMeasures
{
    public double? Cpu { get; init; }
    public long? MemUsed { get; init; }
    public long? MemTotal { get; init; }
    public double? NetIn { get; init; }
    public double? NetOut { get; init; }
    public double? DiskRead { get; init; }
    public double? DiskWrite { get; init; }
    public double? IoWait { get; init; }
}

/// <summary>Running VM of a node, with what it takes at that instant: vCPUs used out of its <see cref="Cores" />, RAM in bytes.</summary>
public sealed record LiveTopGuest(int VmId, string Name, double Cpu, int Cores, long MemUsed, long MemTotal);

/// <summary>What a non-Ceph storage row measures: a ZFS pool (zpool iostat) or a disk or LVM volume (iostat).</summary>
public enum LiveStorageKind
{
    Pool,
    Disk
}

/// <summary>
///     Non-Ceph storage of a node over the last interval (read by SSH on the node: Proxmox gives neither IOPS nor latency for ZFS
///     or LVM). Operations per second, throughput in bytes per second, average wait in milliseconds; null when the tool does not give it.
/// </summary>
public sealed record LiveStorageMeasures
{
    public required string Name { get; init; }
    public LiveStorageKind Kind { get; init; }
    public double? ReadOps { get; init; }
    public double? WriteOps { get; init; }
    public double? ReadBytes { get; init; }
    public double? WriteBytes { get; init; }
    public double? ReadLatencyMs { get; init; }
    public double? WriteLatencyMs { get; init; }
}

/// <summary>
///     Measurements of a node; its disk is the sum of that of its VMs (Proxmox does not give it per node). <see cref="Top" />: its VMs
///     using the most CPU and RAM (at most 5 of each, combined), only for a page that follows this node (node page, detail window).
///     <see cref="Storage" />: pools and disks read by SSH on the node, null as long as there are none; <see cref="IostatMissing" />: the
///     node does not have iostat (sysstat package), so nothing is read for its disks; <see cref="IostatError" />: why the script could not install it.
/// </summary>
public sealed record LiveNodePoint(string Node, LiveMeasures Measures, IReadOnlyList<LiveTopGuest>? Top = null, IReadOnlyList<LiveStorageMeasures>? Storage = null,
    bool IostatMissing = false, string? IostatError = null);

/// <summary>
///     Measurements of a VM (or container), with the node that carries it at that instant. <see cref="Nics" /> and <see cref="Disks" />:
///     throughput per interface and IOPS per disk, only for a page that follows its detail (<see cref="LiveTarget.Detail" />); a container has none.
/// </summary>
public sealed record LiveGuestPoint(int VmId, string Node, LiveMeasures Measures, IReadOnlyList<NicRate>? Nics = null, IReadOnlyList<DiskRate>? Disks = null);

/// <summary>Ceph at a given instant: throughput (bytes per second), IOPS, average latency of the OSDs (ms).</summary>
public sealed record LiveCephMeasures
{
    public double? ReadBytes { get; init; }
    public double? WriteBytes { get; init; }
    public double? ReadOps { get; init; }
    public double? WriteOps { get; init; }
    public double? LatencyMs { get; init; }
}

/// <summary>
///     Live reading of a datacenter, pushed to each subscribed page with what it is looking at and is allowed to see. Unreachable:
///     <see cref="Reachable" /> false, no measurement, and reading pauses.
/// </summary>
public sealed record LiveSampleDto
{
    public required string DatacenterId { get; init; }
    public DateTimeOffset At { get; init; }
    public bool Reachable { get; init; } = true;
    public IReadOnlyList<LiveNodePoint> Nodes { get; init; } = [];
    public IReadOnlyList<LiveGuestPoint> Guests { get; init; } = [];
    public LiveCephMeasures? Ceph { get; init; }
}

/// <summary>
///     Response to a subscription: what is followed, what is refused (outside the rights, or unknown), the in-memory history of the last 60
///     minutes at most (readings from oldest to most recent) and the pace.
/// </summary>
public sealed record LiveSubscribeResult
{
    public IReadOnlyList<LiveTarget> Accepted { get; init; } = [];
    public IReadOnlyList<LiveTarget> Refused { get; init; } = [];
    public IReadOnlyList<LiveSampleDto> History { get; init; } = [];
    public int RhythmSeconds { get; init; }
}

/// <summary>Window of the person's live charts (My account): their choice (null: none), the one from Settings, the one applied.</summary>
public sealed record MyLiveWindowDto
{
    public int? Chosen { get; init; }
    public int Default { get; init; }
    public int Effective { get; init; }
}

/// <summary>Choice of the window: 5, 15 or 60 minutes; null to follow the one from Settings.</summary>
public sealed record MyLiveWindowRequest
{
    public int? Minutes { get; init; }
}
