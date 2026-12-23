namespace Entities.Models;

/// <summary>Why an ongoing event has not been sent (yet), or how it was sent (Settings › Notifications › "Ongoing").</summary>
public enum NotificationPendingReason
{
    /// <summary>Already sent (only once as long as it lasts).</summary>
    Sent,

    /// <summary>The notifications of its datacenter are muted until a given time.</summary>
    DatacenterCut,

    /// <summary>"As soon as it happens" is unticked for this event.</summary>
    NotImmediate,

    /// <summary>No delivery system chosen and ready (mail, Teams, Odoo, webhook).</summary>
    NoSystem,

    /// <summary>Its node is in maintenance.</summary>
    Maintenance,

    /// <summary>Its node is offline: "node offline" speaks in its place.</summary>
    NodeOffline,

    /// <summary>The duration before alerting has not elapsed.</summary>
    WaitingDuration,

    /// <summary>All conditions are met: it goes out on the engine's next run.</summary>
    NextPass
}

/// <summary>An ongoing event (a row of <c>notification_states</c>) and the reason for its state.</summary>
/// <param name="EventId">Event from the catalog.</param>
/// <param name="Label">Label of the event.</param>
/// <param name="Datacenter">Datacenter (empty for a client).</param>
/// <param name="Subject">Subject (node, storage, VM, container…), null without a subject.</param>
/// <param name="Since">Since when the event has been going on.</param>
/// <param name="Reason">Reason for the state.</param>
/// <param name="SentAt">Time sent ("Sent" reason).</param>
/// <param name="Minutes">Minutes elapsed ("WaitingDuration" reason).</param>
/// <param name="ThresholdMinutes">Duration before alerting, in minutes ("WaitingDuration" reason).</param>
/// <param name="Until">End of the mute ("DatacenterCut" reason).</param>
public sealed record NotificationPendingItemDto(string EventId, string Label, string Datacenter, string? Subject, DateTimeOffset Since, NotificationPendingReason Reason,
    DateTimeOffset? SentAt = null, int? Minutes = null, int? ThresholdMinutes = null, DateTimeOffset? Until = null);

/// <summary>Ongoing events as seen by the notification engine, each with a state and its reason.</summary>
public sealed record NotificationPendingDto
{
    public IReadOnlyList<NotificationPendingItemDto> Items { get; init; } = [];
}
