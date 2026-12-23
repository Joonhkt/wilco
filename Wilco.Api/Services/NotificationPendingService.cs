using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Settings › Notifications › "In progress": the engine's ongoing events and the reason for each. Read-only.</summary>
public interface INotificationPendingService
{
    Task<NotificationPendingDto> GetAsync(CancellationToken ct);
}

internal sealed class NotificationPendingService(
    IDbContextFactory<WilcoDbContext> contexts,
    INotificationRulesService rules,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    MaintenanceRegistry maintenances,
    TimeProvider time,
    ILogger<NotificationPendingService> logger,
    IBellPosts? posts = null) : INotificationPendingService
{
    public async Task<NotificationPendingDto> GetAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<NotificationState> states;
        List<NotificationSilenceRow> silenceRows;
        Dictionary<string, string> environments;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            states = [.. (await db.NotificationStates.AsNoTracking().ToListAsync(ct)).Select(r => new NotificationState(r.Key, r.EventId, r.FirstSeen, r.LastSeen, r.SentAt))];
            silenceRows = await db.NotificationSilences.AsNoTracking().Where(s => s.Until > now).ToListAsync(ct);
            // Subject of a lab environment: its identifier in the key, its name on screen.
            environments = states.Any(s => s.EventId == NotificationCatalog.LaboExpiring)
                ? await db.LaboEnvironments.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.Name, StringComparer.Ordinal, ct)
                : [];
        }

        var all = await datacenters.GetAllAsync(ct);
        var silences = silenceRows.Where(s => all.Any(d => d.Id == s.DatacenterId))
            .ToDictionary(s => all.First(d => d.Id == s.DatacenterId).Name, s => s.Until, StringComparer.Ordinal);
        var criticalPass = silenceRows.Where(s => s.AllowCritical && all.Any(d => d.Id == s.DatacenterId))
            .Select(s => all.First(d => d.Id == s.DatacenterId).Name).ToHashSet(StringComparer.Ordinal);
        var items = NotificationPendingRules.Explain(states, await rules.RulesAsync(ct), rules.Defaults, await rules.ConfiguredAsync(ct), await rules.ReadyWebhooksAsync(ct),
            await MaintenanceNodesAsync(all, states, ct), silences, now, bell: posts is not null, criticalPass: criticalPass);
        return new NotificationPendingDto { Items = NotificationPendingRules.WithNames(items, NotificationCatalog.LaboExpiring, environments) };
    }

    /// <summary>Nodes in maintenance ("datacenter|node"), as the engine collects them; an unreadable datacenter gives none.</summary>
    private async Task<IReadOnlySet<string>> MaintenanceNodesAsync(IReadOnlyList<DatacenterRecord> all, List<NotificationState> states, CancellationToken ct)
    {
        var muted = new HashSet<string>(StringComparer.Ordinal);
        var named = states.Select(s => s.Key.Split('|', 3)).Where(p => p.Length > 1).Select(p => p[1]).ToHashSet(StringComparer.Ordinal);
        foreach (var dc in all.Where(d => named.Contains(d.Name)))
        {
            var cluster = maintenances.ActiveCluster(dc.Id) is not null;
            var inMaintenance = maintenances.ActiveIn(dc.Id);
            if (!cluster && inMaintenance.Count == 0)
                continue;
            try
            {
                foreach (var node in (await inventory.GetNodesAsync(dc, ct)).Where(n => cluster || inMaintenance.ContainsKey(n.Name)))
                    muted.Add(NotificationEngineRules.NodeKey(dc.Name, node.Name));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Notifications en cours : nœuds de {Datacenter} non lus", dc.Name);
            }
        }

        return muted;
    }
}
