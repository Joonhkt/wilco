using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Figures of the report email, read-only: Proxmox histories (day, week, month; average and peak) of the nodes, the
///     storages and the running VMs, PBS datastores, backup runs, VMs without backup, Health, log, updates, Lab.
///     An unreadable datacenter or PBS does not stop the others; a refused history leaves the object without a curve.
/// </summary>
internal sealed class ReportDataCollector(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IClientState backups,
    IHealthService health,
    IReportsService reports,
    IBackupsReportService backupsReport,
    IBackupRunReports planner,
    INotificationRulesService rules,
    IDbContextFactory<WilcoDbContext> contexts,
    IDbContextFactory<AuditDbContext> audits,
    ISettingsService settings,
    IAuditRepository auditLog,
    ILoadReportService load,
    TimeProvider time,
    ILogger<ReportDataCollector> logger)
{
    private static readonly ReportPeriod[] _AllPeriods = [ReportPeriod.Day, ReportPeriod.Week, ReportPeriod.Month];

    /// <summary>Reads all the figures; <paramref name="guestPeriods" />: periods read for the VMs (those of the "top consumers" objects).</summary>
    public async Task<ReportDataDto> ReadAsync(IReadOnlySet<ReportPeriod> guestPeriods, bool withCapacity, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var places = new List<ReportPlaceDto>();
        var nodes = new List<ReportNodeData>();
        var guests = new List<ReportGuestData>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var storages = new List<ReportStorageData>();
        var noBackup = new List<ReportNoBackupData>();
        var packages = new Dictionary<string, int>(StringComparer.Ordinal);
        var reboot = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        var all = await datacenters.GetAllAsync(ct);
        var plan = await PlanAsync(ct);
        var jobs = plan?.Jobs ?? [];
        foreach (var dc in all)
        {
            places.Add(new ReportPlaceDto(dc.Id, dc.Name, false));
            try
            {
                // Scheduled backups not read (scheduler in error): null, no VM is discarded for lack of knowing which are covered.
                var dcJobs = plan is null || plan.Datacenters.Any(d => d.Id == dc.Id && d.Error is not null)
                    ? null
                    : jobs.Where(j => j.DatacenterId == dc.Id).ToList();
                await ReadDatacenterAsync(dc, dcJobs, guestPeriods, nodes, guests, counts, storages, noBackup, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mail de rapport : chiffres de {Datacenter} non lus", dc.Name);
            }

            try
            {
                var updates = await reports.UpdatesAsync(dc.Id, false, ct);
                packages[dc.Id] = updates.Sum(u => u.Packages.Count);
                reboot[dc.Id] = [.. updates.Where(u => u.RebootRequired).Select(u => u.Node)];
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogInformation("Mail de rapport : mises à jour de {Datacenter} non lues ({Message})", dc.Name, ex.Message);
            }
        }

        var (capacity, capacityIncomplete) = withCapacity ? await CapacityAsync(all, ct) : ([], false);
        var servers = await pbsServers.GetAllAsync(ct);
        var pbsUpdates = new List<ReportPbsUpdatesData>();
        foreach (var server in servers)
        {
            try
            {
                storages.AddRange(await ReadPbsAsync(server, ct));
                var pending = await clients.CreateReader(server).GetAsync<List<PveAptPackage>>("nodes/localhost/apt/update", null, ct);
                pbsUpdates.Add(new ReportPbsUpdatesData(server.Id, server.Name, pending.Count));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mail de rapport : datastores du PBS {Server} non lus", server.Name);
            }
        }

        var (operations, operators) = await OperationsAsync(now, ct);
        // One rule, one figure: those of Reports › Backups (last background read), not another computation.
        var protection = await backupsReport.GetAsync(false, ct) is { ReadAt: not null } bk ? BackupProtectionRules.Of(bk) : null;
        return new ReportDataDto
        {
            Protection = protection,
            ReadAt = now, Datacenters = places, PbsServers = [.. servers.Select(s => new ReportPlaceDto(s.Id, s.Name, true))], Nodes = nodes, Guests = guests,
            GuestCounts = counts, Storages = storages, Runs = plan is null ? [] : await RunsAsync(plan, all, now, ct), PbsUpdates = pbsUpdates,
            BackupJobs = jobs.Where(j => j.Job.Enabled).GroupBy(j => j.DatacenterId)
                .ToDictionary(g => g.Key, g => BackupPlannerRules.Name(g.First().Job), StringComparer.Ordinal), NoBackup = noBackup, Findings = await FindingsAsync(ct),
            Labo = await LaboAsync(ct), Capacity = capacity, CapacityIncomplete = capacityIncomplete, Operations = operations.GetValueOrDefault(ReportPeriod.Week), OperationsByPeriod = operations, Operators = operators,
            Packages = packages.Values.Sum(), RebootNodes = [.. reboot.Values.SelectMany(n => n)], PackagesByDatacenter = packages, RebootByDatacenter = reboot
        };
    }

    /// <summary>
    ///     Capacity of each datacenter: the month's Load report (MAX, like the screen), CPU, RAM and storage of the cluster; an
    ///     unreadable datacenter does not stop the others.
    /// </summary>
    private async Task<(List<ReportCapacityData> Capacity, bool Incomplete)> CapacityAsync(IReadOnlyList<DatacenterRecord> all, CancellationToken ct)
    {
        var result = new List<ReportCapacityData>();
        var incomplete = false;
        foreach (var dc in all)
        {
            try
            {
                var report = await load.GetAsync(dc.Id, null, "month", "MAX", ct);
                if (report.Datacenters.FirstOrDefault(d => d.DatacenterId == dc.Id)?.Capacity is { } capacity)
                    result.Add(new ReportCapacityData(dc.Id, [.. capacity.Axes.Select(a => new ReportCapacityAxis(a.Axis, a.P95, a.Verdict == LoadVerdict.Short, a.MonthsToFull))]));
                else
                    incomplete = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                incomplete = true;
                logger.LogInformation("Mail de rapport : capacité de {Datacenter} non lue ({Message})", dc.Name, ex.Message);
            }
        }

        return (result, incomplete);
    }

    private async Task ReadDatacenterAsync(DatacenterRecord dc, IReadOnlyList<BackupPlannerJobDto>? jobs, IReadOnlySet<ReportPeriod> guestPeriods, List<ReportNodeData> nodes, List<ReportGuestData> guests,
        Dictionary<string, int> counts, List<ReportStorageData> storages, List<ReportNoBackupData> noBackup, CancellationToken ct)
    {
        var nodeList = await inventory.GetNodesAsync(dc, ct);
        var storageList = await inventory.GetStoragesAsync(dc, ct);
        var guestList = (await inventory.GetGuestsAsync(dc, ct)).Where(g => !g.IsTemplate).ToList();
        counts[dc.Id] = guestList.Count;
        var reader = clients.CreateReader(dc);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(RapportMailSettings.ParallelReads)));

        async Task<List<T>> Read<T>(string path, ReportPeriod period, string cf)
        {
            await gate.WaitAsync(ct);
            try
            {
                return await reader.GetAsync<List<T>>(path, new Dictionary<string, string?> { ["timeframe"] = Timeframe(period), ["cf"] = cf }, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Historique {Path} de {Datacenter} illisible : {Message}", path, dc.Name, ex.Message);
                return [];
            }
            finally
            {
                gate.Release();
            }
        }

        // Online nodes: CPU (fraction) and used RAM, average and peak, over the three periods.
        var nodeTasks = nodeList.Select(async node =>
        {
            var usage = new Dictionary<ReportPeriod, ReportUsage>();
            if (node.Online)
            {
                foreach (var period in _AllPeriods)
                {
                    var avg = await Read<PveNodeRrdPoint>($"nodes/{node.Name}/rrddata", period, "AVERAGE");
                    var max = await Read<PveNodeRrdPoint>($"nodes/{node.Name}/rrddata", period, "MAX");
                    usage[period] = new ReportUsage
                    {
                        Cpu = Merge(avg, max, p => p.Time, p => p.Cpu), Mem = Merge(avg, max, p => p.Time, p => p.MemUsed),
                        MemTotal = avg.LastOrDefault(p => p.MemTotal is > 0)?.MemTotal ?? node.MemTotal
                    };
                }
            }

            return new ReportNodeData
            {
                DatacenterId = dc.Id, DatacenterName = dc.Name, Name = node.Name, Online = node.Online, UptimeSeconds = node.UptimeSeconds, Usage = usage
            };
        }).ToList();

        // Active storages (once if shared), excluding PBS storages (read on their server).
        var storageTasks = storageList.Where(s => s is { Active: true, Total: > 0 } && !InventoryMapper.IsNas(s)).GroupBy(s => s.Shared ? s.Storage : $"{s.Node}/{s.Storage}")
            .Select(g => g.First()).Select(async s =>
            {
                var history = new Dictionary<ReportPeriod, IReadOnlyList<ReportSample>>();
                foreach (var period in _AllPeriods)
                {
                    var points = await Read<PveStorageRrdPoint>($"nodes/{s.Node}/storage/{Uri.EscapeDataString(s.Storage)}/rrddata", period, "AVERAGE");
                    history[period] = [.. points.Where(p => p.Used is > 0).Select(p => new ReportSample(p.Time, p.Used!.Value, p.Used.Value))];
                }

                var ceph = s.Type is "rbd" or "cephfs";
                return new ReportStorageData
                {
                    PlaceId = dc.Id, PlaceName = dc.Name, Name = s.Storage, Kind = ceph ? ReportStorageKind.Ceph : ReportStorageKind.Proxmox, Used = s.Used,
                    Total = s.Total, History = history,
                    Link = ceph ? AppLinks.Ceph(dc.Id) : s.Shared ? AppLinks.Datacenter(dc.Id) : AppLinks.Node(dc.Id, s.Node)
                };
            }).ToList();

        // History of the current VM only (Proxmox keeps it per number): cut at the known creation; unreadable: whole.
        IReadOnlyDictionary<int, DateTimeOffset> births;
        try
        {
            births = guestPeriods.Count == 0 ? new Dictionary<int, DateTimeOffset>() : await GuestCreationReader.ReadAllAsync(reader, dc.Id, auditLog, settings, ct);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            births = new Dictionary<int, DateTimeOffset>();
        }

        // Running VMs: CPU and RAM, average and peak, over the periods of the objects that show them.
        var guestTasks = guestList.Where(g => g.IsRunning && guestPeriods.Count > 0).Select(async g =>
        {
            var usage = new Dictionary<ReportPeriod, ReportUsage>();
            var path = $"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/rrddata";
            foreach (var period in guestPeriods)
            {
                DateTimeOffset? born = births.TryGetValue(g.VmId, out var at) ? at : null;
                var avg = GuestCreationRules.SinceCreation(await Read<PveRrdPoint>(path, period, "AVERAGE"), p => DateTimeOffset.FromUnixTimeSeconds(p.Time), born);
                var max = GuestCreationRules.SinceCreation(await Read<PveRrdPoint>(path, period, "MAX"), p => DateTimeOffset.FromUnixTimeSeconds(p.Time), born);
                usage[period] = new ReportUsage
                {
                    Cpu = Merge(avg, max, p => p.Time, p => p.Cpu), Mem = Merge(avg, max, p => p.Time, p => p.Mem),
                    MemTotal = avg.LastOrDefault(p => p.MaxMem is > 0)?.MaxMem ?? g.MemTotal,
                    Disk = Merge(avg, max, p => p.Time, p => p.DiskRead is null && p.DiskWrite is null ? null : (p.DiskRead ?? 0) + (p.DiskWrite ?? 0))
                };
            }

            return new ReportGuestData { DatacenterId = dc.Id, DatacenterName = dc.Name, VmId = g.VmId, Name = g.Name, Usage = usage };
        }).ToList();

        nodes.AddRange(await Task.WhenAll(nodeTasks));
        storages.AddRange(await Task.WhenAll(storageTasks));
        guests.AddRange(await Task.WhenAll(guestTasks));

        try
        {
            var last = await backups.GetBackupsAsync(dc, ct);
            // Same rule as Reports › Backups: stopped, test or tagged out of backup, in none, it is not mentioned;
            // scheduled backups not read: not called "in none".
            var skipped = BackupCoverageRules.ParsePrefixes(settings.GetText(CouvertureSauvegardeSettings.SkippedPrefixes));
            noBackup.AddRange(guestList.Where(g => jobs is null || BackupsReportRules.Counts(g, jobs, [], skipped))
                .Select(g => new ReportNoBackupData(dc.Id, dc.Name, g.VmId, g.Name, last.TryGetValue(g.VmId, out var b) ? b.At : null,
                    jobs?.Any(j => BackupCoverageRules.Covers(j.Job, g)) ?? true)));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Mail de rapport : sauvegardes de {Datacenter} non lues ({Message})", dc.Name, ex.Message);
        }
    }

    private async Task<IReadOnlyList<ReportStorageData>> ReadPbsAsync(DatacenterRecord server, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);
        var stores = await reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", null, ct);
        var result = new List<ReportStorageData>();
        foreach (var store in stores.Where(s => s.Total is > 0))
        {
            var history = new Dictionary<ReportPeriod, IReadOnlyList<ReportSample>>();
            foreach (var period in _AllPeriods)
            {
                try
                {
                    var points = await reader.GetAsync<List<PbsRrdPoint>>($"admin/datastore/{Uri.EscapeDataString(store.Store)}/rrd",
                        new Dictionary<string, string?> { ["timeframe"] = Timeframe(period), ["cf"] = "AVERAGE" }, ct);
                    history[period] = [.. points.Where(p => p.Used is > 0).Select(p => new ReportSample(p.Time, p.Used!.Value, p.Used.Value))];
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Historique du datastore {Store} de {Server} illisible : {Message}", store.Store, server.Name, ex.Message);
                }
            }

            result.Add(new ReportStorageData
            {
                PlaceId = server.Id, PlaceName = server.Name, Name = store.Store, Kind = ReportStorageKind.Pbs, Used = store.Used ?? 0, Total = store.Total ?? 0,
                History = history, Link = AppLinks.Pbs(server.Id, store.Store),
                FullAt = PbsUnixTime.FromSecondsOrNull(store.EstimatedFullDate)
            });
        }

        return result;
    }

    /// <summary>Backup scheduler (scheduled backups and runs); null if unreadable.</summary>
    private async Task<BackupPlannerDto?> PlanAsync(CancellationToken ct)
    {
        try
        {
            return await planner.GetAllAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Mail de rapport : planificateur de sauvegardes non lu");
            return null;
        }
    }

    /// <summary>Scheduled runs of the month: outcome recorded by the run's email (warnings included), otherwise that of the scheduler.</summary>
    private async Task<IReadOnlyList<ReportRunData>> RunsAsync(BackupPlannerDto plan, IReadOnlyList<DatacenterRecord> all, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var since = now - ReportMailRules.Length(ReportPeriod.Month);
            Dictionary<string, string> results;
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                results = await db.BackupMails.AsNoTracking().Where(m => m.ScheduledAt >= since && m.Result != null)
                    .ToDictionaryAsync(m => m.RunKey, m => m.Result!, StringComparer.Ordinal, ct);
            }

            return MapRuns(plan, all, since, results);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Mail de rapport : passages de sauvegarde non lus");
            return [];
        }
    }

    /// <summary>
    ///     Scheduled runs since <paramref name="since" />: the outcome is that recorded by the run's email (stored text), otherwise that of
    ///     <see cref="BackupsReportRules.Result" /> (warnings included), like the Backups report.
    /// </summary>
    internal static IReadOnlyList<ReportRunData> MapRuns(BackupPlannerDto plan, IReadOnlyList<DatacenterRecord> all, DateTimeOffset since,
        IReadOnlyDictionary<string, string> stored)
    {
        var results = stored.Where(s => Enum.TryParse<ReportRunResult>(s.Value, out _))
            .ToDictionary(s => s.Key, s => Enum.Parse<ReportRunResult>(s.Value), StringComparer.Ordinal);
        var names = all.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        var jobs = plan.Jobs.ToDictionary(j => (j.DatacenterId, j.Job.Id), j => BackupPlannerRules.Name(j.Job));
        return
        [
            .. plan.Runs.Where(r => !r.Manual && r.ScheduledAt >= since && (r.Missed || r.End is not null)).Select(r =>
                new ReportRunData(r.DatacenterId, names.GetValueOrDefault(r.DatacenterId, r.DatacenterId), jobs.GetValueOrDefault((r.DatacenterId, r.JobId), r.JobId),
                    r.ScheduledAt, BackupsReportRules.Result(r, results), AppLinks.BackupRun(r.DatacenterId, r.JobId, r.ScheduledAt, BackupMailRules.FirstUpid(r))))
        ];
    }

    /// <summary>Critical points and warnings of Health whose event is mentioned in the report ("Report" column).</summary>
    private async Task<IReadOnlyList<ReportFindingData>> FindingsAsync(CancellationToken ct)
    {
        var current = await rules.RulesAsync(ct);
        var report = current.Where(r => r.Report).Select(r => r.EventId).ToHashSet(StringComparer.Ordinal);
        return
        [
            // Recipients without an account (report addresses): no wall name.
            .. (await health.CurrentFindingsAsync(ct)).Where(f => f.Severity is HealthSeverity.Critical or HealthSeverity.Warning).Select(HealthWallScope.Anonymous).Select(f =>
                    new ReportFindingData(f.Severity, HealthTexts.InLanguage(f, HealthTexts.Current).Title, f.DatacenterName, f.Link, f.Check, NotificationCatalog.OfHealthCheck(f.Check)?.Id, f))
                .Where(f => f.EventId is null || report.Contains(f.EventId))
        ];
    }

    private async Task<IReadOnlyList<ReportLaboData>> LaboAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.AsNoTracking().Where(e => e.State == LaboState.Ready).ToListAsync(ct);
        return [.. envs.Select(e => new ReportLaboData(e.Name, e.OwnerName, e.ExpiresAt, $"/lab/environments/{e.Id}", e.DatacenterId))];
    }

    /// <summary>Numbered operations of the log per period (technical accounts excluded) and people of the week.</summary>
    private async Task<(IReadOnlyDictionary<ReportPeriod, int> Counts, int Operators)> OperationsAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await audits.CreateDbContextAsync(ct);
        var counts = new Dictionary<ReportPeriod, int>();
        foreach (var period in _AllPeriods)
        {
            var since = now - ReportMailRules.Length(period);
            counts[period] = await db.AuditLog.AsNoTracking()
                .CountAsync(a => a.Timestamp >= since && a.OperationNumber != null && !a.UserId.StartsWith("system"), ct);
        }

        var week = now - ReportMailRules.Length(ReportPeriod.Week);
        var operators = await db.AuditLog.AsNoTracking().Where(a => a.Timestamp >= week && a.OperationNumber != null && !a.UserId.StartsWith("system"))
            .Select(a => a.UserId).Distinct().CountAsync(ct);
        return (counts, operators);
    }

    private static string Timeframe(ReportPeriod period) => period switch
    {
        ReportPeriod.Day => "day",
        ReportPeriod.Month => "month",
        _ => "week"
    };

    /// <summary>Averages and peaks merged per instant (a missing peak equals the average).</summary>
    private static IReadOnlyList<ReportSample> Merge<T>(IReadOnlyList<T> avg, IReadOnlyList<T> max, Func<T, long> timeOf, Func<T, double?> valueOf)
    {
        var peaks = max.Where(p => valueOf(p) is not null).GroupBy(timeOf).ToDictionary(g => g.Key, g => valueOf(g.First())!.Value);
        return [.. avg.Where(p => valueOf(p) is not null).Select(p => new ReportSample(timeOf(p), valueOf(p)!.Value, Math.Max(valueOf(p)!.Value, peaks.GetValueOrDefault(timeOf(p), valueOf(p)!.Value))))];
    }
}
