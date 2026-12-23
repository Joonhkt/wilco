namespace Entities.Models;

/// <summary>
///     Reports › Load and optimization: facts only, taken from the Proxmox RRD (no recommendation). One block per
///     datacenter, never a sum across datacenters. Same figures as the MCP tool <c>get_peaks</c> (a single calculation).
/// </summary>
public sealed record LoadReportDto
{
    /// <summary>hour, day, week, month or year; AVERAGE or MAX (with MAX, the sum of the vCPUs is an upper bound).</summary>
    public string Timeframe { get; init; } = "month";

    public string Cf { get; init; } = "MAX";

    /// <summary>Filtered node; null: all.</summary>
    public string? Node { get; init; }

    /// <summary>Duration requested by the period, in seconds.</summary>
    public long RequestedSeconds { get; init; }

    public DateTimeOffset GeneratedAt { get; init; }

    /// <summary>Threshold of the "RRD RAM above allocated" list, in % (setting).</summary>
    public int RamAboveAllocatedPercent { get; init; } = 105;

    /// <summary>How long the node hardware is kept, in minutes ("Node hardware: how long it is kept" setting); 0: always reread.</summary>
    public int HardwareCacheMinutes { get; init; } = 60;

    /// <summary>Share of the points from which a VM counts as being at its vCPUs, in % (setting).</summary>
    public int SaturationPercent { get; init; } = 95;

    /// <summary>Thresholds of the recommendations (settings), so that the screen and the AI do the same calculation.</summary>
    public LoadRecommendationThresholds Recommend { get; init; } = new();

    /// <summary>One block per datacenter read by the caller.</summary>
    public IReadOnlyList<LoadDatacenterDto> Datacenters { get; init; } = [];
}

/// <summary>The report of a datacenter.</summary>
public sealed record LoadDatacenterDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }

    /// <summary>Reason if the datacenter could not be read; the rest is then empty.</summary>
    public string? Error { get; init; }

    /// <summary>
    ///     Account limited to pools or VMs of this datacenter: only its VMs (saturated, RAM, CPU); no node, no cluster, no Ceph, no
    ///     capacity, no datacenter counter.
    /// </summary>
    public bool Partial { get; init; }

    /// <summary>Period actually covered by the node RRD (UTC); null without points.</summary>
    public DateTimeOffset? CoveredFrom { get; init; }

    public DateTimeOffset? CoveredTo { get; init; }

    public long CoveredSeconds { get; init; }

    /// <summary>The RRD covers less than the requested period.</summary>
    public bool CoverageShort { get; init; }

    /// <summary>Actual step of the points, in seconds (the one returned by the RRD); null with fewer than two points.</summary>
    public long? StepSeconds { get; init; }

    public int GuestsRead { get; init; }
    public int GuestsUnread { get; init; }

    /// <summary>VMs and LXCs in scope; beyond the read limit, the rest is only counted.</summary>
    public int GuestsTotal { get; init; }

    /// <summary>1. vCPUs of the cluster (VMs are counted on their current node).</summary>
    public LoadVcpuDto Cluster { get; init; } = new();

    /// <summary>1. vCPUs per node.</summary>
    public IReadOnlyList<LoadVcpuDto> Nodes { get; init; } = [];

    /// <summary>2. Heat map: sum of the vCPUs used, one cell per weekday and server hour (empty cells omitted).</summary>
    public IReadOnlyList<LoadHeatCellDto> Heatmap { get; init; } = [];

    /// <summary>3. VMs that reach their vCPUs, most frequent first.</summary>
    public IReadOnlyList<LoadSaturatedDto> Saturated { get; init; } = [];

    /// <summary>1. vCPUs per running VM: vCPUs and peak of cores used (basis of the recommendations).</summary>
    public IReadOnlyList<LoadCpuGuestDto> CpuGuests { get; init; } = [];

    /// <summary>4. RAM per node.</summary>
    public IReadOnlyList<LoadMemoryNodeDto> MemoryNodes { get; init; } = [];

    /// <summary>4. RAM per VM, from the highest peak / allocated to the lowest (all the VMs read, raw RRD values).</summary>
    public IReadOnlyList<LoadMemoryGuestDto> MemoryGuests { get; init; } = [];

    /// <summary>4. Separately: the VMs whose RRD peak exceeds the allocated RAM by more than the threshold (already in the list, never filtered).</summary>
    public IReadOnlyList<LoadMemoryGuestDto> MemoryAboveAllocated { get; init; } = [];

    /// <summary>5. Hosts.</summary>
    public IReadOnlyList<LoadHostDto> Hosts { get; init; } = [];

    /// <summary>6. Ceph (instantaneous, the Proxmox RRD has no Ceph history).</summary>
    public LoadCephDto Ceph { get; init; } = new();

    /// <summary>Capacity: fill level, verdicts, N-1, CPU breakdown, builds, saturated VMs, limiting items; null without analysis.</summary>
    public LoadCapacityDto? Capacity { get; init; }
}

