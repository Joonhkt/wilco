using System.Text.Json;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Daily usage snapshot (management): at startup if today's is missing, then every day from the configured time
///     ("Daily snapshot time" setting). Snapshots older than the configured retention are deleted. Read-only
///     on Proxmox and the lab.
/// </summary>
internal sealed class UsageSnapshotService(
    IDbContextFactory<WilcoDbContext> contexts,
    PilotageService pilotage,
    ISettingsService settings,
    TimeProvider time,
    ILogger<UsageSnapshotService> logger) : BackgroundService
{
    /// <summary>Step of the "has today's snapshot been taken?" check (like the lab scheduler): the configured time is accurate to the hour.</summary>
    private static readonly TimeSpan _Tick = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // First pass one minute after startup: the datacenters (and, in demo mode, the fake Proxmox) have had time to respond.
        using var timer = new PeriodicTimer(_Tick, time);
        var startup = true;
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunOnceAsync(startup, stoppingToken);
            startup = false;
        }
    }

    /// <summary>Takes today's snapshot if it is missing (at startup, whatever the time; afterwards, from the configured time).</summary>
    internal async Task<bool> RunOnceAsync(bool startup, CancellationToken ct)
    {
        try
        {
            var now = time.GetLocalNow();
            var today = DateOnly.FromDateTime(now.DateTime);
            if (!startup && now.Hour < settings.GetInteger(PilotageSettings.SnapshotHour))
                return false;

            await using var db = await contexts.CreateDbContextAsync(ct);
            if (await db.UsageSnapshots.AnyAsync(s => s.Day == today, ct))
                return false;

            await TakeAsync(today, ct);
            await PurgeAsync(today, ct);
            return true;
        }
        // Timeout exceeded (OperationCanceledException outside shutdown) included: an exception escaping from here would stop the API.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Instantané quotidien d'usage impossible");
            return false;
        }
    }

    /// <summary>Takes (or replaces) the snapshot of a day.</summary>
    internal async Task TakeAsync(DateOnly day, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var previous = await db.UsageSnapshots.AsNoTracking().Where(s => s.Day < day).OrderByDescending(s => s.Day).FirstOrDefaultAsync(ct);
        var since = previous?.TakenAt ?? time.GetUtcNow().AddDays(-1);
        var data = await pilotage.MeasureAsync(since, previous is null ? null : PilotageService.Parse(previous)?.Labo, ct);

        var row = await db.UsageSnapshots.FirstOrDefaultAsync(s => s.Day == day, ct);
        if (row is null)
        {
            row = new UsageSnapshotRow { Day = day };
            db.UsageSnapshots.Add(row);
        }

        row.TakenAt = time.GetUtcNow();
        row.DataJson = JsonSerializer.Serialize(data, UsageSnapshotData.Json);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Two APIs on the same database (overlapping restart): the other one already took it.
            return;
        }

        logger.LogInformation("Instantané d'usage du {Day} : {Datacenters} datacenter(s), labo {Environments} environnement(s), {Created} créé(s)",
            day, data.Datacenters.Count, data.Labo?.Environments, data.Labo?.Created);
    }

    private async Task PurgeAsync(DateOnly today, CancellationToken ct)
    {
        var keep = (int)settings.GetInteger(PilotageSettings.SnapshotRetentionDays);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var purged = await db.UsageSnapshots.Where(s => s.Day < today.AddDays(-keep)).ExecuteDeleteAsync(ct);
        if (purged > 0)
            logger.LogInformation("{Count} instantané(s) d'usage de plus de {Days} jours supprimé(s)", purged, keep);
    }
}
