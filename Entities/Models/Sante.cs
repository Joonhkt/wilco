using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>What started a run of the health checks.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HealthTrigger>))]
public enum HealthTrigger
{
    /// <summary>API startup ("Check at startup" setting).</summary>
    Startup,

    /// <summary>Automatic run, every N hours.</summary>
    Scheduled,

    /// <summary>"Run the checks again" button (or for a single block).</summary>
    Manual,

    /// <summary>
    ///     After an action that changes the checked state (lock removed, node added or removed, maintenance finished, VM deleted): only the
    ///     datacenter affected, in the background; the due time of the scheduled check does not move.
    /// </summary>
    AfterChange
}

/// <summary>Kind of a result block.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HealthSectionKind>))]
public enum HealthSectionKind
{
    Datacenter,
    Pbs
}

/// <summary>Datacenter or PBS server checked (or to check).</summary>
public sealed record HealthTargetDto
{
    public HealthSectionKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
}

/// <summary>
///     Result of a datacenter or PBS server: each block has its own date (a block run again on its own is more recent than the others) and
///     is filtered on read according to what the person is allowed to see.
/// </summary>
public sealed record HealthSectionDto
{
    public HealthSectionKind Kind { get; init; }

    /// <summary>Identifier of the datacenter or PBS server.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset FinishedAt { get; init; }
    public HealthTrigger Trigger { get; init; }

    /// <summary>Person who requested the check (manual run), null for an automatic run.</summary>
    public string? RequestedBy { get; init; }

    /// <summary>Block could not be checked (unexpected exception): the reason, also included in <see cref="Skipped" />.</summary>
    public string? Error { get; init; }

    public IReadOnlyList<HealthFindingDto> Findings { get; init; } = [];

    /// <summary>Checks that could not be done on this block, with the reason.</summary>
    public IReadOnlyList<string> Skipped { get; init; } = [];

    /// <summary>"Checks not done" in the languages other than French ("en" → lines); removed on read.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? SkippedTexts { get; init; }

    public int Critical => Findings.Count(f => f.Severity == HealthSeverity.Critical);
    public int Warnings => Findings.Count(f => f.Severity == HealthSeverity.Warning);
    public int Infos => Findings.Count(f => f.Severity == HealthSeverity.Info);
    public double DurationSeconds => Math.Max(0, (FinishedAt - StartedAt).TotalSeconds);
}

/// <summary>A run of the checks (page header, history): finished, or in progress with its progress.</summary>
public sealed record HealthRunDto
{
    /// <summary>Identifier in the database (0 until the run is finished).</summary>
    public long Id { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    /// <summary>Fin, null tant qu'elle tourne.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    public HealthTrigger Trigger { get; init; }
    public string? RequestedBy { get; init; }

    /// <summary>Targeted blocks: null = all datacenters and PBS servers, otherwise these.</summary>
    public IReadOnlyList<HealthTargetDto>? Targets { get; init; }

    /// <summary>Blocks to check and blocks already checked (progress).</summary>
    public int Total { get; init; }

    public int Done { get; init; }

    /// <summary>Items found by severity, and blocks that could not be checked (finished run).</summary>
    public int Critical { get; init; }

    public int Warnings { get; init; }
    public int Infos { get; init; }
    public int Errors { get; init; }

    public bool IsFull => Targets is null;
    public double? DurationSeconds => FinishedAt is { } end ? Math.Max(0, (end - StartedAt).TotalSeconds) : null;
}

/// <summary>Scheduling state: run in progress, last full run, next automatic run.</summary>
public sealed record HealthStatusDto
{
    /// <summary>Run in progress (progress), null otherwise.</summary>
    public HealthRunDto? Current { get; init; }

    /// <summary>Last finished full run (all blocks), null before the very first one.</summary>
    public HealthRunDto? LastFull { get; init; }

    /// <summary>Last finished run, full or of a single block: its end changes at each new result.</summary>
    public DateTimeOffset? LastFinishedAt { get; init; }

    /// <summary>Next automatic run (interval counted from the start of the last full run).</summary>
    public DateTimeOffset? NextRunAt { get; init; }

    public int IntervalHours { get; init; }

    /// <summary>
    ///     Changes at each new result and at each "Ignore" or "Re-enable" decision: the open screens that count alerts
    ///     (Health, home, Datacenters) read again as soon as it changes, without waiting for the next check.
    /// </summary>
    public long Revision { get; init; }

    public bool Running => Current is not null;

    /// <summary>
    ///     Mere signal pushed by SignalR to a restricted reader (some datacenters only): neither run nor counters, the page reads
    ///     its filtered state again (<c>GET /api/health/status</c>).
    /// </summary>
    public bool Scoped { get; init; }
}

/// <summary>Summary of a block for the other screens (dashboard widget, Datacenters page): items by severity and date.</summary>
public sealed record HealthSummaryDto
{
    public HealthSectionKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>End of the last check of the block.</summary>
    public DateTimeOffset CheckedAt { get; init; }

    public int Critical { get; init; }
    public int Warnings { get; init; }
    public int Infos { get; init; }

    /// <summary>Block could not be checked at the last run.</summary>
    public bool Failed { get; init; }

    /// <summary>Health page filtered on this block.</summary>
    public string Link => $"/health?dc={Services.AppLinks.Dc(Id)}";
}

/// <summary>
///     Basis of the N+1 calculation: RAM actually used by the VMs (default, the one Proxmox reports) or configured RAM (former calculation, the
///     worst case where each VM takes back all its memory when restarting).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CapacityBasis>))]
public enum CapacityBasis
{
    Used,
    Configured
}

/// <summary>Receiving node if a node goes down: free RAM up to the threshold (100% minus the reserve), based on its actual used RAM.</summary>
public sealed record CapacityReceiverDto(string Node, long Free);
