using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     "As soon as it happens" notifications (Settings › Notifications): at the set interval, collects the ongoing events
///     (offline nodes, filled storages, expiring lab, clients failing live, the rest from the last Health result) and sends those that pass
///     their
///     threshold, only once as long as they last (<c>notification_states</c> table), to the chosen systems
///     (<see cref="NotificationEngineRules" />).
/// </summary>
internal sealed class NotificationEngine(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IHealthService health,
    INotificationRulesService rules,
    INotificationService notifications,
    INotificationSilenceService silences,
    MaintenanceRegistry maintenances,
    ClientChecksStore clientChecks,
    IReportsService reports,
    IDockerService docker,
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<NotificationEngine> logger,
    IBellPosts? posts = null,
    IRightsService? rights = null) : BackgroundService
{
    /// <summary>Checks read live by the engine: their Health finding (a few hours old) is not taken over.</summary>
    private static readonly HashSet<string> _Live = new(StringComparer.Ordinal) { HealthCheckIds.NodeOffline, HealthCheckIds.StorageFull };

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(15, settings.GetInteger(NotificationsSettings.EngineSeconds)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await lifetime.WaitStartedAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                // One interval first: startup (inventory, restored Health) comes before the first round.
                await Task.Delay(Interval, time, stoppingToken);
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                // Any error (database, unreachable datacenter): an exception escaping from here would stop the API; new attempt at the next round.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Notifications : tour en échec, nouvel essai dans {Interval}", Interval);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }

    /// <summary>One round: events collected, states updated in the database (before sending: never two sends), then sends.</summary>
    internal async Task RunOnceAsync(CancellationToken ct)
    {
        // Expired admin requests: moved to "expired" and notified here, even without any "As soon as it happens" rule checked elsewhere.
        if (rights is not null)
            await rights.ExpireDueAsync(ct);
        var current = await rules.RulesAsync(ct);
        if (!current.Any(r => r.Immediate))
            return;
        var configured = await rules.ConfiguredAsync(ct);
        var hooks = await rules.ReadyWebhooksAsync(ct);
        var (occurrences, unread, muted, unreadSources, ignored) = await CollectAsync(ct);
        var now = time.GetUtcNow();

        NotificationStep step;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var rows = await db.NotificationStates.ToListAsync(ct);
            // Datacenter or source unreadable this round (updates, Docker host): its ongoing events are kept as they are (neither ended
            // nor "restored", nor sent again).
            var frozen = NotificationEngineRules.FrozenKeys(rows.Select(r => r.Key), unread, unreadSources);
            var states = rows.Where(r => !frozen.Contains(r.Key)).Select(r => new NotificationState(r.Key, r.EventId, r.FirstSeen, r.LastSeen, r.SentAt)).ToList();
            // An event whose state is frozen is neither sent again nor counted again this round.
            step = NotificationEngineRules.Step(states, [.. occurrences.Where(o => !frozen.Contains(o.Key))], current, rules.Defaults, configured, muted,
                now, hooks, settings.GetBoolean(NotificationsSettings.RecoveryMessage), (int)Math.Clamp(settings.GetInteger(NotificationsSettings.ReminderHours), 0, 720),
                bell: posts is not null, ignored: ignored);

            var kept = step.States.ToDictionary(s => s.Key, StringComparer.Ordinal);
            // A frozen state stays as is, even if an event with the same key comes up this round (otherwise the row would be added a
            // second time and the whole round would fail).
            foreach (var key in frozen)
                kept.Remove(key);
            foreach (var row in rows.Where(r => !frozen.Contains(r.Key)))
            {
                if (kept.Remove(row.Key, out var state))
                    (row.LastSeen, row.SentAt) = (state.LastSeen, state.SentAt);
                else
                    db.NotificationStates.Remove(row);
            }

            db.NotificationStates.AddRange(kept.Values.Select(s => new NotificationStateRow
            {
                Key = s.Key, EventId = s.EventId, FirstSeen = s.FirstSeen, LastSeen = s.LastSeen, SentAt = s.SentAt
            }));
            await db.SaveChangesAsync(ct);
        }

        foreach (var planned in step.Sends)
        {
            var send = await FreshAsync(planned, ct);
            var link = NotificationEvents.Link(send.Occurrence);
            if (send.Targets.Count > 0)
                await notifications.SendEventAsync(send.Targets, () => NotificationEvents.Texts(send.Occurrence), link, AppUser.System);
            if (send.Webhooks.Count > 0)
                await notifications.SendWebhooksAsync(send.Webhooks, () => NotificationEvents.ToWebhook(send.Occurrence, now), link, AppUser.System);
            // Every notification also in the bell; a reminder adds nothing, a new episode of the same object rings again.
            if (posts is not null)
                await posts.PostEventAsync(send.Occurrence, send.Reminder ? BellPostKind.Reminder : send.Recovered ? BellPostKind.Recovered : BellPostKind.New,
                    send.Targets.Contains(IntegrationType.Smtp));
        }
    }

    /// <summary>
    ///     The reminder of a lab environment says the time left at send time (read again from the database: the round may be long, the environment
    ///     extended).
    /// </summary>
    private async Task<NotificationSend> FreshAsync(NotificationSend send, CancellationToken ct)
    {
        if (send.Occurrence is not { EventId: NotificationCatalog.LaboExpiring, Subject: { } id } occurrence)
            return send;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LaboEnvironments.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) is { } env
            ? send with { Occurrence = NotificationEngineRules.LaboExpiring(occurrence.Datacenter, env.Id, env.Name, env.OwnerName, env.ExpiresAt, time.GetUtcNow()) }
            : send;
    }

    /// <summary>
    ///     Ongoing events, datacenters unreadable this round, nodes in maintenance ("datacenter|node"), keys of the ignored Health alerts
    ///     (never "restored").
    /// </summary>
    private async Task<(List<NotificationOccurrence> Occurrences, HashSet<string> Unread, HashSet<string> Muted, HashSet<string> UnreadSources, HashSet<string> Ignored)>
        CollectAsync(CancellationToken ct)
    {
        var occurrences = new List<NotificationOccurrence>();
        var unread = new HashSet<string>(StringComparer.Ordinal);
        var muted = new HashSet<string>(StringComparer.Ordinal);
        var unreadSources = new HashSet<string>(StringComparer.Ordinal);
        var all = await datacenters.GetAllAsync(ct);
        foreach (var dc in all)
        {
            try
            {
                var nodes = await inventory.GetNodesAsync(dc, ct);
                var storages = await inventory.GetStoragesAsync(dc, ct);
                var cluster = maintenances.ActiveCluster(dc.Id) is not null;
                var inMaintenance = maintenances.ActiveIn(dc.Id);
                foreach (var node in nodes.Where(n => cluster || inMaintenance.ContainsKey(n.Name)))
                    muted.Add(NotificationEngineRules.NodeKey(dc.Name, node.Name));
                // Node offline: its storages turn to "unknown" and its updates can no longer be read, this is not a restoration.
                foreach (var node in nodes.Where(n => n.Status == "offline"))
                    unreadSources.UnionWith(NotificationEngineRules.OfflineNodeSources(dc.Name, node.Name));
                occurrences.AddRange(nodes.Where(n => n.Status == "offline").Select(n => new NotificationOccurrence(NotificationCatalog.NodeOffline, dc.Name, n.Name,
                    n.Name, LocalText.Format(() => Messages.Notif_Engine_NodeOffline, n.Name), AppLinks.Node(dc.Id, n.Name))));
                occurrences.AddRange(storages.Where(s => s is { Active: true, Total: > 0 }).Select(s => new NotificationOccurrence(NotificationCatalog.StorageFull,
                    dc.Name, s.Shared ? s.Storage : $"{s.Node}/{s.Storage}", s.Shared ? null : s.Node,
                    NotificationEngineRules.StorageFullText(s.Storage, Percent(s.Used, s.Total), s.Shared ? null : s.Node),
                    s.Shared ? AppLinks.Datacenter(dc.Id) : AppLinks.Node(dc.Id, s.Node), Percent(s.Used, s.Total))));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                unread.Add(dc.Name);
                logger.LogWarning(ex, "Notifications : datacenter {Datacenter} illisible ce tour-ci", dc.Name);
            }

            // Pending packages: last reading of the Updates report (read again in the background), never one more read.
            try
            {
                occurrences.AddRange((await reports.UpdatesAsync(dc.Id, false, ct)).Where(u => u.Packages.Count > 0).Select(u => new NotificationOccurrence(
                    NotificationCatalog.UpdatesPending, dc.Name, u.Node, u.Node,
                    LocalText.Format(() => Messages.Notif_Engine_Updates, u.Node, u.Packages.Count), "/reports/updates")));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                unreadSources.Add(NotificationEngineRules.SourcePrefix(NotificationCatalog.UpdatesPending, dc.Name));
                logger.LogDebug(ex, "Notifications : mises à jour de {Datacenter} non lues", dc.Name);
            }
        }

        await DockerAsync(all, occurrences, unreadSources, ct);

        // Ready lab environments: days left before expiration, compared to the threshold of "Lab environment expiring".
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var names = all.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
            var labo = await db.LaboEnvironments.AsNoTracking().Where(e => e.State == LaboState.Ready).ToListAsync(ct);
            occurrences.AddRange(labo.Select(e =>
                NotificationEngineRules.LaboExpiring(names.GetValueOrDefault(e.DatacenterId, ""), e.Id, e.Name, e.OwnerName, e.ExpiresAt, now)));
        }

        // Clients whose last background check has a critical line (VPN, services, certificate…).
        // Client in its maintenance window: nothing is notified and its events are frozen (no wrong "Restored"); once the window is
        // over, an alert still there notifies normally.
        var localNow = time.GetLocalNow().DateTime;
        foreach (var inWindow in clientChecks.All.Values.Where(c => ClientCheckRules.InWindow(c, localNow) == true))
            unreadSources.Add(NotificationEngineRules.SourcePrefix(NotificationCatalog.ClientCheckFailed, "", inWindow.Code));
        occurrences.AddRange(clientChecks.All.Values.Where(c => ClientCheckRules.InWindow(c, localNow) != true && c.Lines.Any(l => l.Level == ClientCheckLevel.Critical)).Select(c =>
            new NotificationOccurrence(NotificationCatalog.ClientCheckFailed, "", c.Code, null,
                LocalText.Format(() => Messages.Notif_Engine_ClientCheck, c.Code), $"/clients/{c.Code}")));

        occurrences.AddRange((await health.CurrentFindingsAsync(ct)).Select(FromFinding).OfType<NotificationOccurrence>());
        // Alert ignored (Health › Ignore): nothing was repaired, no "Restored"; re-enabled and still there, it starts again as new.
        var ignored = (await health.IgnoredFindingsAsync(ct)).Select(FromFinding).OfType<NotificationOccurrence>().Select(o => o.Key).ToHashSet(StringComparer.Ordinal);

        // Datacenter with silenced notifications: its events are removed and frozen (neither sent nor "restored"); once the silence is over,
        // an event still ongoing goes out normally.
        var silenced = await silences.SilencedNamesAsync(ct);
        // Silence that lets critical ones through: only the non-critical events of the datacenter are frozen, the critical ones keep their tracking.
        var criticalPass = await silences.CriticalPassNamesAsync(ct);
        unread.UnionWith(silenced.Where(d => !criticalPass.Contains(d)));
        unreadSources.UnionWith(silenced.Where(criticalPass.Contains).SelectMany(NotificationEngineRules.NonCriticalSources));
        return ([.. NotificationEngineRules.WithoutSilenced(occurrences, silenced, criticalPass)], unread, muted, unreadSources, ignored);
    }

    /// <summary>
    ///     Event of a Health finding; null: check read live elsewhere or without an event. Also sent to channels without an account:
    ///     without a wall name (<see cref="HealthWallScope.Anonymous" />).
    /// </summary>
    private static NotificationOccurrence? FromFinding(HealthFindingDto finding) =>
        finding.Check is not { } check || _Live.Contains(check) || NotificationCatalog.OfHealthCheck(check) is not { } def
            ? null
            // Title written in each recipient's language (Health wrote it in each language).
            : new NotificationOccurrence(def.Id, finding.DatacenterName ?? "", NotificationEngineRules.FindingSubject(check, finding.Subject), null,
                new LocalText(() => HealthTexts.InLanguage(finding, HealthTexts.Current).Title), HealthWallScope.Anonymous(finding).Link);

    private async Task DockerAsync(IReadOnlyList<DatacenterRecord> all, List<NotificationOccurrence> occurrences, HashSet<string> unreadSources, CancellationToken ct)
    {
        List<(string DatacenterId, int VmId)> hosts;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            hosts = [.. (await db.DockerHosts.AsNoTracking().ToListAsync(ct)).Select(h => (h.DatacenterId, h.VmId))];
        foreach (var (datacenterId, vmId) in hosts)
        {
            if (all.FirstOrDefault(d => d.Id == datacenterId) is not { } dc)
                continue;
            try
            {
                var read = await docker.ReadAsync(datacenterId, vmId, false, ct);
                if (read.Error is not null)
                {
                    // Host unreadable: its stopped or failed containers keep their state (never a wrong "Restored"), the host itself is reported.
                    unreadSources.UnionWith(NotificationEngineRules.DockerContainerSources(dc.Name, vmId));
                    occurrences.Add(new NotificationOccurrence(NotificationCatalog.DockerHostUnreadable, dc.Name, $"{vmId}", null,
                        LocalText.Format(() => Messages.Notif_Engine_DockerUnreadable, vmId, read.Error), AppLinks.Guest(datacenterId, vmId)));
                    continue;
                }

                // Unhealthy or in a restart loop; "dead" stays under "stopped".
                occurrences.AddRange(read.Containers.Where(c => c.State != "dead" && DockerRules.IsFailed(c)).Select(c => new NotificationOccurrence(NotificationCatalog.DockerFailing,
                    dc.Name, $"{vmId}/{c.Name}", null, LocalText.Format(() => Messages.Notif_Engine_DockerFailing, c.Name, vmId),
                    AppLinks.Guest(datacenterId, vmId))));
                occurrences.AddRange(read.Containers.Where(c => c.State is "exited" or "dead").Select(c => new NotificationOccurrence(NotificationCatalog.DockerStopped,
                    dc.Name, $"{vmId}/{c.Name}", null, LocalText.Format(() => Messages.Notif_Engine_DockerStopped, c.Name, vmId),
                    AppLinks.Guest(datacenterId, vmId))));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Neither containers nor "host unreadable" are ended: no wrong "Restored".
                unreadSources.UnionWith(NotificationEngineRules.UnreadDockerHostSources(dc.Name, vmId));
                logger.LogDebug(ex, "Notifications : hôte Docker {VmId} de {Datacenter} non lu", vmId, dc.Name);
            }
        }
    }

    private static int Percent(long used, long total) => (int)Math.Round(used * 100.0 / total);

}
