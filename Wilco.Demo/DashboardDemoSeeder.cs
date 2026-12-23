using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Dashboard demo (demo/appsettings.Demo.json), at first startup: a fictitious person who only has the
///     Management profile, a default layout saved for the Support role, and 90 days of synthetic usage snapshots that
///     end at the real state of the demo (fake Proxmox and Julie's lab), so that trends and projections have something to say.
///     Inactive outside the demo (no demonstration datacenter configured).
/// </summary>
internal sealed class DashboardDemoSeeder(
    IDbContextFactory<WilcoDbContext> contexts,
    IRightsService rights,
    IDashboardLayoutService layouts,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IOptions<WilcoOptions> options,
    TimeProvider time,
    ILogger<DashboardDemoSeeder> logger) : IHostedService, IDisposable
{
    public const string DirectionLogin = "helene.garnier";

    /// <summary>Days of synthetic history.</summary>
    private const int Days = 90;

    private readonly CancellationTokenSource _Stopping = new();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.DemoDatacenters.Any(d => !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.ApiUrl)))
            return;

        await SeedDirectionAsync(cancellationToken);
        await SeedSupportDefaultAsync(cancellationToken);
        // The fake Proxmox start in parallel and Julie's lab is created in the background: the history waits for the real state.
        _ = Task.Run(() => SeedHistoryAsync(_Stopping.Token), CancellationToken.None);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _Stopping.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Stop requested a second time after the services were released (end of the host): nothing to stop, no fatal shutdown.
        }
    }

    public void Dispose() => _Stopping.Dispose();

    /// <summary>Hélène Garnier, director: the only Management profile (steering dashboard), without any other access.</summary>
    private async Task SeedDirectionAsync(CancellationToken ct)
    {
        var users = await rights.GetUsersAsync(ct);
        if (users.Any(u => string.Equals(u.Login, DirectionLogin, StringComparison.OrdinalIgnoreCase)))
            return;
        var password = string.IsNullOrWhiteSpace(options.Value.DemoPassword) ? null : options.Value.DemoPassword;
        var helene = await rights.CreateDemoUserAsync(
            new UserUpsertRequest { Login = DirectionLogin, DisplayName = "Hélène Garnier", Email = DemoPeople.Email(DirectionLogin) }, password, ct);
        await rights.GrantAsync(new AssignmentRequest { PrincipalType = PrincipalType.User, PrincipalId = helene.Id, Profile = Profiles.Direction },
            AppUser.System, ct);
        logger.LogWarning("Personne de démonstration « Direction » enregistrée : Hélène Garnier ({Login})", DirectionLogin);
    }

    /// <summary>Default layout of the Support role, as if an admin had saved it: health and jobs on top.</summary>
    private async Task SeedSupportDefaultAsync(CancellationToken ct)
    {
        var defaults = await layouts.GetDefaultsAsync(DashboardCatalog.Home, ct);
        if (defaults.Any(d => d.Saved))
            return;
        IReadOnlyList<WidgetPlacement> widgets = [];
        foreach (var type in new[] { DashboardCatalog.Health, DashboardCatalog.Jobs, DashboardCatalog.Gauges, DashboardCatalog.NodeLoad })
            widgets = DashboardLayouts.Add(widgets, type);
        await layouts.SaveDefaultAsync(DashboardCatalog.Home, UserRoles.Support, new DashboardLayoutRequest { Widgets = widgets }, AppUser.System, ct);
    }

    private async Task SeedHistoryAsync(CancellationToken ct)
    {
        try
        {
            // Only the previous days count: today's snapshot may be taken by UsageSnapshotService during the wait below.
            var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                if (await db.UsageSnapshots.AnyAsync(s => s.Day < today, ct))
                    return;
            }

            // Up to two minutes: fake Proxmox reachable, then Julie's environments created (or no lab).
            IReadOnlyList<DatacenterUsageSample> infra = [];
            for (var attempt = 0; attempt < 40 && !ct.IsCancellationRequested; attempt++)
            {
                infra = await MeasureInfraAsync(ct);
                await using var db = await contexts.CreateDbContextAsync(ct);
                var laboReady = await db.LaboEnvironments.AnyAsync(ct) || attempt >= 20;
                if (infra.Count > 0 && infra.All(d => d.Reachable) && laboReady)
                    break;
                await Task.Delay(TimeSpan.FromSeconds(3), time, ct);
            }

            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                if (await db.UsageSnapshots.AnyAsync(s => s.Day < today, ct))
                    return;
                var envs = await db.LaboEnvironments.AsNoTracking().Where(e => e.State != LaboState.Deleting).ToListAsync(ct);
                var rows = Synthesize(today, infra, envs.Count, envs.Select(e => e.OwnerId).Distinct().Count(), envs.Sum(e => e.MemoryMb));
                db.UsageSnapshots.AddRange(rows);
                await db.SaveChangesAsync(ct);
                logger.LogWarning("Démo : {Days} jours d'instantanés d'usage synthétiques enregistrés (pilotage)", rows.Count);
            }
        }
        catch (OperationCanceledException)
        {
            // API stopped during the wait.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Historique d'usage de démonstration non enregistré");
        }
    }

    private async Task<IReadOnlyList<DatacenterUsageSample>> MeasureInfraAsync(CancellationToken ct)
    {
        var result = new List<DatacenterUsageSample>();
        foreach (var dc in await datacenters.GetAllAsync(ct))
        {
            try
            {
                var totals = await inventory.GetTotalsAsync(dc, ct);
                var configured = (await inventory.GetGuestsAsync(dc, ct)).Where(g => g is { IsRunning: true, IsTemplate: false }).Sum(g => g.MemTotal);
                result.Add(new DatacenterUsageSample(dc.Id, dc.Name, true, totals.MemUsed, totals.MemTotal, configured, totals.StorageUsed, totals.StorageTotal));
            }
            catch (ApiException)
            {
                result.Add(new DatacenterUsageSample(dc.Id, dc.Name, false, 0, 0, 0, 0, 0));
            }
        }

        return result;
    }

    /// <summary>
    ///     Plausible history (fixed seed) ending at today's state: lab usage multiplied by 2.5 in three months, dips on
    ///     weekends, creations and deletions consistent with the number of environments; datacenter RAM slightly rising.
    /// </summary>
    internal static IReadOnlyList<UsageSnapshotRow> Synthesize(DateOnly today, IReadOnlyList<DatacenterUsageSample> infra, int environments, int people,
        long ramMb)
    {
        var random = new Random(20261003);
        // Without a real lab (demo without environments), a plausible base: 12 environments, 7 people, 8 GB each.
        var endEnvs = environments > 0 ? environments : 12;
        var endPeople = people > 0 ? people : 7;
        var endRam = ramMb > 0 ? ramMb : endEnvs * 8192L;
        var rows = new List<UsageSnapshotRow>();
        var previousEnvs = (int?)null;
        for (var i = Days; i >= 1; i--)
        {
            var day = today.AddDays(-i);
            var progress = (Days - i) / (double)Days;
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var factor = (0.4 + 0.6 * progress) * (1 + (random.NextDouble() - 0.5) * 0.08) * (weekend ? 0.92 : 1);
            var envs = Math.Max(1, (int)Math.Round(endEnvs * factor));
            var created = weekend ? 0 : Math.Max(0, envs - (previousEnvs ?? envs)) + random.Next(0, 3);
            var deleted = PilotageCalculator.Deleted(previousEnvs, created, envs);
            previousEnvs = envs;
            var labo = new LaboUsageSample
            {
                Environments = envs,
                Rows = envs,
                People = Math.Max(1, (int)Math.Round(endPeople * Math.Min(1, factor + 0.1))),
                RamMb = (long)(endRam * factor),
                Created = created,
                Deleted = deleted
            };
            var data = new UsageSnapshotData
            {
                Datacenters = infra.Where(d => d.Reachable).Select(d =>
                {
                    var load = 0.88 + 0.12 * progress + (random.NextDouble() - 0.5) * 0.03;
                    return d with
                    {
                        MemUsed = (long)(d.MemUsed * load), MemConfigured = (long)(d.MemConfigured * load),
                        StorageUsed = (long)(d.StorageUsed * (0.9 + 0.1 * progress))
                    };
                }).ToList(),
                Labo = labo
            };
            rows.Add(new UsageSnapshotRow
            {
                Day = day,
                TakenAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(1, 0)), TimeSpan.Zero),
                DataJson = JsonSerializer.Serialize(data, UsageSnapshotData.Json)
            });
        }

        return rows;
    }
}
