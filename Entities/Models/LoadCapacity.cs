namespace Entities.Models;

// Capacity load report: fill rates, verdicts, N-1, CPU breakdown, builds, saturated VMs,
// limiting items. All shares are in % (0 to 100), bytes in bytes, CPU in logical cores (threads) used.

/// <summary>Capacity axis of a host or a cluster.</summary>
public enum LoadAxis
{
    Cpu,
    Ram,
    Storage,
    Iowait
}

/// <summary>Verdict of an axis: enough, short, or no measurement.</summary>
public enum LoadVerdict
{
    Enough,
    Short,
    Unknown
}

/// <summary>Timing of an action ("When" column of the limiting items).</summary>
public enum LoadWhen
{
    Immediate,
    VmRestart,
    MaintenanceWindow,
    Purchase,
    Watch
}

/// <summary>Severity of a limiting item, from most to least severe (sort order).</summary>
public enum LoadSeverity
{
    Critical,
    High,
    Medium,
    Low
}

/// <summary>Indicator of a resource in the node health.</summary>
public enum LoadLight
{
    Ok,
    Warning,
    Bad,
    Unknown
}

/// <summary>Group of a VM, from the configured name patterns (dev, ci, the rest).</summary>
public enum LoadVmGroup
{
    Dev,
    Ci,
    Other
}

/// <summary>Category of a saturated VM.</summary>
public enum LoadSaturation
{
    Anomaly,
    Undersized,
    Burst
}

/// <summary>Limiting item.</summary>
public enum LoadLimitKind
{
    HostCpu,
    Contention,
    VmUndersized,
    VmAnomaly,
    VmBurst,
    RamOvercommit,
    Swap,
    N1,
    LocalDisk,
    Ceph,
    Power
}

/// <summary>Origin of a measurement (traceability required by PO).</summary>
public enum LoadSource
{
    NodeRrd,
    GuestRrd,
    Ksm,
    Ceph,
    Hardware,
    Inventory,
    Setting,
    Redfish
}

/// <summary>Traceability of a measurement: sources, period covered, actual step and consolidation of the RRD (AVERAGE or MAX).</summary>
public sealed record LoadTraceDto
{
    public IReadOnlyList<LoadSource> Sources { get; init; } = [];
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public long? StepSeconds { get; init; }
    public string Cf { get; init; } = "";
}

/// <summary>Capacity thresholds and settings (catalog <c>ChargeSettings.Capacity*</c>), copied into the report for the screen.</summary>
public sealed record LoadCapacityThresholds
{
    public int TargetPercent { get; init; } = 70;
    public int CpuPercent { get; init; } = 80;
    public int RamPercent { get; init; } = 75;
    public int StoragePercent { get; init; } = 80;
    public int IowaitPercent { get; init; } = 5;
    public int ContentionPercent { get; init; } = 10;
    public int TrendDays { get; init; } = 14;
    public int BuildVcpu { get; init; } = 3;
    public int PowerPercent { get; init; } = 85;
    public int CephLatencyMs { get; init; } = 20;
    public int ContentionTop { get; init; } = 10;
    public int UndersizedPercent { get; init; } = 80;
    public int UndersizedHours { get; init; } = 10;
    public int AnomalyPercent { get; init; } = 95;
    public int AnomalyHours { get; init; } = 6;
    public int BurstPercent { get; init; } = 98;
    public int SwapMib { get; init; }
    public string DevPatterns { get; init; } = "";
    public string CiPatterns { get; init; } = "";
    public int WorkStartHour { get; init; } = 8;
    public int WorkEndHour { get; init; } = 19;

    /// <summary>Working days, 1 = Monday to 7 = Sunday.</summary>
    public IReadOnlyList<int> WorkDays { get; init; } = [1, 2, 3, 4, 5];
}

/// <summary>Capacity of a datacenter (field <see cref="LoadDatacenterDto.Capacity" />).</summary>
public sealed record LoadCapacityDto
{
    public LoadCapacityThresholds Thresholds { get; init; } = new();

    /// <summary>Cluster tiles: CPU, RAM, storage, IOwait, in this order.</summary>
    public IReadOnlyList<LoadFillDto> Axes { get; init; } = [];

    /// <summary>Cluster badge: short if any axis is short.</summary>
    public LoadVerdict Verdict { get; init; } = LoadVerdict.Unknown;

    public string VerdictText { get; init; } = "";
    public IReadOnlyList<LoadCapacityHostDto> Hosts { get; init; } = [];

    /// <summary>"If a node goes down"; null with fewer than two nodes.</summary>
    public LoadN1Dto? N1 { get; init; }

