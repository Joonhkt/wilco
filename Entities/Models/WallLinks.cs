namespace Entities.Models;

/// <summary>
///     Display link of a wall: the TV opens it without signing in. The token is never read again: only its fingerprint
///     is kept; <paramref name="Hint" /> shows the beginning of it so that it can be recognized.
/// </summary>
public sealed record WallLinkDto(
    long Id,
    string Label,
    string Hint,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastSeenAt);

/// <summary>New link: a name to recognize it ("Server room TV").</summary>
public sealed record WallLinkCreateRequest(string Label);

/// <summary>Link created: the full address (token included) is only given here, once.</summary>
public sealed record WallLinkCreatedDto(WallLinkDto Link, string Token)
{
    /// <summary>Never the token of the link.</summary>
    public override string ToString() => $"{nameof(WallLinkCreatedDto)} {{ Link = {Link}, Token = *** }}";
}

/// <summary>A node on the card of a datacenter: its dot (RAM).</summary>
public sealed record WallNodeView(string Name, bool Online, double Ram);

/// <summary>Card of a datacenter in the Datacenters block, already computed (fractions from 0 to 1).</summary>
public sealed record WallDatacenterView(string Name, bool Reachable, bool Slow, double Ram, double Cpu, double? Ceph, double? Storage, IReadOnlyList<WallNodeView> Nodes);

/// <summary>A row of the In progress block: label and, on the right, the progress or the time.</summary>
public sealed record WallOngoingRow(string Label, string Right);

/// <summary>Level of a status block: all good, warning or critical.</summary>
public enum WallLevel
{
    Ok,
    Warning,
    Critical
}

/// <summary>Measure of a dot in Problem machines.</summary>
public enum WallMeasure
{
    Cpu,
    Ram,

    /// <summary>VM that should be running (HA "started") and is stopped: always red.</summary>
    Stopped,

    /// <summary>Disk usage of a VM (QEMU agent, fullest volume).</summary>
    Disk,

    /// <summary>A service read in the VM (listening port) has disappeared: always red.</summary>
    ServiceStopped
}

/// <summary>Trend of a measure since the previous read (arrow): stable, rising, falling.</summary>
public enum WallTrend
{
    Flat,
    Up,
    Down
}

/// <summary>Dot of a problem machine: one failing measure, orange above the threshold, red above the critical threshold.</summary>
public sealed record WallPill(WallMeasure Measure, int Percent, bool Critical);

/// <summary>A problem machine: its name, the pool (customer) that holds it, its datacenter and its dots.</summary>
public sealed record WallMachineView(string Name, string? Pool, string Datacenter, IReadOnlyList<WallPill> Pills)
{
    /// <summary>Identity of the machine for tracking (datacenter and VM number); never displayed.</summary>
    public string Key { get; init; } = "";

    /// <summary>Minutes since the machine started failing (as seen by wilco); null: not tracked.</summary>
    public int? SinceMinutes { get; init; }

    public WallTrend Trend { get; init; }

    /// <summary>Has just started failing: blue background for a few seconds.</summary>
    public bool IsNew { get; init; }
}

/// <summary>A point of a node's curve (rrddata read): CPU, I/O wait and RAM, fractions from 0 to 1.</summary>
public sealed record WallCurvePoint(DateTimeOffset Time, double? Cpu, double? IoWait, double? Ram = null);

/// <summary>Measures read separately from the dashboard for a wall: node curves, VM disks and services (keys <see cref="WallExtras.NodeKey" />, <see cref="WallExtras.GuestKey" />).</summary>
public sealed record WallExtras
{
    public IReadOnlyDictionary<string, IReadOnlyList<WallCurvePoint>> Curves { get; init; } = new Dictionary<string, IReadOnlyList<WallCurvePoint>>();

    /// <summary>Fullest volume of the VM (0 to 1), read by the QEMU agent.</summary>
    public IReadOnlyDictionary<string, double> Disks { get; init; } = new Dictionary<string, double>();

    /// <summary>VMs whose services have been read.</summary>
    public IReadOnlyList<string> ServicesRead { get; init; } = [];

    /// <summary>VMs for which a service previously read has disappeared.</summary>
    public IReadOnlyList<string> ServicesStopped { get; init; } = [];

    /// <summary>Curves longer than one hour (Graphic), keys <see cref="WindowKey" />; read only for the requested windows.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<WallCurvePoint>> LongCurves { get; init; } = new Dictionary<string, IReadOnlyList<WallCurvePoint>>();

    public static string NodeKey(string datacenterId, string node) => $"{datacenterId}|{node}";

    /// <summary>Key of a long curve: the node and the rrddata period ("day", "week").</summary>
    public static string WindowKey(string datacenterId, string node, string timeframe) => $"{datacenterId}|{node}|{timeframe}";

    public static string GuestKey(string datacenterId, int vmId) => $"{datacenterId}|{vmId}";
}

/// <summary>A curve of a CPU pressure or IOwait block: values from 0 to 1 at regular steps (null: no measurement).</summary>
public sealed record WallCurve(string Name, IReadOnlyList<double?> Values);

/// <summary>Loss of the largest node of a datacenter: does what is running fit on the others? Shares from 0 to 100 of what remains (null: unreadable).</summary>
public sealed record WallLossView(string Datacenter, string Node, int? RamPercent, int? CpuPercent, bool Fits, WallLevel Level);

