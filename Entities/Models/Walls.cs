using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Block of a wall screen: those of the original /wall (extensible).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallBlockKind>))]
public enum WallBlockKind
{
    Datacenters,
    HealthAlerts,
    RunningVms,
    ClientIncidents,
    Ongoing,

    /// <summary>Problem machines: one row per machine, one dot per failing measure.</summary>
    Problems,

    /// <summary>Number: the number of problem machines in the datacenters of the block.</summary>
    ProblemCount,

    /// <summary>RAM per node (dots, by datacenter).</summary>
    NodeRam,

    /// <summary>CPU pressure per node.</summary>
    NodeCpu,

    /// <summary>I/O wait (IOwait) per node.</summary>
    NodeIoWait,

    /// <summary>Backups that failed or are more than 24 h old (Health items).</summary>
    FailedBackups,

    /// <summary>Ceph state (Ceph health of each datacenter, not the storage).</summary>
    CephState,

    /// <summary>Probes down (Gatus), counted over all the probes read.</summary>
    Probes,

    /// <summary>Proxmox and PBS tasks that failed over 24 h.</summary>
    FailedTasks,

    /// <summary>Expiring certificates (Health items).</summary>
    Certificates,

    /// <summary>"If a node goes down": with the largest node of each datacenter lost, does what is running fit on the others?</summary>
    NodeLoss,

    /// <summary>Block declared by a module (<see cref="WallBlockDto.Module" />, <c>Entities/Modules</c>, <c>WallBlocks</c>).</summary>
    Module,

    /// <summary>VM list: the N most (or least) loaded VMs for a measure, within the scope of the block.</summary>
    VmList,

    /// <summary>Graphic: a measure of the nodes over 1 h, 6 h, 24 h or 7 d, average or one curve per node, thresholds drawn.</summary>
    Chart
}

/// <summary>Height of a block in its column: small, medium, large.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallBlockSize>))]
public enum WallBlockSize
{
    S,
    M,
    L
}

/// <summary>Measure of a block: ranking of VM list, curve of the Graphic, gauge of Datacenters.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallMetric>))]
public enum WallMetric
{
    Cpu,
    Ram,
    Disk,
    IoWait
}

/// <summary>Window of the Graphic: 1 h, 6 h, 24 h, 7 days.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallWindow>))]
public enum WallWindow
{
    Hour,
    SixHours,
    Day,
    Week
}

/// <summary>What the Number block counts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallCount>))]
public enum WallCount
{
    Problems,
    Alerts,
    FailedTasks,
    FailedBackups,
    RunningVms
}

/// <summary>Additional column displayed in VM list.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallVmColumn>))]
public enum WallVmColumn
{
    Node,
    Datacenter,
    Cpu,
    Ram,
    Disk
}

/// <summary>Task family of Failed tasks (Proxmox type read by <c>WallColumns.TaskFamily</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallTaskFamily>))]
public enum WallTaskFamily
{
    Backup,
    Migration,
    Start,
    Stop,
    Other
}

/// <summary>Page of a wall arranged in columns: a tab in the editor, a page that rotates on the TV; 2, 3 or 4 equal columns.</summary>
public sealed record WallPageDto(int Columns);

/// <summary>Sorting of Problem machines: severity (worst first), longest-standing, most recent, name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WallSort>))]
public enum WallSort
{
    Severity,
    Longest,
    Newest,
    Name
}