    /// <summary>The Node filter excludes nodes of the cluster: N-1 is not computed (it is read over all the nodes).</summary>
    public bool N1NodeFiltered { get; init; }

    public LoadCpuSplitDto CpuSplit { get; init; } = new();

    /// <summary>Concurrent load: the cluster first (<see cref="LoadConcurrencyDto.Node" /> null), then each node.</summary>
    public IReadOnlyList<LoadConcurrencyDto> Concurrency { get; init; } = [];

    public LoadBuildsDto Builds { get; init; } = new();
    public IReadOnlyList<LoadSaturatedVmDto> SaturatedVms { get; init; } = [];

    /// <summary>Limiting items, from most to least severe.</summary>
    public IReadOnlyList<LoadLimitDto> Limits { get; init; } = [];

    public IReadOnlyList<LoadNodeHealthDto> Health { get; init; } = [];

    /// <summary>Power supply (Redfish): next batch, always null here.</summary>
    public LoadPowerDto? Power { get; init; }

    /// <summary>CPU contention: PSI series per node and most affected VMs; null without a measurement.</summary>
    public LoadContentionDto? Contention { get; init; }

    /// <summary>Before / after: active reference of the datacenter against the current state; null without a reference.</summary>
    public LoadReferenceDto? Reference { get; init; }

    /// <summary>Target CPUs entered per node (hardware ordered, wilco data); empty if none entered.</summary>
    public IReadOnlyList<LoadCpuTargetDto> CpuTargets { get; init; } = [];

    /// <summary>Projection with the threads of the target CPUs; null without a target CPU.</summary>
    public LoadCpuProjectionDto? Projection { get; init; }

    /// <summary>Reading limits to keep in mind (texts ready to display).</summary>
    public IReadOnlyList<string> Caveats { get; init; } = [];
}

/// <summary>A point of a series (share in %, or cores for the breakdown).</summary>
public sealed record LoadPointDto
{
    public DateTimeOffset Time { get; init; }
    public double Value { get; init; }
}

/// <summary>Fill level of an axis: average, p95, peak and last point in %, quantities, verdict and projection.</summary>
public sealed record LoadFillDto
{
    public LoadAxis Axis { get; init; }
    public double? Average { get; init; }
    public double? P95 { get; init; }
    public double? Max { get; init; }
    public double? Last { get; init; }

    /// <summary>
    ///     Difference between the p95 and that of the period of the same length just before, in points (+4: rising); null if no previous
    ///     period was read, and for storage.
    /// </summary>
    public double? DeltaPoints { get; init; }

    /// <summary>Quantity used at the p95 (bytes for RAM and storage, threads for CPU); null for IOwait.</summary>
    public double? Used { get; init; }

    /// <summary>Capacity (bytes or threads); null for IOwait.</summary>
    public double? Total { get; init; }

    public LoadVerdict Verdict { get; init; } = LoadVerdict.Unknown;

    /// <summary>"Short of RAM", "Enough CPU", "Slow disks".</summary>
    public string VerdictText { get; init; } = "";

    /// <summary>Months before 100% (linear regression); null = unknown trend (zero or negative slope, history too short).</summary>
    public double? MonthsToFull { get; init; }

    /// <summary>"RAM: full in ~4 months" or "RAM: unknown trend"; empty for IOwait.</summary>
    public string ProjectionText { get; init; } = "";

    /// <summary>Quantity to add to bring the p95 back below the target fill level (bytes or threads); null if nothing is short.</summary>
    public double? Missing { get; init; }

    /// <summary>Series for the small chart (share in %).</summary>
    public IReadOnlyList<LoadPointDto> Points { get; init; } = [];

    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>Row of a host: its four axes and its verdict.</summary>
public sealed record LoadCapacityHostDto
{
    public string Node { get; init; } = "";
    public IReadOnlyList<LoadFillDto> Axes { get; init; } = [];
    public LoadVerdict Verdict { get; init; } = LoadVerdict.Unknown;
    public string VerdictText { get; init; } = "";
}

/// <summary>Loss of the largest node: does what is running fit on the others?</summary>
public sealed record LoadN1Dto
{
    /// <summary>Node removed: the most RAM, then the most threads.</summary>
    public string Node { get; init; } = "";

    public bool Fits { get; init; }
    public double Threads { get; init; }
    public double ThreadsLeft { get; init; }

    /// <summary>Threads used at the p95 by all the hosts together.</summary>
    public double? CpuUsedP95 { get; init; }