/// <summary>Machines of a datacenter ("by datacenter" display).</summary>
public sealed record WallMachineGroup(string Datacenter, int Count, IReadOnlyList<WallMachineView> Machines, int Hidden);

/// <summary>A node of a RAM, CPU pressure or IOwait block: value from 0 to 1 (null: unreadable), offline.</summary>
public sealed record WallNodeBar(string Datacenter, string Name, bool Online, double? Value);

/// <summary>A VM of VM list: its measures (0 to 1, null: unreadable) and the one used for ranking.</summary>
public sealed record WallVmRow(string Name, string Node, string Datacenter, double? Value, double? Cpu, double? Ram, double? Disk);

/// <summary>A row of a status block (backup, Ceph datacenter, probe, task, certificate) and its level.</summary>
public sealed record WallLine(string Label, string? Detail, WallLevel Level);

/// <summary>A block of the wall, in its place, with what it displays (only the fields of its kind are filled in).</summary>
public sealed record WallBlockView(WallBlockKind Kind, int X, int Y, int W, int H, int Page = 0)
{
    /// <summary>Problem machines: number of machines (all), then those displayed (single list) or grouped by datacenter.</summary>
    public int MachineCount { get; init; }

    public IReadOnlyList<WallMachineView> Machines { get; init; } = [];
    public int HiddenMachines { get; init; }
    public IReadOnlyList<WallMachineGroup> MachineGroups { get; init; } = [];
    public bool Grouped { get; init; }

    /// <summary>RAM, CPU pressure, IOwait: the nodes in descending order per datacenter, and those not displayed.</summary>
    public IReadOnlyList<WallNodeBar> NodeBars { get; init; } = [];

    public int HiddenNodes { get; init; }

    /// <summary>CPU pressure (average of the nodes) and IOwait (one node per curve): one-hour curves; empty: current values (bars).</summary>
    public IReadOnlyList<WallCurve> Curves { get; init; } = [];

    public DateTimeOffset? CurveFrom { get; init; }
    public DateTimeOffset? CurveTo { get; init; }

    /// <summary>Curves read but without enough measurements: "No measurement yet".</summary>
    public bool CurveWaiting { get; init; }

    /// <summary>If a node goes down: one row per datacenter.</summary>
    public IReadOnlyList<WallLossView> Loss { get; init; } = [];

    /// <summary>Status blocks: level, count and rows (backups, Ceph, probes, tasks, certificates).</summary>
    public WallLevel Level { get; init; }

    public int StatusCount { get; init; }
    public IReadOnlyList<WallLine> Lines { get; init; } = [];
    public int HiddenLines { get; init; }

    /// <summary>False: the source could not be read (Gatus not configured…); the block says so instead of showing "all good".</summary>
    public bool Readable { get; init; } = true;

    public IReadOnlyList<WallDatacenterView> Datacenters { get; init; } = [];
    public int HiddenDatacenters { get; init; }
    public double Warning { get; init; }
    public double Critical { get; init; }
    public int Criticals { get; init; }
    public IReadOnlyList<string> CriticalTitles { get; init; } = [];
    public int Warnings { get; init; }
    public int RunningVms { get; init; }
    public int Incidents { get; init; }
    public IReadOnlyList<string> IncidentClients { get; init; } = [];
    public IReadOnlyList<WallOngoingRow> Ongoing { get; init; } = [];
    public int Failures { get; init; }
    public int TaskCount { get; init; }

    /// <summary>Block of a module: its identifier (<c>ModuleWallBlock.Id</c>); filled in by its computation (level, count, rows).</summary>
    public string? Module { get; init; }

    // Wall arranged in columns.

    /// <summary>Position of the block in the wall's list (the editor finds the configured block again).</summary>
    public int Index { get; init; }

    public int Column { get; init; }
    public WallBlockSize Size { get; init; } = WallBlockSize.M;
    public bool Collapsed { get; init; }

    /// <summary>Chosen title; null: the name of the block.</summary>
    public string? Title { get; init; }

    /// <summary>Running VMs: the stopped ones too (null: not requested).</summary>
    public int? StoppedVms { get; init; }

    /// <summary>VM list: the rows, the ranking measure and those displayed in addition.</summary>
    public IReadOnlyList<WallVmRow> VmRows { get; init; } = [];

    public int HiddenVms { get; init; }
    public WallMetric Measure { get; init; }
    public IReadOnlyList<WallVmColumn> VmColumns { get; init; } = [];

    /// <summary>Graphic: thresholds drawn (fractions); null: no dotted lines.</summary>
    public double? WarningLine { get; init; }

    public double? CriticalLine { get; init; }

    /// <summary>Datacenters: without the CPU and Ceph line; Ceph: without the capacity.</summary>
    public bool HideDetail { get; init; }

    /// <summary>Failed tasks: period in hours.</summary>
    public int Hours { get; init; } = 24;

    /// <summary>Number: what is counted.</summary>
    public WallCount Count { get; init; }
}

/// <summary>
///     A wall ready to display: header (title, state of the datacenters) and computed blocks. Same rendering for /wall and for the TV of a
///     display link (which only receives this, never the inventory).
/// </summary>
public sealed record WallViewDto(
    string Title,
    bool ForceDark,
    int RefreshSeconds,
    int Rows,
    int DatacenterCount,
    int Down,
    IReadOnlyList<WallBlockView> Blocks,
    int Pages = 1,
    int PageSeconds = 30,
    IReadOnlyList<int>? PageColumns = null);
