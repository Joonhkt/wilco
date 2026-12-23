using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Settings › Notifications › "In progress", pure core: for each ongoing event (a row of <c>notification_states</c>), the reason
///     why it was sent, or was not. Same decision order as <see cref="NotificationEngineRules.Step" />: datacenter silence, already
///     sent, no system, node in maintenance or offline, duration before alerting, otherwise next run.
///     An event whose measure is below the threshold has no row: it does not happen.
/// </summary>
public static class NotificationPendingRules
{
    /// <summary>Subjects of an event given by their identifier (lab environment): replaced by their name when known.</summary>
    public static IReadOnlyList<NotificationPendingItemDto> WithNames(IReadOnlyList<NotificationPendingItemDto> items, string eventId,
        IReadOnlyDictionary<string, string> names)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(names);
        return names.Count == 0 ? items
            : [.. items.Select(i => i.EventId == eventId && i.Subject is { } id && names.TryGetValue(id, out var name) ? i with { Subject = name } : i)];
    }

    /// <param name="states">Ongoing events.</param>
    /// <param name="rules">Effective rules.</param>
    /// <param name="defaults">Default thresholds.</param>
    /// <param name="configured">Systems configured and ready.</param>
    /// <param name="readyWebhooks">Ready webhooks (identifiers).</param>
    /// <param name="maintenanceNodes">Nodes in maintenance ("datacenter|node").</param>
    /// <param name="silences">End of the notification silence of each datacenter (by name); a past end is ignored.</param>
    /// <param name="now">Now.</param>
    /// <param name="bell">The bell is plugged in (as in the engine).</param>
    /// <param name="criticalPass">Datacenters (by name) whose silence lets critical events through.</param>
    public static IReadOnlyList<NotificationPendingItemDto> Explain(IReadOnlyCollection<NotificationState> states, IReadOnlyCollection<NotificationRuleDto> rules,
        NotificationDefaultsDto defaults, IReadOnlyCollection<IntegrationType> configured, IReadOnlyCollection<string> readyWebhooks,
        IReadOnlySet<string> maintenanceNodes, IReadOnlyDictionary<string, DateTimeOffset> silences, DateTimeOffset now, bool bell = false,
        IReadOnlySet<string>? criticalPass = null)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(configured);
        ArgumentNullException.ThrowIfNull(readyWebhooks);
        ArgumentNullException.ThrowIfNull(maintenanceNodes);
        ArgumentNullException.ThrowIfNull(silences);
        var byEvent = rules.GroupBy(r => r.EventId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var offline = states.Where(s => s.EventId == NotificationCatalog.NodeOffline)
            .Select(s => Parts(s.Key) is var (datacenter, subject) && subject is not null ? NotificationEngineRules.NodeKey(datacenter, subject) : "")
            .ToHashSet(StringComparer.Ordinal);

        var items = new List<NotificationPendingItemDto>();
        foreach (var state in states)
        {
            if (NotificationCatalog.Find(state.EventId) is not { } def || !byEvent.TryGetValue(def.Id, out var rule))
                continue;
            var (datacenter, subject) = Parts(state.Key);
            var item = new NotificationPendingItemDto(def.Id, NotificationEngineRules.EventLabel(def.Id, subject), datacenter, NotificationEngineRules.DisplaySubject(subject), state.FirstSeen, NotificationPendingReason.NextPass);
            var node = NodeOf(def.Id, datacenter, subject);
            var threshold = NotificationCatalog.Threshold(def, rule, defaults);
            var elapsed = (int)Math.Max(0, (now - state.FirstSeen).TotalMinutes);

            if (silences.TryGetValue(datacenter, out var until) && until > now && !(NotificationEngineRules.IsCritical(def.Id) && criticalPass?.Contains(datacenter) == true))
                items.Add(item with { Reason = NotificationPendingReason.DatacenterCut, Until = until });
            else if (state.SentAt is { } sent)
                items.Add(item with { Reason = NotificationPendingReason.Sent, SentAt = sent });
            else if (!rule.Immediate && !BellReachable(def.Id, rule, bell))
                items.Add(item with { Reason = NotificationPendingReason.NotImmediate });
            else if (NotificationCatalog.Targets(rule, configured).Count == 0 && NotificationCatalog.WebhookTargets(rule, readyWebhooks).Count == 0 && !BellReachable(def.Id, rule, bell))
                items.Add(item with { Reason = NotificationPendingReason.NoSystem });
            else if (node is not null && maintenanceNodes.Contains(node))
                items.Add(item with { Reason = NotificationPendingReason.Maintenance });
            else if (NotificationCatalog.Suppressed(def.Id, node, offline))
                items.Add(item with { Reason = NotificationPendingReason.NodeOffline });
            else if (def.Threshold == NotificationThresholdKind.Duration && now - state.FirstSeen < TimeSpan.FromMinutes(threshold ?? 0))
                items.Add(item with { Reason = NotificationPendingReason.WaitingDuration, Minutes = elapsed, ThresholdMinutes = threshold ?? 0 });
            else
                items.Add(item);
        }

        // What has not been sent first (that is the question), then the oldest first.
        return [.. items.OrderBy(i => i.Reason == NotificationPendingReason.Sent ? 1 : 0).ThenBy(i => i.Since).ThenBy(i => i.Label, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     The bell and the channels chosen by each person reach the event without a configured system, as in the engine: "As soon as it
    ///     happens" rule with a system checked, or a Health finding of the Backups family.
    /// </summary>
    private static bool BellReachable(string eventId, NotificationRuleDto rule, bool bell) =>
        bell && (rule is { Immediate: true, Systems.Count: > 0 } || (rule.Health && NotificationRouting.FamilyOfEvent(eventId) == BellFamily.Backups));

    /// <summary>Datacenter and subject of an "event|datacenter|subject" key.</summary>
    private static (string Datacenter, string? Subject) Parts(string key)
    {
        var parts = key.Split('|', 3);
        return (parts.Length > 1 ? parts[1] : "", parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null);
    }

    /// <summary>Node of an event, as the engine recorded it: node offline and updates (subject), storage of a node ("node/storage").</summary>
    private static string? NodeOf(string eventId, string datacenter, string? subject)
    {
        if (subject is null)
            return null;
        return eventId switch
        {
            NotificationCatalog.NodeOffline or NotificationCatalog.UpdatesPending => NotificationEngineRules.NodeKey(datacenter, subject),
            NotificationCatalog.StorageFull when !subject.StartsWith(NotificationEngineRules.InactivePrefix, StringComparison.Ordinal) && subject.Contains('/', StringComparison.Ordinal) => NotificationEngineRules.NodeKey(datacenter, subject[..subject.IndexOf('/', StringComparison.Ordinal)]),
            _ => null
        };
    }
}