    public int VcpuRunning { get; init; }
    public double? CpuPercent { get; init; }
    public double? CpuMissing { get; init; }
    public double RamTotal { get; init; }
    public double RamLeft { get; init; }

    /// <summary>RAM used by the running guests (peak of their sum; allocated if no point was read).</summary>
    public double RamAllocatedRunning { get; init; }

    public double? RamPercent { get; init; }
    public double? RamMissing { get; init; }
    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>CPU breakdown: stacked area dev / ci / other over time and bars per host.</summary>
public sealed record LoadCpuSplitDto
{
    public IReadOnlyList<LoadSplitPointDto> Series { get; init; } = [];

    /// <summary>Physical cores of the cluster (hardware); null if a host is unreadable.</summary>
    public double? Cores { get; init; }

    public double Threads { get; init; }

    /// <summary>Threads of the target CPUs (entry of the hardware ordered; node without a target: its current threads); null without a target CPU.</summary>
    public double? TargetThreads { get; init; }

    public IReadOnlyList<LoadSplitHostDto> Hosts { get; init; } = [];
    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>A step of the breakdown: cores used per group.</summary>
public sealed record LoadSplitPointDto
{
    public DateTimeOffset Time { get; init; }
    public double Dev { get; init; }
    public double Ci { get; init; }
    public double Other { get; init; }
}

/// <summary>Bar of a host: the 5 VMs using the most on average, the rest, the overcommitment.</summary>
public sealed record LoadSplitHostDto
{
    public string Node { get; init; } = "";
    public double? Cores { get; init; }
    public double? Threads { get; init; }
    public int VcpuRunning { get; init; }

    /// <summary>vCPU en marche / threads.</summary>
    public double? RatioThreads { get; init; }

    /// <summary>Running vCPUs / physical cores.</summary>
    public double? RatioCores { get; init; }

    public IReadOnlyList<LoadSplitVmDto> Top { get; init; } = [];

    /// <summary>Cores used on average by the other VMs.</summary>
    public double OtherCores { get; init; }
}

public sealed record LoadSplitVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public LoadVmGroup Group { get; init; }

    /// <summary>Cores used on average over the period.</summary>
    public double AverageCores { get; init; }
}

/// <summary>Concurrent load: sum of the vCPUs used per step (24 h and working hours), host threads used.</summary>
public sealed record LoadConcurrencyDto
{
    public string? Node { get; init; }
    public double? Threads { get; init; }
    public double? Cores { get; init; }
    public double Peak { get; init; }
    public double P95 { get; init; }
    public double P99 { get; init; }
    public double? WorkPeak { get; init; }
    public double? WorkP95 { get; init; }
    public double? WorkP99 { get; init; }

    /// <summary>Threads used by the host at the p95 (node RRD).</summary>
    public double? HostThreadsP95 { get; init; }

    /// <summary>Threads used at the p95 / threads, in %.</summary>
    public double? ThreadsPercent { get; init; }

    /// <summary>Threads used at the p95 / physical cores, in %.</summary>
    public double? CoresPercent { get; init; }

    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>Simultaneous builds: dev VMs above the vCPU threshold, per step.</summary>
public sealed record LoadBuildsDto
{
    /// <summary>False as long as no dev pattern is configured: the screen says so instead of showing an empty chart.</summary>
    public bool HasDevGroup { get; init; }

    public int Peak { get; init; }

    /// <summary>Histogram: number of builds at the same time → cumulative duration.</summary>
    public IReadOnlyList<LoadBuildBarDto> Histogram { get; init; } = [];

    /// <summary>Hour × day heat map (local time).</summary>
    public IReadOnlyList<LoadBuildCellDto> Heat { get; init; } = [];

    public LoadTraceDto Trace { get; init; } = new();
}

public sealed record LoadBuildBarDto
{
    public int Builds { get; init; }

    /// <summary>Cumulative duration; null when the series has no known step ("duration unknown").</summary>
    public long? Seconds { get; init; }
}

public sealed record LoadBuildCellDto
{
    /// <summary>Day (<see cref="DayOfWeek" />, 0 = Sunday).</summary>
    public int Day { get; init; }

    public int Hour { get; init; }
    public double Average { get; init; }
    public int Max { get; init; }
}

/// <summary>Saturated VM (used / allocated): category, shares and durations.</summary>
public sealed record LoadSaturatedVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public LoadVmGroup Group { get; init; }
    public int VCpus { get; init; }
    public LoadSaturation Category { get; init; }
    public double AveragePercent { get; init; }
    public double PeakPercent { get; init; }

    /// <summary>Cumulative duration above the "undersized" threshold.</summary>
    public long BusySeconds { get; init; }