/// <summary>vCPUs of a node or, without a name, of the cluster.</summary>
public sealed record LoadVcpuDto
{
    /// <summary>Name of the node; null: the cluster.</summary>
    public string? Node { get; init; }

    /// <summary>Cluster row computed on a single node ("Node" filter): partial total, the page does not show it under the cluster name.</summary>
    public bool Partial { get; init; }

    public double? Cores { get; init; }
    public int Guests { get; init; }
    public int AllocatedAll { get; init; }
    public int AllocatedRunning { get; init; }

    /// <summary>vCPUs allocated (all VMs) per core; null without known cores.</summary>
    public double? RatioAll { get; init; }

    public double? RatioRunning { get; init; }

    /// <summary>Simultaneous peak of the sum of the vCPUs used by the VMs, its date (UTC), p95 and p99.</summary>
    public double PeakVcpu { get; init; }

    public DateTimeOffset? PeakAt { get; init; }
    public double P95 { get; init; }
    public double P99 { get; init; }

    /// <summary>Cores used by the host: peak, p95, p99, and its date (UTC).</summary>
    public double? HostPeakCores { get; init; }

    public double? HostP95Cores { get; init; }
    public double? HostP99Cores { get; init; }
    public DateTimeOffset? HostPeakAt { get; init; }

    /// <summary>Non-VM load (Ceph, Proxmox) at the host's peak: host cores minus the VMs' vCPUs at the same step.</summary>
    public double? OutsideGuestsAtHostPeak { get; init; }

    /// <summary>With MAX, the sum of the peaks of each VM is an upper bound of the real simultaneous peak.</summary>
    public bool UpperBound { get; init; }
}

/// <summary>vCPUs of a running VM and peak of cores it uses (cpu × vCPU from the RRD).</summary>
public sealed record LoadCpuGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public int VCpus { get; init; }
    public double PeakCores { get; init; }
}

/// <summary>A cell of the heat map: average of the points of the chosen series that fall in this slot (server time).</summary>
public sealed record LoadHeatCellDto
{
    /// <summary>0 = dimanche … 6 = samedi (comme <see cref="DayOfWeek" />).</summary>
    public int Day { get; init; }

    public int Hour { get; init; }
    public double Average { get; init; }
    public double Max { get; init; }
    public DateTimeOffset MaxAt { get; init; }
    public int Points { get; init; }
}

/// <summary>VM that reaches its vCPUs.</summary>
public sealed record LoadSaturatedDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public int VCpus { get; init; }

    /// <summary>Share of the points at the threshold (0 to 1).</summary>
    public double Share { get; init; }

    public int Episodes { get; init; }
    public long TotalSeconds { get; init; }
    public long LongestSeconds { get; init; }
}

/// <summary>RAM of a node.</summary>
public sealed record LoadMemoryNodeDto
{
    public string Node { get; init; } = "";
    public double? HostTotal { get; init; }
    public long AllocatedAll { get; init; }
    public long AllocatedRunning { get; init; }

    /// <summary>Peak of the sum of the RAM used by the VMs, and peak of the host RAM (bytes).</summary>
    public double? GuestsPeak { get; init; }

    public double? HostPeak { get; init; }
    public double? SwapPeak { get; init; }

    /// <summary>ZFS ARC at the last RRD point (bytes); null without ZFS or before Proxmox VE 9.</summary>
    public double? ArcBytes { get; init; }

    /// <summary>Memory merged by KSM at the time of the reading (bytes), not a peak; null if Proxmox does not give it.</summary>
    public double? KsmSharedBytes { get; init; }
}

/// <summary>RAM of a VM: raw RRD values.</summary>
public sealed record LoadMemoryGuestDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public string Status { get; init; } = "";
    public long Allocated { get; init; }
    public double Average { get; init; }
    public double Peak { get; init; }

    /// <summary>Peak / allocated (1 = 100%); null without known allocated RAM.</summary>
    public double? PeakRatio { get; init; }

    /// <summary>Date of the peak (highest RRD point); null without points.</summary>
    public DateTimeOffset? PeakAt { get; init; }

    /// <summary>RRD points above the report threshold ("RRD > allocated").</summary>
    public int PointsAbove { get; init; }

    /// <summary>RRD points read for this VM.</summary>
    public int Points { get; init; }
}

