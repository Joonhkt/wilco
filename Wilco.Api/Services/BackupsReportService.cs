using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Reports › Backups: VMs, backups of each storage, planner (runs and volume written), outcomes recorded by the
///     run mail and PBS datastores, read in the background at startup then at the reports interval (<see cref="ReportsScheduler" />).
///     The page serves the last reading, filtered for the caller, at the configured threshold; never a reading on opening.
/// </summary>
public interface IBackupsReportService
{
    /// <summary>
    ///     Reads everything again (reports scheduler, or "Read now"); an unreadable datacenter or PBS does not stop the others.
    ///     <paramref name="force" />: the backup storage lists are read again even if their shared reading is still fresh.
    /// </summary>
    Task RefreshAsync(bool force, CancellationToken ct);

    /// <summary>The report on the datacenters the caller reads in full (PBS datastores if they see all the PBS); <paramref name="refresh" /> reads again first.</summary>
    Task<BackupsReportDto> GetAsync(bool refresh, CancellationToken ct);
}

internal sealed class BackupsReportService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IClientState backups,
    IBackupRunReports planner,
    IProxmoxClientFactory clients,
    IDbContextFactory<WilcoDbContext> contexts,
    IAccessContext access,
    ILaboService labo,
    ISettingsService settings,
    TimeProvider time,
    ILogger<BackupsReportService> logger,
    IReportHistory? history = null) : IBackupsReportService, IDisposable
{
    private readonly SemaphoreSlim _Reading = new(1, 1);
    private volatile BackupsReportInput? _Latest;

    /// <summary>Time (UTC ticks) of the last forced reading: the next one waits for the configured delay.</summary>
    private long _LastForcedTicks;

    public void Dispose() => _Reading.Dispose();

    public async Task RefreshAsync(bool force, CancellationToken ct)
    {
        // One reading at a time: "Read now" during the background one waits for it to end, without starting a second.
        var started = time.GetUtcNow();
        await _Reading.WaitAsync(ct);
        try
        {
            if (_Latest is { } latest && latest.ReadAt >= started)
                return;
            _Latest = await ReadAsync(force, ct);
            // Reports in the database: coverage of each VM and run per datacenter, written in the background (prefixes excluded at the time).
            history?.RecordBackups(_Latest with { SkippedPrefixes = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes)) },
                started, (int)settings.GetInteger(RapportMailSettings.NoBackupHours));
        }
        finally
        {
            _Reading.Release();
        }
    }

    public async Task<BackupsReportDto> GetAsync(bool refresh, CancellationToken ct)
    {
        // Forced reading ("Read now"): at most one per configured delay, whoever the reader; otherwise the last reading.
        var minimum = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(RapportsSettings.BackupsRefreshMinSeconds)));
        var now = time.GetUtcNow().UtcTicks;
        var previous = Interlocked.Read(ref _LastForcedTicks);
        if (refresh && now - previous >= minimum.Ticks)
        {
            Interlocked.Exchange(ref _LastForcedTicks, now);
            try
            {
                await RefreshAsync(true, ct);
            }
            catch
            {
                // Nothing was read again (cancelled, failed reading): the delay is not consumed.
                Interlocked.CompareExchange(ref _LastForcedTicks, previous, now);
                throw;
            }
        }
        var hours = (int)settings.GetInteger(RapportMailSettings.NoBackupHours);
        if (_Latest is not { } input)
            return new BackupsReportDto { NoBackupHours = hours };

        var infra = access.Scope(Capabilities.Infrastructure);
        // Excluded prefixes read every time (not kept with the reading): a changed setting applies immediately.
        var visible = BackupsReportRules.Filter(input, infra.CoversDatacenter, access.Scope(Capabilities.Pbs).IsEverything,
            g => infra.CoversGuest(g.DatacenterId, g.VmId, g.Pool)) with
        {
            SkippedPrefixes = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes))
        };
        var report = BackupsReportRules.Build(visible, time.GetUtcNow(), TimeZoneInfo.Local, hours, (int)settings.GetInteger(RapportsSettings.BackupsBiggest),
            Math.Min(BackupsReportRules.VolumeDays, (int)settings.GetInteger(PlanificateurSettings.HistoryDays)));
        return report.Labo.Count == 0 ? report : report with { Labo = await WithEnvironmentsAsync(report.Labo, ct) };
    }

    /// <summary>
    ///     Owner and end of the environment of each VM of the "Lab" group: read from the Lab registry; if unreadable, the group keeps
    ///     its VMs without an owner rather than being missing from the report.
    /// </summary>
    private async Task<IReadOnlyList<BackupLaboGuestDto>> WithEnvironmentsAsync(IReadOnlyList<BackupLaboGuestDto> guests, CancellationToken ct)
    {
        try
        {
            var environments = await labo.GetAllEnvironmentsAsync(ct);
            return BackupsReportRules.WithEnvironments(guests, environments);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Rapport des sauvegardes : environnements du Labo illisibles");
            return guests;
        }
    }

    private async Task<BackupsReportInput> ReadAsync(bool force, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var unreadable = new List<string>();
        var unreadablePbs = new List<string>();
        var all = await datacenters.GetAllAsync(ct);
        var guests = new List<GuestSummary>();
        var copies = new List<BackupCopyDto>();
        // Datacenter not read in time ("Wait for a datacenter before calling it slow"): not read, the report moves on to the others without waiting for it.
        var limit = SlowReads.Limit(settings);
        foreach (var dc in all)
        {
            try
            {
                var (read, value) = await SlowReads.WithinAsync(async token =>
                    // Reading shared with the Clients space and a datacenter's page (kept for the time of its parameter), read again on demand.
                    (Guests: await inventory.GetGuestsAsync(dc, token), Copies: await backups.GetCopiesAsync(dc, force, token)), limit, time, keepReading: false, ct);
                if (!read)
                    throw ApiException.InvalidState(SlowReads.Message(dc, limit));
                guests.AddRange(value.Guests);
                copies.AddRange(value.Copies);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Rapport des sauvegardes : {Datacenter} non lu ({Message})", dc.Name, ex.Message);
                unreadable.Add(dc.Id);
            }
        }

        BackupPlannerDto? plan = null;
        try
        {
            plan = await planner.GetAllAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Rapport des sauvegardes : planificateur non lu");
        }

        var servers = await pbsServers.GetAllAsync(ct);
        var stores = new List<BackupDatastoreDto>();
        var pbsJobs = new List<BackupPbsJobRunDto>();
        foreach (var server in servers)
        {
            try
            {
                var (read, runs) = await ReadPbsAsync(server, ct);
                stores.AddRange(read);
                pbsJobs.AddRange(runs);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Rapport des sauvegardes : datastores du PBS {Server} non lus ({Message})", server.Name, ex.Message);
                unreadablePbs.Add(server.Name);
            }
        }

        return new BackupsReportInput
        {
            ReadAt = now, Datacenters = [.. all.Select(d => new ReportPlaceDto(d.Id, d.Name, false))], Guests = guests, Copies = copies,
            Jobs = plan?.Jobs ?? [], Runs = plan?.Runs ?? [], Results = await ResultsAsync(now, ct), Datastores = stores, PbsJobs = pbsJobs,
            PbsNames = BackupCoverageRules.PbsGuestNames(servers.Select(s => (s.Name, (string?)s.ApiUrl))), UnreadableDatacenters = unreadable, UnreadablePbs = unreadablePbs,
            UnplannedDatacenters = plan is null ? [.. all.Select(d => d.Id)] : [.. plan.Datacenters.Where(d => d.Error is not null).Select(d => d.Id)]
        };
    }

    /// <summary>
    ///     Datastores of a PBS: fill level and date when it will be full, last cleanup (GC) and last verification (jobs); last run
    ///     of its synchronizations and verifications.
    /// </summary>
    private async Task<(IReadOnlyList<BackupDatastoreDto> Stores, IReadOnlyList<BackupPbsJobRunDto> Runs)> ReadPbsAsync(DatacenterRecord server, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);
        var usage = await reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", null, ct);
        var gc = await JobsAsync(reader, server, "gc", ct);
        var verify = await JobsAsync(reader, server, "verify", ct);
        var sync = await JobsAsync(reader, server, "sync", ct);
        IReadOnlyList<BackupPbsJobRunDto> runs =
        [
            .. sync.Select(j => (Type: "sync", Job: j)).Concat(verify.Select(j => (Type: "verify", Job: j)))
                .Where(x => x.Job.LastRunEndTime is > 0 && x.Job.Disable != true)
                .Select(x => new BackupPbsJobRunDto(server.Id, server.Name, x.Type, x.Job.Id ?? x.Job.Store ?? x.Type,
                    DateTimeOffset.FromUnixTimeSeconds(x.Job.LastRunEndTime!.Value),
                    PbsJobDto.IsFailure(x.Job.LastRunState), PbsJobDto.IsWarning(x.Job.LastRunState)))
        ];
        return (
        [
            .. usage.Where(s => s.Total is > 0).Select(s => new BackupDatastoreDto
            {
                ServerId = server.Id, ServerName = server.Name, Protection = server.Protection, Store = s.Store, Used = s.Used ?? 0, Total = s.Total ?? 0,
                FullAt = PbsUnixTime.FromSecondsOrNull(s.EstimatedFullDate),
                LastGc = LastRun(gc, s.Store), LastVerify = LastRun(verify, s.Store)
            })
        ], runs);
    }

    private async Task<IReadOnlyList<PbsJob>> JobsAsync(ProxmoxClient reader, DatacenterRecord server, string type, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<List<PbsJob>>($"admin/{type}", null, ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Jobs {Type} du PBS {Server} illisibles : {Message}", type, server.Name, ex.Message);
            return [];
        }
    }

    /// <summary>
    ///     Last successful run of a job (verification, GC) on this datastore: a failed run ("verification failed") does not say
    ///     "verified 2 h ago"; null without a successful run.
    /// </summary>
    internal static DateTimeOffset? LastRun(IEnumerable<PbsJob> jobs, string store) =>
        jobs.Where(j => j.Store == store && j.LastRunEndTime is > 0 && !PbsJobDto.IsFailure(j.LastRunState))
            .Select(j => (DateTimeOffset?)DateTimeOffset.FromUnixTimeSeconds(j.LastRunEndTime!.Value)).Max();

    /// <summary>Outcomes recorded by the run mail (warnings included), over the length of the volume curve.</summary>
    private async Task<IReadOnlyDictionary<string, ReportRunResult>> ResultsAsync(DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var since = now.AddDays(-BackupsReportRules.VolumeDays - 1);
            await using var db = await contexts.CreateDbContextAsync(ct);
            var rows = await db.BackupMails.AsNoTracking().Where(m => m.ScheduledAt >= since && m.Result != null)
                .Select(m => new { m.RunKey, m.Result }).ToListAsync(ct);
            return rows.GroupBy(r => r.RunKey, StringComparer.Ordinal)
                .Select(g => (g.Key, Parsed: Enum.TryParse<ReportRunResult>(g.Last().Result, out var parsed) ? parsed : (ReportRunResult?)null))
                .Where(x => x.Parsed is not null).ToDictionary(x => x.Key, x => x.Parsed!.Value, StringComparer.Ordinal);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Rapport des sauvegardes : issues des passages non lues");
            return new Dictionary<string, ReportRunResult>(StringComparer.Ordinal);
        }
    }
}