    /// <summary>Same duration scaled to a 30-day month (a shorter period is not extrapolated).</summary>
    public double BusyHoursPerMonth { get; init; }

    /// <summary>Longest uninterrupted duration at the "anomaly" threshold.</summary>
    public long LongestFullSeconds { get; init; }

    /// <summary>Cumulative duration at the ceiling ("bursts" threshold).</summary>
    public long CeilingSeconds { get; init; }
}

/// <summary>Row of the limiting items table.</summary>
public sealed record LoadLimitDto
{
    public LoadLimitKind Kind { get; init; }
    public string Finding { get; init; } = "";
    public double Measure { get; init; }
    public double Threshold { get; init; }

    /// <summary>Unit of the measurement and of the threshold: "%", "h", "Mio".</summary>
    public string Unit { get; init; } = "";

    public string Action { get; init; } = "";
    public LoadWhen When { get; init; }
    public LoadSeverity Severity { get; init; }

    /// <summary>Nodes concerned ("Node" filter).</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    /// <summary>What to show as concerned: nodes or VMs.</summary>
    public IReadOnlyList<string> Concerned { get; init; } = [];

    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>Card of a node in the health section: one indicator per resource, current CPU → target.</summary>
public sealed record LoadNodeHealthDto
{
    public string Node { get; init; } = "";
    public string? CpuModel { get; init; }

    /// <summary>Target CPU (entry of the hardware ordered); null if not entered.</summary>
    public string? CpuTarget { get; init; }

    public LoadLight Cpu { get; init; } = LoadLight.Unknown;
    public LoadLight Contention { get; init; } = LoadLight.Unknown;
    public LoadLight Ram { get; init; } = LoadLight.Unknown;
    public LoadLight Disk { get; init; } = LoadLight.Unknown;
    public LoadLight Power { get; init; } = LoadLight.Unknown;
    public LoadLight N1 { get; init; } = LoadLight.Unknown;
}

/// <summary>Power supply per node (Redfish): next batch.</summary>
public sealed record LoadPowerDto
{
    public IReadOnlyList<LoadPowerNodeDto> Nodes { get; init; } = [];
}

public sealed record LoadPowerNodeDto
{
    public string Node { get; init; } = "";
    public double? PeakWatts { get; init; }
    public double? AverageWatts { get; init; }
    public double? CapacityWatts { get; init; }
    public double? ProjectedPeakWatts { get; init; }

    /// <summary>Consumption at the time of the reading.</summary>
    public double? CurrentWatts { get; init; }

    /// <summary>True: the card gives neither peak nor average, <see cref="PeakWatts" /> is the instantaneous value (stated in the source).</summary>
    public bool Instantaneous { get; init; }

    /// <summary>Window (minutes) of the card's average and peak; null if instantaneous or not stated.</summary>
    public int? IntervalMinutes { get; init; }

    public LoadTraceDto Trace { get; init; } = new();
}

/// <summary>CPU contention (PSI "some"): series per node and p95 per VM.</summary>
public sealed record LoadContentionDto
{
    public IReadOnlyList<LoadContentionNodeDto> Nodes { get; init; } = [];

    /// <summary>Running VMs with the most contention, descending p95 ("VMs in contention shown" setting).</summary>
    public IReadOnlyList<LoadContentionVmDto> Vms { get; init; } = [];

    public LoadTraceDto Trace { get; init; } = new();
}

public sealed record LoadContentionNodeDto
{
    public string Node { get; init; } = "";

    /// <summary>CPU pressure of the host in %, one point per step.</summary>
    public IReadOnlyList<double> Points { get; init; } = [];

    public double? P95 { get; init; }
}

public sealed record LoadContentionVmDto
{
    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public string Node { get; init; } = "";
    public double? Average { get; init; }
    public double? P95 { get; init; }
    public double? Max { get; init; }
}

/// <summary>Before / after: saved reference, compared with the current state.</summary>
public sealed record LoadReferenceDto
{
    public DateTimeOffset SavedAt { get; init; }
    public string SavedBy { get; init; } = "";

    /// <summary>Period and value of the report when it was saved (month, MAX…).</summary>
    public string Timeframe { get; init; } = "";

    public string Cf { get; init; } = "";
    public IReadOnlyList<LoadReferenceRowDto> Rows { get; init; } = [];
}

public sealed record LoadReferenceRowDto
{
    /// <summary>Node; null for the cluster.</summary>
    public string? Node { get; init; }

    public string Measure { get; init; } = "";
    public double? Reference { get; init; }
    public double? Current { get; init; }
}
