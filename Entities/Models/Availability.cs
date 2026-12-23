using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>What availability is measured for: a host, the cluster of a datacenter, a PBS server.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AvailabilityKind>))]
public enum AvailabilityKind
{
    Node,
    Cluster,
    Pbs
}

/// <summary>State recorded over an interval.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AvailabilityState>))]
public enum AvailabilityState
{
    /// <summary>Up: node online, quorum held, PBS reachable with its datastores readable.</summary>
    Up,

    /// <summary>Down: node offline, quorum lost or cluster unreachable, PBS unreachable.</summary>
    Down,

    /// <summary>Maintenance started by the application: neither for nor against, stated separately.</summary>
    Maintenance
}

/// <summary>A recorded interval: from <paramref name="Start" /> to <paramref name="End" /> (last reading), in a single state.</summary>
public sealed record AvailabilitySpan(DateTimeOffset Start, DateTimeOffset End, AvailabilityState State);

/// <summary>A reading: the state of a subject (named node, or empty for the cluster and the PBS) at one check pass.</summary>
public sealed record AvailabilityObservation(AvailabilityKind Kind, string Subject, AvailabilityState State);

/// <summary>Availability of a subject over a period (30 days, 90 days, 12 months).</summary>
public sealed record AvailabilityFiguresDto
{
    /// <summary>Share of the measured time, maintenance excluded, spent up (0 to 100); null: nothing measured.</summary>
    public double? Percent { get; init; }

    /// <summary>Outages (consecutive down intervals) and their total duration.</summary>
    public int Outages { get; init; }

    public long DownSeconds { get; init; }

    /// <summary>Time in maintenance started by the application, excluded from the calculation.</summary>
    public long MaintenanceSeconds { get; init; }

    /// <summary>Time without measurement (application stopped) since the measurement started, neither for nor against.</summary>
    public long UnmeasuredSeconds { get; init; }

    /// <summary>Start of the measurement if it falls within the period (commissioning), null otherwise.</summary>
    public DateTimeOffset? Since { get; init; }
}

/// <summary>A row of the report: a host, a cluster or a PBS.</summary>
public sealed record AvailabilityRowDto
{
    public AvailabilityKind Kind { get; init; }

    /// <summary>Datacenter (host, cluster) or PBS server.</summary>
    public string Id { get; init; } = "";

    /// <summary>Name of the node (host), null for a cluster or a PBS.</summary>
    public string? Node { get; init; }

    /// <summary>Name of the datacenter or PBS.</summary>
    public string Name { get; init; } = "";

    public AvailabilityFiguresDto Days30 { get; init; } = new();
    public AvailabilityFiguresDto Days90 { get; init; } = new();
    public AvailabilityFiguresDto Months12 { get; init; } = new();
}

/// <summary>Reports › Availability and "Availability 30 d" tiles of the pages.</summary>
public sealed record AvailabilityReportDto
{
    /// <summary>Target (green above) and red threshold, in % (settings).</summary>
    public double Objective { get; init; } = 99.9;

    public double Critical { get; init; } = 99;

    public DateTimeOffset At { get; init; }

    public IReadOnlyList<AvailabilityRowDto> Rows { get; init; } = [];
}
