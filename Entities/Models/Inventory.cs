using Entities.Constants;

namespace Entities.Models;

/// <summary>Proxmox node (GET /cluster/resources type=node, + IP from /cluster/status).</summary>
public sealed record NodeSummary
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public required string Name { get; init; }

    /// <summary>online, offline, unknown.</summary>
    public string Status { get; init; } = "unknown";

    public bool Online => Status == "online";
    public string? Ip { get; init; }

    /// <summary>Charge CPU, fraction 0..1.</summary>
    public double CpuUsage { get; init; }

    public int CpuCores { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>System disk (root) of the node.</summary>
    public long DiskUsed { get; init; }

    public long DiskTotal { get; init; }
    /// <summary>VMs and containers of the node, without the templates.</summary>
    public int GuestCount { get; init; }

    public int RunningGuestCount { get; init; }
    public long UptimeSeconds { get; init; }

    /// <summary>Highest CPU over the peak period (fraction 0..1), null if the history is unreadable.</summary>
    public double? CpuPeak { get; init; }

    /// <summary>Highest RAM over the peak period (fraction 0..1).</summary>
    public double? MemPeak { get; init; }

    /// <summary>Highest system disk (root) usage over the peak period (fraction 0..1).</summary>
    public double? DiskPeak { get; init; }

    /// <summary>Highest I/O wait (IO delay, fraction of CPU time) over the peak period, read with the other peaks (rrddata).</summary>
    public double? IoWaitPeak { get; init; }

    /// <summary>
    ///     Online node that Proxmox returns without statistics (neither <c>maxcpu</c> nor <c>maxmem</c>): the token does not have <c>Sys.Audit</c> on
    ///     <c>/nodes/&lt;nœud&gt;</c>. Cores, CPU and RAM are then 0 without being zeros: they are unknown.
    /// </summary>
    public bool StatsUnavailable { get; init; }

    /// <summary>
    ///     Node in maintenance (Proxmox HA, or maintenance in progress in the application), with the reason: it receives no VM
    ///     (<c>NodeReceiveRules</c>). Null if it is not, or if the view did not read it (raw node list).
    /// </summary>
    public string? Maintenance { get; init; }
}

