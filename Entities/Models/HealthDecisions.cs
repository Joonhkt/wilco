using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Reason for ignoring a Health alert (required), or alert marked "Fixed".</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HealthIgnoreReason>))]
public enum HealthIgnoreReason
{
    /// <summary>The check is wrong about this object.</summary>
    FalsePositive,

    /// <summary>The risk is known and accepted (comment required: why).</summary>
    AcceptedRisk,

    /// <summary>Already planned: scheduled maintenance or open ticket.</summary>
    Planned,

    /// <summary>The check makes no sense here.</summary>
    NotApplicable,

    /// <summary>
    ///     Fixed: the alert leaves the counters until the next check of its block, which closes it if it is gone and
    ///     brings it back if it is still there (<see cref="Services.HealthAlertRules.Apply" />). This alert only, no duration, optional
    ///     comment.
    /// </summary>
    Resolved
}

/// <summary>Scope of a decision: this alert on this object, or this type of check everywhere (administrator).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HealthIgnoreScope>))]
public enum HealthIgnoreScope
{
    Alert,
    Check
}

/// <summary>End of a decision: reactivated by hand, duration elapsed, or lifted because the alert is getting worse.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HealthDecisionEnd>))]
public enum HealthDecisionEnd
{
    Reactivated,
    Expired,
    Aggravated,

    /// <summary>Alert gone from a checked block: its cause is fixed ("promised RAM", <see cref="Services.HealthAlertRules.EndsWithItsCause" />).</summary>
    Resolved
}

/// <summary>"Ignore" request for an alert (POST /api/health/decisions): the API finds the alert by its key in the last result.</summary>
public sealed record HealthIgnoreRequest
{
    /// <summary>Stable key of the alert (<see cref="HealthFindingDto.Key" />).</summary>
    public string Key { get; init; } = "";

    public HealthIgnoreScope Scope { get; init; }
    public HealthIgnoreReason Reason { get; init; }
    public string? Comment { get; init; }

    /// <summary>Duration in days (one of the durations offered, settings), null: until further notice.</summary>
    public int? Days { get; init; }
}

/// <summary>
///     Decision remembered for a Health alert: the alert is not deleted (it would come back on the next run), it leaves the
///     counters as long as the decision holds. Kept as history once over.
/// </summary>
public sealed record HealthDecisionDto
{
    public long Id { get; init; }
    public HealthIgnoreScope Scope { get; init; }

    /// <summary>Targeted check (<see cref="HealthFindingDto.Check" />).</summary>
    public required string Check { get; init; }

    /// <summary>Key of the alert ("this alert" scope), null for a type of check everywhere.</summary>
    public string? Key { get; init; }

    /// <summary>Datacenter or PBS server of the alert ("this alert" scope), null for a type of check everywhere.</summary>
    public string? SectionId { get; init; }

    public string? SectionName { get; init; }
    public required string Category { get; init; }

    /// <summary>Title of the alert when the decision was made.</summary>
    public required string Title { get; init; }

    /// <summary>Severity when the decision was made: a higher severity lifts the decision.</summary>
    public HealthSeverity Severity { get; init; }

    /// <summary>Items affected when the decision was made ("this alert" scope): a new item lifts the decision.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    public HealthIgnoreReason Reason { get; init; }
    public string? Comment { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Planned end, null: until further notice.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Person who reactivated the alert, "system" for an expiry or an automatic lift.</summary>
    public string? EndedBy { get; init; }

    public HealthDecisionEnd? End { get; init; }

    /// <summary>Why the decision ended (worsening: "warning → critical", new item…).</summary>
    public string? EndNote { get; init; }

    public bool Active => EndedAt is null;
}

/// <summary>Active decision and the findings it currently removes from the counters (none if the alert has gone since).</summary>
public sealed record HealthIgnoredDto
{
    public required HealthDecisionDto Decision { get; init; }
    public IReadOnlyList<HealthFindingDto> Findings { get; init; } = [];
}
