using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Event found during an engine run: node offline, storage full, Health finding. <c>Node</c>: node concerned (cut by "node
///     offline" or a maintenance), null for a datacenter event; <c>Value</c>: measure compared with the threshold (fill level in %,
///     days left, number of times), null when the threshold only concerns the duration. <c>Title</c> and <c>LinkLabel</c>: rendered
///     in each recipient's language.
/// </summary>
public sealed record NotificationOccurrence(string EventId, string Datacenter, string? Subject, string? Node, LocalText Title, string? Link, int? Value = null,
    LocalText? LinkLabel = null, IReadOnlyList<NotificationChoice>? Choices = null)
{
    /// <summary>"event|datacenter|subject": the same from one run to the next as long as the event lasts.</summary>
    public string Key => $"{EventId}|{Datacenter}|{Subject}";
}

/// <summary>Response button of a Teams card ("Allow" / "Refuse" of an arming request): label in the language of the message.</summary>
public sealed record NotificationChoice(LocalText Label, string Url);

/// <summary>Ongoing event: since when, and when it was sent (only once as long as it lasts).</summary>
public sealed record NotificationState(string Key, string EventId, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? SentAt);

/// <summary>Sending decided: the event and the systems it goes to.</summary>
public sealed record NotificationSend(NotificationOccurrence Occurrence, IReadOnlyList<IntegrationType> Targets)
{
    /// <summary>Outgoing webhooks it also goes to (identifiers).</summary>
    public IReadOnlyList<string> Webhooks { get; init; } = [];

    /// <summary>"Recovered" message: the event sent earlier has ended.</summary>
    public bool Recovered { get; init; }

    /// <summary>"Still ongoing since…" reminder of an event already sent.</summary>
    public bool Reminder { get; init; }
}

public sealed record NotificationStep(IReadOnlyList<NotificationState> States, IReadOnlyList<NotificationSend> Sends);

/// <summary>
///     Engine of the "As soon as it happens" notifications, pure core: at each run, keeps the ongoing events (a missing event is
///     over, its row disappears) and sends those that pass their threshold, only once as long as they last, to the chosen systems
///     among those configured. A node offline or in maintenance cuts the other events of that node.
/// </summary>
public static class NotificationEngineRules
{
    /// <summary>"Storage full" title: a non-shared storage (node given) names its node, otherwise three mails look alike.</summary>
    public static LocalText StorageFullText(string storage, int percent, string? node) =>
        node is null
            ? LocalText.Format(() => Messages.Notif_Engine_StorageFull, storage, percent)
            : LocalText.Format(() => Messages.Notif_Engine_StorageFullOnNode, storage, percent, node);

    /// <summary>
    ///     Subject of a Health finding: an inactive storage (shared or PBS) has its own subject "inactif/nas-demo1", otherwise it shares
    ///     the fill-level key of the direct reading ("nas-demo1") and the first masks the other.
    /// </summary>
    public static string FindingSubject(string check, string? subject) =>
        subject is not null && check is "shared-storage-inactive" or "pbs-storage-inactive" ? InactivePrefix + subject : subject ?? check;

    /// <summary>Start of the internal subject of an inactive storage: used for the key only, never shown.</summary>
    public const string InactivePrefix = "inactif/";

    /// <summary>Maximum length of an event mail subject.</summary>
    public const int SubjectLength = 120;

    /// <summary>
    ///     Subject of an event mail: on one line, 120 characters at most, cut at the last whole cause (";" or "·"), otherwise at the
    ///     last word, and ending with a period when cut. The detail (failure causes, following VMs) stays in the message body, never in
    ///     the subject.
    /// </summary>
    public static string BoundSubject(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var line = string.Join(' ', subject.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (line.Length <= SubjectLength)
            return line;
        var head = line[..(SubjectLength - 1)];
        var cut = Math.Max(head.LastIndexOf(';'), head.LastIndexOf('·'));
        if (cut < SubjectLength / 2)
            cut = head.LastIndexOf(' ');
        if (cut < SubjectLength / 2)
            cut = head.Length;
        return head[..cut].TrimEnd(' ', ';', '·', ',', ':', '.') + ".";
    }

    /// <summary>Subject as the user reads it: the storage name, without the internal prefix of inactive storages.</summary>
    public static string? DisplaySubject(string? subject) =>
        subject is not null && subject.StartsWith(InactivePrefix, StringComparison.Ordinal) ? subject[InactivePrefix.Length..] : subject;

    /// <summary>Event label as the user reads it: "Shared storage inactive" for an inactive storage, otherwise that of the catalog.</summary>
    public static string EventLabel(string eventId, string? subject) =>
        eventId == NotificationCatalog.StorageFull && subject is not null && subject.StartsWith(InactivePrefix, StringComparison.Ordinal)
            ? Messages.Notif_Event_StockagePartageInactif
            : NotificationCatalog.Find(eventId)?.Label ?? eventId;

    /// <summary>Key of a node in the cut sets: "datacenter|node".</summary>
    public static string NodeKey(string datacenter, string node) => $"{datacenter}|{node}";

    /// <summary>Key prefix of the events of a source: "event|datacenter|" (or "…|subject" for a part of the source, a Docker host).</summary>
    public static string SourcePrefix(string eventId, string datacenter, string? subjectPrefix = null) => $"{eventId}|{datacenter}|{subjectPrefix}";

    /// <summary>
    ///     Frozen sources of an offline node: its local storages ("node/storage") and its pending updates (whole key) are not readable,
    ///     not over: otherwise "Recovered: Storage full" would be sent along with "Node offline".
    /// </summary>
    public static IReadOnlyList<string> OfflineNodeSources(string datacenter, string node) =>
        [SourcePrefix(NotificationCatalog.StorageFull, datacenter, $"{node}/"), SourcePrefix(NotificationCatalog.UpdatesPending, datacenter, node)];

    /// <summary>Frozen sources of a Docker host not read this round: its containers and the "host unreadable" event itself (whole key).</summary>
    public static IReadOnlyList<string> UnreadDockerHostSources(string datacenter, int vmId) =>
        [.. DockerContainerSources(datacenter, vmId), SourcePrefix(NotificationCatalog.DockerHostUnreadable, datacenter, $"{vmId}")];

    /// <summary>Stopped or failed containers of a Docker host: keep their state while the host is unreadable.</summary>
    public static IReadOnlyList<string> DockerContainerSources(string datacenter, int vmId) =>
        [SourcePrefix(NotificationCatalog.DockerStopped, datacenter, $"{vmId}/"), SourcePrefix(NotificationCatalog.DockerFailing, datacenter, $"{vmId}/")];

    /// <summary>
    ///     End of a notification silence of a datacenter: in 1 h, in 4 h, or at the next 8:00 (local time); never beyond
    ///     <paramref name="maxHours" />.
    /// </summary>
    public static DateTimeOffset SilenceEnd(NotificationSilenceChoice choice, DateTimeOffset localNow, int maxHours) =>
        SilenceEnd(choice, localNow, maxHours, TimeZoneInfo.CreateCustomTimeZone("fixed", localNow.Offset, "", ""));

    /// <summary>Like <see cref="SilenceEnd(NotificationSilenceChoice, DateTimeOffset, int)" />, the next 8:00 taking the offset of <paramref name="zone" /> on that date (eve of a time change).</summary>
    public static DateTimeOffset SilenceEnd(NotificationSilenceChoice choice, DateTimeOffset localNow, int maxHours, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var end = choice switch
        {
            NotificationSilenceChoice.OneHour => localNow.AddHours(1),
            NotificationSilenceChoice.FourHours => localNow.AddHours(4),
            _ => NextEight(localNow, zone)
        };
        var max = localNow.AddHours(Math.Max(1, maxHours));
        return end > max ? max : end;
    }

    private static DateTimeOffset NextEight(DateTimeOffset localNow, TimeZoneInfo zone)
    {
        // 8:00 of the target day, with that day's offset: on the eve of a time change, it is not today's.
        DateTimeOffset At(DateTime day)
        {
            var eight = DateTime.SpecifyKind(day.Date.AddHours(8), DateTimeKind.Unspecified);
            return new DateTimeOffset(eight, zone.GetUtcOffset(eight));
        }

        var local = TimeZoneInfo.ConvertTime(localNow, zone);
        var today = At(local.DateTime);
        return localNow < today ? today : At(local.DateTime.AddDays(1));
    }

    /// <summary>
    ///     Critical events: a notification silence that "lets critical ones through" still sends them (the datacenter or the node no
    ///     longer answers, quorum, HA, storage full or unreachable).
    /// </summary>
    private static readonly HashSet<string> _CriticalEvents =
    [
        NotificationCatalog.NodeOffline, NotificationCatalog.QuorumLost, NotificationCatalog.HaError, NotificationCatalog.StorageFull, NotificationCatalog.StorageUnreachable
    ];

    public static bool IsCritical(string eventId) => _CriticalEvents.Contains(eventId);

    /// <summary>Silence of the event's datacenter that holds it back: silenced, except a critical event of a silence that lets them through.</summary>
    public static bool IsHeldBack(string eventId, string datacenter, IReadOnlySet<string> silenced, IReadOnlySet<string> criticalPass) =>
        silenced.Contains(datacenter) && !(IsCritical(eventId) && criticalPass.Contains(datacenter));

    /// <summary>
    ///     Frozen sources of a silenced datacenter that lets critical events through: all its non-critical events (neither sent nor
    ///     "recovered"), the critical ones keep their tracking.
    /// </summary>
    public static IEnumerable<string> NonCriticalSources(string datacenter) =>
        NotificationCatalog.Events.Where(e => !IsCritical(e.Id)).Select(e => SourcePrefix(e.Id, datacenter));

    /// <summary>Datacenters (names) whose notifications are silenced at this instant: end of silence still to come.</summary>
    public static IReadOnlySet<string> Silenced(IEnumerable<(string Datacenter, DateTimeOffset Until)> silences, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(silences);
        return silences.Where(s => s.Until > now).Select(s => s.Datacenter).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    ///     Events to process this round: those of a silenced datacenter are removed, including those without a node (quorum, HA),
    ///     without being ended (its name goes to the frozen datacenters); once the silence is over, an event still ongoing is sent
    ///     normally.
    /// </summary>
    public static IReadOnlyList<NotificationOccurrence> WithoutSilenced(IEnumerable<NotificationOccurrence> occurrences, IReadOnlySet<string> silenced,
        IReadOnlySet<string>? criticalPass = null)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(silenced);
        criticalPass ??= new HashSet<string>(StringComparer.Ordinal);
        return [.. occurrences.Where(o => !IsHeldBack(o.EventId, o.Datacenter, silenced, criticalPass))];
    }

    /// <summary>
    ///     Keys to freeze this round: an event is only "recovered" if the source that produced it was read successfully. Frozen = every
    ///     event of an unreadable datacenter, or whose key starts with a prefix of an unreadable source (updates, Docker host); a prefix
    ///     without "|" or "/" at the end (client) denotes a whole key: client "AB" does not freeze "ABC".
    /// </summary>
    public static IReadOnlySet<string> FrozenKeys(IEnumerable<string> keys, IReadOnlySet<string> unreadDatacenters, IReadOnlySet<string> unreadSources)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(unreadDatacenters);
        ArgumentNullException.ThrowIfNull(unreadSources);
        return keys.Where(k => (k.Split('|') is { Length: >= 2 } parts && unreadDatacenters.Contains(parts[1]))
                               || unreadSources.Any(prefix => k.Equals(prefix, StringComparison.Ordinal)
                                                              || ((prefix.EndsWith('|') || prefix.EndsWith('/')) && k.StartsWith(prefix, StringComparison.Ordinal)))).ToHashSet(StringComparer.Ordinal);
    }

    public static NotificationStep Step(IReadOnlyCollection<NotificationState> states, IReadOnlyCollection<NotificationOccurrence> occurrences,
        IReadOnlyCollection<NotificationRuleDto> rules, NotificationDefaultsDto defaults, IReadOnlyCollection<IntegrationType> configured,
        IReadOnlySet<string> maintenanceNodes, DateTimeOffset now, IReadOnlyCollection<string>? webhooks = null, bool recovery = false,
        int reminderHours = 0, bool bell = false, IReadOnlySet<string>? ignored = null)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(occurrences);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(maintenanceNodes);
        var known = states.GroupBy(s => s.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var byEvent = rules.GroupBy(r => r.EventId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var offline = occurrences.Where(o => o.EventId == NotificationCatalog.NodeOffline && o.Node is not null)
            .Select(o => NodeKey(o.Datacenter, o.Node!)).ToHashSet(StringComparer.Ordinal);

        var kept = new List<NotificationState>();
        var sends = new List<NotificationSend>();
        foreach (var found in occurrences.DistinctBy(o => o.Key, StringComparer.Ordinal))
        {
            var occurrence = found;
            if (NotificationCatalog.Find(occurrence.EventId) is not { } def || !byEvent.TryGetValue(def.Id, out var rule))
                continue;
            var threshold = NotificationCatalog.Threshold(def, rule, defaults);
            // Measure below the threshold: the event does not happen (it ends if it was ongoing).
            if (!Reached(def.Threshold, threshold, occurrence.Value))
                continue;

            // Storage full: the message says which threshold was crossed.
            if (def.Id == NotificationCatalog.StorageFull && threshold is { } limit && occurrence.Value is not null)
                occurrence = occurrence with { Title = LocalText.Format(() => Messages.Notif_Engine_AboveThreshold, occurrence.Title, limit) };

            var state = known.TryGetValue(occurrence.Key, out var previous)
                ? previous with { LastSeen = now }
                : new NotificationState(occurrence.Key, def.Id, now, now, null);
            var node = occurrence.Node is { } n ? NodeKey(occurrence.Datacenter, n) : null;
            var muted = NotificationCatalog.Suppressed(def.Id, node, offline) || (node is not null && maintenanceNodes.Contains(node));
            var lasted = def.Threshold != NotificationThresholdKind.Duration || now - state.FirstSeen >= TimeSpan.FromMinutes(threshold ?? 0);
            var targets = NotificationCatalog.Targets(rule, configured);
            var hooks = NotificationCatalog.WebhookTargets(rule, webhooks ?? []);
            // The bell and the channels chosen by each person do not depend on a configured system, only on the rule; a Health finding of the
            // Backups family (VM without backup, PBS datastore soon full) gets there too as long as its row keeps "Health" checked.
            var reachable = targets.Count > 0 || hooks.Count > 0
                            || (bell && (rule is { Immediate: true, Systems.Count: > 0 } || (rule.Health && NotificationRouting.FamilyOfEvent(def.Id) == BellFamily.Backups)));
            if (state.SentAt is null && !muted && lasted && reachable)
            {
                state = state with { SentAt = now };
                sends.Add(new NotificationSend(occurrence, targets) { Webhooks = hooks });
            }
            // Reminder: the time of the last sending (SentAt) is moved forward at each reminder, FirstSeen keeps the duration of the event.
            else if (state.SentAt is { } sent && reminderHours > 0 && !muted && reachable && now - sent >= TimeSpan.FromHours(reminderHours))
            {
                state = state with { SentAt = now };
                var again = occurrence with { Title = LocalText.Format(() => Messages.Notif_Engine_Reminder, occurrence.Title, Duration(now - state.FirstSeen)) };
                sends.Add(new NotificationSend(again, targets) { Webhooks = hooks, Reminder = true });
            }

            kept.Add(state);
        }

        // Event sent then ended: a single "Recovered" message to the same systems (missing state = ended; an unreadable datacenter does not
        // get here, its states are frozen by the caller).
        if (recovery)
        {
            var current = kept.Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
            // Alert ignored: nothing was repaired, no "Recovered"; its state is forgotten.
            foreach (var ended in known.Values.Where(k => k.SentAt is not null && !current.Contains(k.Key) && ignored?.Contains(k.Key) != true))
            {
                if (NotificationCatalog.Find(ended.EventId) is not { } def || !byEvent.TryGetValue(def.Id, out var rule))
                    continue;
                var targets = NotificationCatalog.Targets(rule, configured);
                var hooks = NotificationCatalog.WebhookTargets(rule, webhooks ?? []);
                if (targets.Count == 0 && hooks.Count == 0)
                    continue;
                sends.Add(new NotificationSend(Recovered(ended, def.Id), targets) { Webhooks = hooks, Recovered = true });
            }
        }

        return new NotificationStep(kept, sends);
    }

    /// <summary>Occurrence "Recovered: node offline (pve2), after 12 min" (from the first to the last time seen: a pause of the rules does not lengthen the duration), rebuilt from the state key (event|datacenter|subject).</summary>
    private static NotificationOccurrence Recovered(NotificationState ended, string eventId)
    {
        var parts = ended.Key.Split('|', 3);
        var datacenter = parts.Length > 1 ? parts[1] : "";
        var subject = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
        var what = new LocalText(() => EventLabel(eventId, subject) + (DisplaySubject(subject) is { } shown ? $" ({shown})" : ""));
        return new NotificationOccurrence(eventId, datacenter, subject, null, LocalText.Format(() => Messages.Notif_Engine_Recovered, what, Duration(ended.LastSeen - ended.FirstSeen)), null);
    }

    /// <summary>Readable duration: minutes under one hour, hours under two days, days beyond.</summary>
    public static LocalText Duration(TimeSpan span)
    {
        var minutes = Math.Max(1, (int)span.TotalMinutes);
        return minutes switch
        {
            < 60 => LocalText.Format(() => Messages.Notif_Duration_Minutes, minutes),
            < 2 * 24 * 60 => LocalText.Format(() => Messages.Notif_Duration_Hours, minutes / 60),
            _ => LocalText.Format(() => Messages.Notif_Duration_Days, minutes / (24 * 60))
        };
    }

    /// <summary>
    ///     One-off event (backup run, end of maintenance, extension requested, token created): systems to send it to right away; none if
    ///     its rule does not have "As soon as it happens", if the measure stays below the threshold, or for an unknown event.
    /// </summary>
    public static IReadOnlyList<IntegrationType> Immediate(NotificationOccurrence occurrence, IReadOnlyCollection<NotificationRuleDto> rules,
        NotificationDefaultsDto defaults, IReadOnlyCollection<IntegrationType> configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return RuleReached(occurrence, rules, defaults) is { } rule ? NotificationCatalog.Targets(rule, configured) : [];
    }

    /// <summary>
    ///     One-off event that goes into the bell without any chosen system: its rule has "As soon as it happens" and its event allows it
    ///     (<see cref="NotificationEventDef.ImmediateInBell" />).
    /// </summary>
    public static bool ImmediateInBell(NotificationOccurrence occurrence, IReadOnlyCollection<NotificationRuleDto> rules, NotificationDefaultsDto defaults) =>
        RuleReached(occurrence, rules, defaults) is { Immediate: true } rule && NotificationCatalog.Find(rule.EventId) is { ImmediateInBell: true };

    /// <summary>One-off event: webhooks to send it to right away, same rules as <see cref="Immediate" />.</summary>
    public static IReadOnlyList<string> ImmediateWebhooks(NotificationOccurrence occurrence, IReadOnlyCollection<NotificationRuleDto> rules,
        NotificationDefaultsDto defaults, IReadOnlyCollection<string> ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        return RuleReached(occurrence, rules, defaults) is { } rule ? NotificationCatalog.WebhookTargets(rule, ready) : [];
    }

    /// <summary>Rule of the event if its measure reaches the threshold; null for an unknown event or below the threshold.</summary>
    private static NotificationRuleDto? RuleReached(NotificationOccurrence occurrence, IReadOnlyCollection<NotificationRuleDto> rules, NotificationDefaultsDto defaults)
    {
        ArgumentNullException.ThrowIfNull(occurrence);
        ArgumentNullException.ThrowIfNull(rules);
        if (NotificationCatalog.Find(occurrence.EventId) is not { } def || rules.LastOrDefault(r => r.EventId == def.Id) is not { } rule)
            return null;
        return Reached(def.Threshold, NotificationCatalog.Threshold(def, rule, defaults), occurrence.Value) ? rule : null;
    }

    /// <summary>Days left before a deadline, rounded up to the next day (0: past due).</summary>
    public static int DaysLeft(DateTimeOffset deadline, DateTimeOffset now) => Math.Max(0, (int)Math.Ceiling((deadline - now).TotalDays));

    /// <summary>
    ///     "Expiring lab environment" event: the days left (text and measure) are those of <paramref name="now" />. Rebuilt at sending
    ///     time so that the text says the time left then, not that of the start of the round (environment extended in the meantime).
    /// </summary>
    public static NotificationOccurrence LaboExpiring(string datacenter, string id, string name, string owner, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        var days = DaysLeft(expiresAt, now);
        return new NotificationOccurrence(NotificationCatalog.LaboExpiring, datacenter, id, null,
            LocalText.Format(() => Messages.Notif_Engine_LaboExpiring, name, owner, days), $"/lab/environments/{id}", days);
    }

    /// <summary>Threshold reached by the measure: fill level and repetitions above, deadline below; without a measure, always.</summary>
    public static bool Reached(NotificationThresholdKind kind, int? threshold, int? value) => (kind, threshold, value) switch
    {
        (_, null, _) or (_, _, null) => true,
        (NotificationThresholdKind.Fill or NotificationThresholdKind.Count, { } t, { } v) => v >= t,
        (NotificationThresholdKind.Deadline, { } t, { } v) => v <= t,
        _ => true
    };
}