/// <summary>VM or container (GET /cluster/resources type=vm).</summary>
public sealed record GuestSummary
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public GuestType Type { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";

    /// <summary>running, stopped, paused, suspended, unknown.</summary>
    public string Status { get; init; } = "unknown";

    public bool IsRunning => Status == GuestStatuses.Running;

    /// <summary>Paused (Proxmox sometimes lists it as "paused"): it is still running, stop it before replacing or deleting it.</summary>
    public bool IsPaused => Status == GuestStatuses.Paused;

    /// <inheritdoc cref="GuestStatuses.HoldsMemory" />
    public bool HoldsMemory => GuestStatuses.HoldsMemory(Status);

    /// <summary>
    ///     Seen stopped: neither running, nor paused, nor "unknown" (Proxmox hears nothing more of the node: the VM may run). A paused VM keeps
    ///     its memory: powering off its host, deleting it or moving it would lose it (a single rule for cluster shutdown, maintenance and deletion).
    /// </summary>
    public bool IsStopped => Status == GuestStatuses.Stopped;

    /// <summary>CPU load, fraction 0..1 of the allocated vCPUs.</summary>
    public double CpuUsage { get; init; }

    public int CpuCores { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }
    public long DiskTotal { get; init; }
    public long UptimeSeconds { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>HA state (started, stopped...) if the VM is managed by HA, otherwise null.</summary>
    public string? HaState { get; init; }

    public bool IsTemplate { get; init; }

    /// <summary>Verrou Proxmox en cours (backup, migrate, snapshot...).</summary>
    public string? Lock { get; init; }

    /// <summary>Pool de ressources Proxmox (labo, clients…), null hors pool.</summary>
    public string? Pool { get; init; }

    /// <summary>
    ///     ostype from the config (VM: l26, win11…; container: debian, ubuntu…), read again in the background with the pending config; null until
    ///     it is read. Used for the small system icon (<see cref="Services.OsFamilies" />).
    /// </summary>
    public string? OsType { get; init; }

    /// <summary>Balloon facts (dynamic RAM) read in the background with the pending config; null until they are read, or when not a running QEMU VM.</summary>
    public BalloonReading? Balloon { get; init; }

    /// <summary>System name read by the QEMU agent ("Debian GNU/Linux 12"), if it has already been read with the services; null otherwise.</summary>
    public string? OsName { get; init; }

    /// <summary>Single system label ("Debian 12 (bookworm)"), read with the software or, failing that, the Proxmox ostype; null if it is not known.</summary>
    public string? OsLabel { get; init; }

    /// <summary>End of support of the system (over or near), null if it is supported, unknown or not read yet.</summary>
    public OsSupportDto? OsSupport { get; init; }

    /// <summary>Highest CPU over the peak period (fraction 0..1 of the vCPUs), null if the history is not read (yet).</summary>
    public double? CpuPeak { get; init; }

    /// <summary>Highest RAM over the peak period (fraction 0..1 of the allocated RAM).</summary>
    public double? MemPeak { get; init; }

    /// <summary>Time of the CPU peak over the peak period ("peak at 03:12"), null if the history is not read.</summary>
    public DateTimeOffset? CpuPeakAt { get; init; }

    /// <summary>Time of the RAM peak over the peak period.</summary>
    public DateTimeOffset? MemPeakAt { get; init; }

    /// <summary>
    ///     Pending config changes seen by the last background read (or the page), for the "pending config" tooltip;
    ///     empty: none, or not read yet.
    /// </summary>
    public IReadOnlyList<PendingConfigItem> PendingChanges { get; init; } = [];

    /// <summary>Number of pending config changes (<see cref="PendingChanges" />).</summary>
    public int PendingConfigChanges => PendingChanges.Count;

    /// <summary>"pending config" in the inventory: running VM with at least one change (nothing for a stopped VM).</summary>
    public bool HasPendingConfig => IsRunning && PendingConfigChanges > 0;
}

/// <summary>Storage as seen by a node (GET /cluster/resources type=storage).</summary>
public sealed record StorageSummary
{
    public required string DatacenterId { get; init; }
    public required string Storage { get; init; }
    public required string Node { get; init; }
    public string Type { get; init; } = "";
    public bool Shared { get; init; }
    public bool Active { get; init; }
    public long Used { get; init; }
    public long Total { get; init; }

    /// <summary>Accepted contents (images, rootdir, backup, iso...), separated by commas.</summary>
    public string Content { get; init; } = "";

    /// <summary>Highest usage over the peak period (fraction 0..1), null if the history is not read (yet).</summary>
    public double? UsedPeak { get; init; }

    /// <summary>Inactive storage only: targeted server and share ("10.0.0.5 : /export/vm"), read from the configuration; null otherwise.</summary>
    public string? Target { get; init; }
}

/// <summary>Aggregated totals (one datacenter or all).</summary>
public sealed record ResourceTotals
{
    public int NodesOnline { get; init; }
    public int NodesTotal { get; init; }
    public int GuestsRunning { get; init; }
    public int GuestsTotal { get; init; }

    /// <summary>Average CPU load weighted by the number of cores, fraction 0..1.</summary>
    public double CpuUsage { get; init; }

    public int CpuCores { get; init; }
    public long MemUsed { get; init; }
    public long MemTotal { get; init; }

    /// <summary>Distinct storages (a shared storage is counted only once).</summary>
    public long StorageUsed { get; init; }

    public long StorageTotal { get; init; }

    /// <summary>
    ///     Highest total CPU over the peak period (fraction 0..1 of the cores), computed on the aggregated series of the nodes (point by
    ///     point sum), null if the history is not read (yet).
    /// </summary>
    public double? CpuPeak { get; init; }

    /// <summary>Highest total RAM over the peak period (aggregated series of the nodes).</summary>
    public double? MemPeak { get; init; }

    /// <summary>Highest total storage over the peak period (aggregated series of the distinct storages).</summary>
    public double? StoragePeak { get; init; }
}

/// <summary>Reachability and identity of a datacenter at the time of the reading.</summary>
public sealed record DatacenterHealth
{
    public required DatacenterRef Datacenter { get; init; }

    /// <summary>Datacenter color (dot on the tabs), chosen with one click in the scheduler.</summary>
    public string Color { get; init; } = "";

    public bool Reachable { get; init; }

    /// <summary>
    ///     Not read in time ("Delay before a datacenter is reported as slow"): "slow, not read", read again in the background;
    ///     <see cref="Reachable" /> is false.
    /// </summary>
    public bool Slow { get; init; }

    public ErrorDetail? Error { get; init; }
    public string? ClusterName { get; init; }
    public bool? Quorate { get; init; }

    /// <summary>Highest datacenter CPU (weighted by cores) over the peak period.</summary>
    public double? CpuPeak { get; init; }

    /// <summary>Highest datacenter RAM over the peak period.</summary>
    public double? MemPeak { get; init; }
}

/// <summary>Dashboard: totals, nodes and VMs of one or all datacenters.</summary>
public sealed record DashboardDto
{
    public ResourceTotals Totals { get; init; } = new();
    public IReadOnlyList<DatacenterHealth> Datacenters { get; init; } = [];
    public IReadOnlyList<NodeSummary> Nodes { get; init; } = [];
    public IReadOnlyList<GuestSummary> Guests { get; init; } = [];

    /// <summary>Peak period (hours) of the CpuPeak / MemPeak fields.</summary>
    public int PeakHours { get; init; } = 24;

    /// <summary>Time of the oldest reading served (checked in the background, read again by Refresh).</summary>
    public DateTimeOffset? ReadAt { get; init; }
}

/// <summary>Resource managed by HA (GET /cluster/ha/resources + /cluster/ha/status/current).</summary>
public sealed record HaResourceDto
{
    /// <summary>Identifiant HA, ex : vm:100, ct:200.</summary>
    public required string Sid { get; init; }

    public int VmId { get; init; }
    public string State { get; init; } = "";
    public string? Group { get; init; }
    public string? Node { get; init; }

    /// <summary>State seen by the CRM (started, migrate, relocate, fence, error...).</summary>
    public string? CrmState { get; init; }

    public string? Comment { get; init; }

    /// <summary>Restarts attempted in place before a relocation (max_restart), null: not set (Proxmox uses 1).</summary>
    public int? MaxRestart { get; init; }

    /// <summary>Relocations attempted to another node (max_relocate), null: not set (Proxmox uses 1).</summary>
    public int? MaxRelocate { get; init; }
}

/// <summary>Node of an HA group or of an affinity rule, with its priority (higher = preferred, 0 if Proxmox gives none).</summary>
public sealed record HaNodePriorityDto(string Node, int Priority);

/// <summary>
///     HA placement: group (GET /cluster/ha/groups, PVE 8) or rule (GET /cluster/ha/rules, PVE 9), with its nodes and priorities or
///     the resources it binds (resource affinity rule).
/// </summary>
public sealed record HaPlacementDto
{
    public required string Name { get; init; }

    /// <summary>"group", "node-affinity" or "resource-affinity" (as Proxmox writes it).</summary>
    public string Kind { get; init; } = "group";

    public IReadOnlyList<HaNodePriorityDto> Nodes { get; init; } = [];

    /// <summary>Restricted group or strict rule: the resources only run on these nodes.</summary>
    public bool Restricted { get; init; }

    /// <summary>"nofailback" group: a relocated resource does not return to the preferred node by itself.</summary>
    public bool NoFailback { get; init; }

    /// <summary>Rule disabled.</summary>
    public bool Disabled { get; init; }

    /// <summary>Resources named by a rule ("vm:101").</summary>
    public IReadOnlyList<string> Resources { get; init; } = [];

    /// <summary>Rule between resources: "positive" (together) or "negative" (apart).</summary>
    public string? Affinity { get; init; }

    /// <summary>Comment of the rule (PVE 9).</summary>
    public string? Comment { get; init; }
}

/// <summary>View of a datacenter: identity, totals, nodes, storages, HA.</summary>
public sealed record DatacenterOverviewDto
{
    public required DatacenterDto Datacenter { get; init; }
    public required DatacenterHealth Health { get; init; }
    public string? Version { get; init; }
    public ResourceTotals Totals { get; init; } = new();
    public IReadOnlyList<NodeSummary> Nodes { get; init; } = [];
    public IReadOnlyList<StorageSummary> Storages { get; init; } = [];
    public IReadOnlyList<HaResourceDto> HaResources { get; init; } = [];
    public HaSummaryDto Ha { get; init; } = new();

    /// <summary>HA groups (PVE 8) and rules (PVE 9), each read if it exists on this version.</summary>
    public IReadOnlyList<HaPlacementDto> HaPlacements { get; init; } = [];

    /// <summary>View reduced to the caller's perimeter (a pool or some VMs): totals of their VMs, no nodes, no storages, no HA.</summary>
    public bool Partial { get; init; }
}
