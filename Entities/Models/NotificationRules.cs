namespace Entities.Models;

/// <summary>Kind of an event's threshold: its default value is set at the top of Settings › Notifications.</summary>
public enum NotificationThresholdKind
{
    /// <summary>No threshold.</summary>
    None,

    /// <summary>Duration before alerting, in minutes (the event must last at least that long).</summary>
    Duration,

    /// <summary>Remplissage, en %.</summary>
    Fill,

    /// <summary>Due date, in days.</summary>
    Deadline,

    /// <summary>Number of repetitions.</summary>
    Count
}

/// <summary>An event of the catalog (Settings › Notifications): its group, its label, its threshold, what applies to it.</summary>
public sealed record NotificationEventDef
{
    public required string Id { get; init; }
    public required string Group { get; init; }
    public required string Label { get; init; }
    public NotificationThresholdKind Threshold { get; init; }

    /// <summary>Health checks that show it; empty: the Health column does not apply.</summary>
    public IReadOnlyList<string> HealthChecks { get; init; } = [];

    /// <summary>The weekly report can mention it.</summary>
    public bool ReportApplicable { get; init; } = true;

    /// <summary>Details under the label ("mutes the other notifications of this node").</summary>
    public string? Note { get; init; }

    public bool DefaultHealth { get; init; }
    public bool DefaultReport { get; init; }
    public bool DefaultImmediate { get; init; }

    /// <summary>"As soon as it happens" ticked is enough for the bell, without a chosen system (backup run with warnings).</summary>
    public bool ImmediateInBell { get; init; }
    public IReadOnlyList<IntegrationType> DefaultSystems { get; init; } = [];

    public bool HealthApplicable => HealthChecks.Count > 0;
}

/// <summary>Rule of an event: where it goes (Health, report, immediate sending to the chosen systems) and its own threshold.</summary>
public sealed record NotificationRuleDto
{
    public required string EventId { get; init; }
    public bool Health { get; init; }
    public bool Report { get; init; }
    public bool Immediate { get; init; }
    public IReadOnlyList<IntegrationType> Systems { get; init; } = [];

    /// <summary>Chosen outgoing webhooks (identifiers): each one is an additional delivery system.</summary>
    public IReadOnlyList<string> Webhooks { get; init; } = [];

    /// <summary>Threshold specific to the row, in the unit of its kind; null: the default threshold.</summary>
    public int? Threshold { get; init; }
}

/// <summary>Default thresholds, one per kind.</summary>
public sealed record NotificationDefaultsDto(int DurationMinutes, int FillPercent, int DeadlineDays, int Count);

/// <summary>Settings › Notifications page: the catalog, the rules (the saved ones, otherwise the defaults), the configured systems.</summary>
public sealed record NotificationRulesDto
{
    public IReadOnlyList<NotificationEventDef> Events { get; init; } = [];
    public IReadOnlyList<NotificationRuleDto> Rules { get; init; } = [];
    public IReadOnlyList<IntegrationType> Configured { get; init; } = [];

    /// <summary>Outgoing webhooks declared in Integrations: one badge each in "To".</summary>
    public IReadOnlyList<NotificationWebhookRef> Webhooks { get; init; } = [];

    public NotificationDefaultsDto Defaults { get; init; } = new(1, 80, 30, 5);
}

/// <summary>Saving the rules (all the rows displayed).</summary>
public sealed record NotificationRulesUpdate
{
    public IReadOnlyList<NotificationRuleDto> Rules { get; init; } = [];
}