/// <summary>
///     A block placed on the wall's grid (12 columns). <c>null</c>: the default from the Parameters (thresholds) or all datacenters.
///     <paramref name="DatacenterIds" />: numbers of the datacenters (<see cref="DatacenterDto.Number" />, never reused).
///     <paramref name="Page" />: page of the wall (0 = the first; pages rotate every <c>interface.murs.page-secondes</c>).
///     <paramref name="Grouped" />: Problem machines "by datacenter" (otherwise a single list sorted by <paramref name="Sort" />).
///     Thresholds of Problem machines per measure: RAM = <paramref name="WarningPercent" /> / <paramref name="CriticalPercent" />, CPU and Disk have their own;
///     <c>null</c>: that of the block, then that of the Parameters.
///     <paramref name="Module" />: identifier of a module's block (<see cref="WallBlockKind.Module" /> kind only).
/// </summary>
public sealed record WallBlockDto(
    WallBlockKind Kind,
    int X,
    int Y,
    int W,
    int H,
    IReadOnlyList<int>? DatacenterIds,
    int? WarningPercent,
    int? CriticalPercent,
    int? MaxRows,
    int Page = 0,
    bool Grouped = false,
    int? CpuWarning = null,
    int? CpuCritical = null,
    int? DiskWarning = null,
    int? DiskCritical = null,
    WallSort Sort = WallSort.Severity,
    string? Module = null)
{
    // Settings of the column editor: all optional, an earlier wall ignores them.

    /// <summary>Title of the block; null: the name of the block.</summary>
    public string? Title { get; init; }

    public WallBlockSize Size { get; init; } = WallBlockSize.M;

    /// <summary>Column of the block in its page (0 = the first); the order within the column is that of the block list.</summary>
    public int Column { get; init; }

    /// <summary>Collapsed: only its title bar is shown.</summary>
    public bool Collapsed { get; init; }

    /// <summary>Refresh of the block, slower than the wall; null: same as the wall.</summary>
    public int? RefreshSeconds { get; init; }

    /// <summary>Scope: nodes (names), tags, pools and customers (codes); null: all.</summary>
    public IReadOnlyList<string>? Nodes { get; init; }

    public IReadOnlyList<string>? Tags { get; init; }
    public IReadOnlyList<string>? Pools { get; init; }
    public IReadOnlyList<string>? Clients { get; init; }

    /// <summary>Measure (VM list, Graphic, gauge of Datacenters); null: the block's default one.</summary>
    public WallMetric? Measure { get; init; }

    /// <summary>VM list: least loaded first.</summary>
    public bool Ascending { get; init; }

    public IReadOnlyList<WallVmColumn>? VmColumns { get; init; }
    public WallWindow Window { get; init; } = WallWindow.Hour;

    /// <summary>Graphic: the highest value among the nodes (otherwise the average).</summary>
    public bool Peak { get; init; }

    /// <summary>Graphic: one curve per node (otherwise a single one).</summary>
    public bool PerNode { get; init; }

    /// <summary>Graphic: without the orange and red dotted lines.</summary>
    public bool HideThresholds { get; init; }

    /// <summary>Problem machines: monitored measures; null: all.</summary>
    public IReadOnlyList<WallMeasure>? Measures { get; init; }

    /// <summary>Problem machines: without the stopped VMs that should be running.</summary>
    public bool HideStopped { get; init; }

    /// <summary>Running VMs: also counts the stopped ones.</summary>
    public bool WithStopped { get; init; }

    /// <summary>Datacenters: without the CPU and Ceph line; Ceph state: without the capacity.</summary>
    public bool HideDetail { get; init; }

    /// <summary>Failed tasks: period in hours; null: 24 h.</summary>
    public int? Hours { get; init; }

    /// <summary>Failed tasks: Proxmox, PBS; null: both.</summary>
    public IReadOnlyList<EndpointKind>? Sources { get; init; }

    public IReadOnlyList<WallTaskFamily>? Families { get; init; }

    /// <summary>Health alerts: only the critical ones.</summary>
    public bool CriticalOnly { get; init; }

    /// <summary>Probes down: a group of probes; null: all.</summary>
    public string? Group { get; init; }

    /// <summary>If a node goes down: the lost node; null: the largest one of each datacenter.</summary>
    public string? LossNode { get; init; }

    /// <summary>Number: what is counted; null: the problem machines.</summary>
    public WallCount? Count { get; init; }
}

/// <summary>
///     Wall screen. <paramref name="Name" />: address <c>/wall/&lt;nom&gt;</c> ("principal": the main wall, address <c>/wall</c>).
///     <paramref name="RefreshSeconds" /> <c>null</c>: the global setting.
/// </summary>
public sealed record WallDto(
    int Id,
    string Name,
    string Title,
    bool IsMain,
    int? RefreshSeconds,
    bool ForceDark,
    IReadOnlyList<WallBlockDto> Blocks,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<WallPageDto>? Pages = null);

/// <summary>Creation or saving of a wall. The main wall keeps its name.</summary>
/// <remarks>
///     <paramref name="Pages" />: one entry per page of a wall arranged in columns; null: the old grid, without columns.
///     <paramref name="ExpectedUpdatedAt" />: <see cref="WallDto.UpdatedAt" /> of the wall as it was read; if it has changed since, the save is refused (409); null: no check.
/// </remarks>
public sealed record WallSaveRequest(
    string Name,
    string Title,
    int? RefreshSeconds,
    bool ForceDark,
    IReadOnlyList<WallBlockDto> Blocks,
    IReadOnlyList<WallPageDto>? Pages = null,
    DateTimeOffset? ExpectedUpdatedAt = null);