/// <summary>A host: cores, I/O wait, load and pressure (PSI "some"), average and peak.</summary>
public sealed record LoadHostDto
{
    public string Node { get; init; } = "";
    public double? Cores { get; init; }
    public double? IowaitPeak { get; init; }
    public double? IowaitP95 { get; init; }
    public double? LoadAverage { get; init; }
    public double? LoadPeak { get; init; }
    public LoadPsiDto Cpu { get; init; } = new();
    public LoadPsiDto Io { get; init; } = new();
    public LoadPsiDto Memory { get; init; } = new();

    /// <summary>System disk of the host (root file system, bytes), for information: the Storage verdict measures the VM storages.</summary>
    public double? RootUsed { get; init; }
    public double? RootTotal { get; init; }

    /// <summary>Host hardware (processor, frequency, RAM type, kind of disks); null if unreadable: the report never fails because of it.</summary>
    public NodeHardwareSpecs? Specs { get; init; }
}

/// <summary>PSI "some" pressure (% of the time): average and peak over the period; null without PSI (Proxmox VE 8).</summary>
public sealed record LoadPsiDto
{
    public double? Average { get; init; }
    public double? Peak { get; init; }
}

/// <summary>Ceph at the time of the reading.</summary>
public sealed record LoadCephDto
{
    public bool Installed { get; init; }

    /// <summary>
    ///     Reading Ceph failed: its reason, <see cref="Installed" /> stays false and the page says "Ceph unreadable: reason" (never
    ///     "No Ceph").
    /// </summary>
    public string? Error { get; init; }

    /// <summary>HEALTH_OK, HEALTH_WARN or HEALTH_ERR.</summary>
    public string? Health { get; init; }

    public long? RawUsed { get; init; }
    public long? RawTotal { get; init; }
    public long ReadBytesPerSecond { get; init; }
    public long WriteBytesPerSecond { get; init; }
    public long ReadOpsPerSecond { get; init; }
    public long WriteOpsPerSecond { get; init; }

    /// <summary>Time of the reading: throughput, IOPS and latencies are "instantaneous at" that time.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>OSDs, slowest commit latency first.</summary>
    public IReadOnlyList<LoadCephOsdDto> Osds { get; init; } = [];

    /// <summary>Number of latency readings over the period (0: only the instantaneous value exists) and first reading.</summary>
    public int LatencySamples { get; init; }

    public DateTimeOffset? LatencyFrom { get; init; }

    /// <summary>"nearfull" threshold of an OSD (0 to 1): Ceph default value.</summary>
    public double NearfullRatio { get; init; } = 0.85;

    /// <summary>OSD hosts of the CRUSH tree: number of OSDs and usage.</summary>
    public IReadOnlyList<LoadCephHostDto> Hosts { get; init; } = [];

    /// <summary>Replicated pools (excluding internal pools): number of copies and disk class of their rule.</summary>
    public IReadOnlyList<LoadCephPoolDto> Pools { get; init; } = [];
}

/// <summary>An OSD host: number of OSDs, used and total bytes of its OSDs.</summary>
public sealed record LoadCephHostDto
{
    public string Name { get; init; } = "";
    public int Osds { get; init; }
    public long Total { get; init; }
    public long Used { get; init; }
}

/// <summary>A replicated pool: copies (size) and disk class of its CRUSH rule (null: all classes).</summary>
public sealed record LoadCephPoolDto
{
    public string Name { get; init; } = "";
    public int Size { get; init; }
    public string? DeviceClass { get; init; }
}

/// <summary>Latencies of an OSD (ms).</summary>
public sealed record LoadCephOsdDto
{
    public string Name { get; init; } = "";
    public string? Host { get; init; }
    public double? CommitLatencyMs { get; init; }
    public double? ApplyLatencyMs { get; init; }

    /// <summary>p95 of the commit / apply readings over the period (in-memory readings); null without readings.</summary>
    public double? CommitP95Ms { get; init; }

    public double? ApplyP95Ms { get; init; }

    /// <summary>Disk class (nvme, ssd, hdd); null if Ceph does not give it.</summary>
    public string? DeviceClass { get; init; }
}

/// <summary>Expected loading time of the Load report, in seconds.</summary>
public sealed record LoadReportEtaDto(double Seconds);

/// <summary>
///     Actual loading step of the Load report: rank out of total, key of the step (rrd, hardware, ceph, storages, report),
///     datacenter when there are several, progress within the step (null: unknown), failure that stays displayed until the end, expected remaining time.
/// </summary>
public sealed record LoadReportProgressDto(bool Known, bool Done, int Step, int Total, string Key, string? Datacenter, int? StepPercent, bool Failed, string? FailedKey,
    int? EtaSeconds, string? FailedDatacenter = null, bool FailedWhole = false);
