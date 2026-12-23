namespace Entities.Models;

/// <summary>Axis of a Load report recommendation: the six axes, in display order.</summary>
public enum LoadRecAxis
{
    Configuration,
    Cpu,
    Ram,
    Storage,
    Network,
    Hardware
}

/// <summary>To do, or already done (the opposite finding is read in the data: nothing to fix).</summary>
public enum LoadRecState
{
    Todo,
    Done
}

/// <summary>Where a recommendation's button leads: a section of the report (anchor) or a tool of the application.</summary>
public enum LoadRecLinkKind
{
    Section,
    Tool
}

/// <summary>Link of a recommendation: <see cref="Target" /> is the section (vcpu, memory, hosts, ceph) or the identifier of the tool.</summary>
public sealed record LoadRecLink(LoadRecLinkKind Kind, string Target, string Label);

/// <summary>
///     A recommendation computed by {app} from the report, without AI: one-line finding with figures, proposed action, link,
///     state. <see cref="Weight" /> (0 to 100) orders the importance; the recommendations already done come after the others.
/// </summary>
public sealed record LoadRecommendation
{
    public required string Id { get; init; }
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public LoadRecAxis Axis { get; init; }
    public required string Finding { get; init; }
    public required string Gesture { get; init; }
    public required LoadRecLink Link { get; init; }
    public LoadRecState State { get; init; }
    public int Weight { get; init; }
}

/// <summary>
///     Thresholds of the recommendations, read from the settings (Settings › Interface) and carried by the report: the same calculation runs on
///     the screen side and on the AI side.
/// </summary>
public sealed record LoadRecommendationThresholds
{
    /// <summary>Usage of a Ceph host (% of its OSDs) from which a recommendation appears.</summary>
    public int CephFullPercent { get; init; } = 70;

    /// <summary>I/O wait of a node (% of the time, peak) from which a recommendation appears.</summary>
    public int IowaitPercent { get; init; } = 30;

    /// <summary>Margin kept above the peak of cores used before saying that a VM has too many vCPUs, in %.</summary>
    public int VcpuHeadroomPercent { get; init; } = 25;

    /// <summary>RAM gap between nodes, in points (same setting as Health: "RAM gap between nodes").</summary>
    public int RamSpreadPoints { get; init; } = 10;

    /// <summary>Commit latency of an OSD (ms) from which a recommendation appears.</summary>
    public int OsdLatencyMs { get; init; } = 20;

    /// <summary>Recommendations shown straight away; the others are behind "Show the N others".</summary>
    public int MaxShown { get; init; } = 6;
}

/// <summary>
///     "Ask the AI" on the Load report: the same scope as the report displayed (the server rereads the report, nothing from the
///     client is sent as is to the AI) and the ticked axes.
/// </summary>
public sealed record AiLoadAdviceRequest
{
    public string? Datacenter { get; init; }
    public string? Node { get; init; }
    public string Timeframe { get; init; } = "month";
    public string Cf { get; init; } = "MAX";
    public IReadOnlyList<LoadRecAxis> Axes { get; init; } = [];
}

/// <summary>AI suggestions for an axis: a few short lines.</summary>
public sealed record AiLoadAdviceSection
{
    public LoadRecAxis Axis { get; init; }
    public IReadOnlyList<string> Items { get; init; } = [];
}

/// <summary>AI answer on the Load report, one block per axis requested; refusal: <see cref="Refused" /> and no block.</summary>
public sealed record AiLoadAdviceDto
{
    public DateTimeOffset GeneratedAt { get; init; }
    public bool Refused { get; init; }
    public IReadOnlyList<AiLoadAdviceSection> Sections { get; init; } = [];
}
