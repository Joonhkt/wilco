using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Availability (SLA): readings of the connection check, report per host, cluster and PBS.</summary>
public interface IAvailabilityService
{
    /// <summary>
    ///     Records one pass of the connection check: one reading per datacenter (cluster and nodes) or PBS, stored as intervals.
    ///     Current maintenance (launched by the application) is read here.
    /// </summary>
    Task RecordAsync(IReadOnlyList<(string OwnerId, AvailabilityProbe Probe)> probes, DateTimeOffset at, CancellationToken ct);

    /// <summary>
    ///     Availability over 30 days, 90 days and 12 months of the datacenters the caller reads in full (cluster and hosts) and of the PBS if they
    ///     read them; <paramref name="id" />: those of a single datacenter or PBS (tiles of the pages).
    /// </summary>
    Task<AvailabilityReportDto> GetAsync(string? id, CancellationToken ct);
}

internal sealed class AvailabilityService(
    IDbContextFactory<WilcoDbContext> contexts,
    MaintenanceRegistry maintenance,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IAccessContext access,
    ISettingsService settings,
    TimeProvider time,
    ILogger<AvailabilityService> logger) : IAvailabilityService
{
    /// <summary>Purge of the history beyond the retention: at most once an hour.</summary>
    private static readonly TimeSpan _PurgeEvery = TimeSpan.FromHours(1);

    private DateTimeOffset _PurgedAt = DateTimeOffset.MinValue;

    public async Task RecordAsync(IReadOnlyList<(string OwnerId, AvailabilityProbe Probe)> probes, DateTimeOffset at, CancellationToken ct)
    {
        var observations = probes
            .SelectMany(p => AvailabilityRules.Observe(p.Probe with
            {
                NodesInMaintenance = maintenance.ActiveIn(p.OwnerId).Keys.ToHashSet(StringComparer.Ordinal),
                ClusterMaintenance = maintenance.ActiveCluster(p.OwnerId) is not null
            }).Select(o => (p.OwnerId, Observation: o)))
            .ToList();
        var gap = TimeSpan.FromSeconds(Math.Max(60, settings.GetInteger(DisponibiliteSettings.GapSeconds)));

        // One pass at a time: the connection check chains them (ConnectivityService, a single pass in progress).
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Intervals that can still be extended: those whose end falls within the tolerance; the most recent one of each subject (the last
        // created when ends are equal) is the open one.
        var after = at - gap;
        var open = (await db.AvailabilitySpans.Where(r => r.End >= after).ToListAsync(ct))
            .GroupBy(r => (r.Kind, r.OwnerId, r.Subject))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.End).ThenBy(r => r.Id).Last());

        foreach (var (owner, observation) in observations)
        {
            var row = open.GetValueOrDefault((observation.Kind, owner, observation.Subject));
            var span = row is null ? null : new AvailabilitySpan(row.Start, row.End, row.State);
            switch (AvailabilityRules.Next(span, observation.State, at, gap))
            {
                case AvailabilityStep.Extend:
                    row!.End = at;
                    break;
                case AvailabilityStep.Switch:
                    // The previous state holds up to this reading; the new one starts from it.
                    row!.End = at;
                    db.AvailabilitySpans.Add(New(owner, observation, at));
                    break;
                default:
                    // First reading, or return after a gap: the gap stays unmeasured.
                    db.AvailabilitySpans.Add(New(owner, observation, at));
                    break;
            }
        }

        await db.SaveChangesAsync(ct);
        if (at - _PurgedAt >= _PurgeEvery)
        {
            _PurgedAt = at;
            var keep = TimeSpan.FromDays(settings.GetInteger(DisponibiliteSettings.RetentionDays));
            var before = at - keep;
            var purged = await db.AvailabilitySpans.Where(r => r.End < before).ExecuteDeleteAsync(ct);
            if (purged > 0)
                logger.LogInformation("Disponibilité : {Count} intervalle(s) de plus de {Days} jours supprimé(s)", purged, (int)keep.TotalDays);
        }
    }

    public async Task<AvailabilityReportDto> GetAsync(string? id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var read = access.Scope(Capabilities.Infrastructure);
        var owners = new Dictionary<string, (EndpointKind Kind, string Name)>(StringComparer.Ordinal);
        foreach (var dc in await datacenters.GetAllAsync(ct))
        {
            if (read.CoversDatacenter(dc.Id) && (id is null || dc.Id == id))
                owners[dc.Id] = (EndpointKind.Pve, dc.Name);
        }

        if (access.Allows(Capabilities.Pbs))
        {
            foreach (var pbs in await pbsServers.GetAllAsync(ct))
            {
                if (id is null || pbs.Id == id)
                    owners[pbs.Id] = (EndpointKind.Pbs, pbs.Name);
            }
        }

        var from = now.AddMonths(-12);
        var keys = owners.Keys.ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = keys.Count == 0
            ? []
            : await db.AvailabilitySpans.AsNoTracking().Where(r => keys.Contains(r.OwnerId) && r.End > from).ToListAsync(ct);

        var result = rows
            // A PBS has a single "PBS" line, a datacenter a cluster and its nodes (a datacenter turned into a PBS mixes nothing up).
            .Where(r => (owners[r.OwnerId].Kind == EndpointKind.Pbs) == (r.Kind == AvailabilityKind.Pbs))
            .GroupBy(r => (r.Kind, r.OwnerId, r.Subject))
            .Select(g =>
            {
                var spans = g.Select(r => new AvailabilitySpan(r.Start, r.End, r.State)).ToList();
                return new AvailabilityRowDto
                {
                    Kind = g.Key.Kind,
                    Id = g.Key.OwnerId,
                    Node = g.Key.Kind == AvailabilityKind.Node ? g.Key.Subject : null,
                    Name = owners[g.Key.OwnerId].Name,
                    Days30 = AvailabilityRules.Compute(spans, now.AddDays(-30), now),
                    Days90 = AvailabilityRules.Compute(spans, now.AddDays(-90), now),
                    Months12 = AvailabilityRules.Compute(spans, from, now)
                };
            })
            .OrderBy(r => r.Kind == AvailabilityKind.Pbs).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Kind == AvailabilityKind.Node).ThenBy(r => r.Node, StringComparer.Ordinal)
            .ToList();

        return new AvailabilityReportDto
        {
            Objective = settings.GetDecimal(DisponibiliteSettings.Objective),
            Critical = settings.GetDecimal(DisponibiliteSettings.Critical),
            At = now,
            Rows = result
        };
    }

    private static AvailabilitySpanRow New(string owner, AvailabilityObservation observation, DateTimeOffset at) => new()
    {
        Kind = observation.Kind, OwnerId = owner, Subject = observation.Subject, State = observation.State, Start = at, End = at
    };
}
