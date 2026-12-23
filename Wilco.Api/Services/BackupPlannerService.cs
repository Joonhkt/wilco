using System.Collections.Concurrent;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Backup planner (Tools): scheduled backups of each visible datacenter, estimated durations, history.</summary>
public interface IBackupPlannerService
{
    /// <summary>
    ///     Scheduled backups of the datacenters the caller reads in full, with their destination and estimated durations, and the runs
    ///     recognized in the vzdump tasks of each node (reading kept for the time of its parameter; <paramref name="refresh" /> reads again, at most
    ///     once per configured interval).
    /// </summary>
    Task<BackupPlannerDto> GetAsync(bool refresh, CancellationToken ct);

    /// <summary>
    ///     Page of a run (mail link): the backup, its destination and each VM read from the logs; a scheduled run is
    ///     found by its planned time (Unix seconds), an off-schedule run by the UPID of one of its tasks. Null: unknown or no longer kept.
    /// </summary>
    Task<BackupRunReportDto?> GetRunAsync(string datacenterId, string? jobId, long? scheduledAt, string? upid, CancellationToken ct);
}

/// <summary>Planner readings without a caller (run mail): all datacenters.</summary>
internal interface IBackupRunReports
{
    Task<BackupPlannerDto> GetAllAsync(CancellationToken ct);

    Task<BackupRunReportDto> ReportAsync(string datacenterId, BackupRunDto run, CancellationToken ct);
}

/// <summary>
///     Planner readings to redo: a scheduled backup written or a datacenter color changed makes them outdated (without
///     a dependency of the planner on those that write).
/// </summary>
public interface IBackupPlannerInvalidation
{
    void Invalidate(string datacenterId);

    /// <summary>True (only once) if the reading of this datacenter has been declared outdated since.</summary>
    bool Take(string datacenterId);
}

internal sealed class BackupPlannerInvalidation : IBackupPlannerInvalidation
{
    private readonly ConcurrentDictionary<string, byte> _Stale = new(StringComparer.Ordinal);

    public void Invalidate(string datacenterId) => _Stale[datacenterId] = 0;

    public bool Take(string datacenterId) => _Stale.TryRemove(datacenterId, out _);
}

internal sealed partial class BackupPlannerService(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IClusterConfigService config,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAccessContext access,
    ISettingsService settings,
    IBackupPlannerInvalidation invalidation,
    IMemoryCache facts,
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditRepository audits,
    TimeProvider time,
    ILogger<BackupPlannerService> logger) : IBackupPlannerService, IBackupRunReports
{
    private readonly AsyncTtlCache<DatacenterPlan> _Plans = new(time);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _ReadAt = new(StringComparer.Ordinal);

    public async Task<BackupPlannerDto> GetAsync(bool refresh, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        return await PlanAsync([.. (await datacenters.GetAllAsync(ct)).Where(d => scope.CoversDatacenter(d.Id))], refresh, ct);
    }

    public async Task<BackupPlannerDto> GetAllAsync(CancellationToken ct) => await PlanAsync(await datacenters.GetAllAsync(ct), false, ct);

    private async Task<BackupPlannerDto> PlanAsync(IReadOnlyList<DatacenterRecord> visible, bool refresh, CancellationToken ct)
    {
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(PlanificateurSettings.CacheSeconds));
        var minRefresh = TimeSpan.FromSeconds(settings.GetInteger(PlanificateurSettings.RefreshSeconds));
        var now = time.GetUtcNow();
        var pbsNames = await PbsNamesAsync(ct);
        var plans = await Task.WhenAll(visible.Select(dc =>
        {
            // Write since the last reading: read again. "Refresh": read again, unless the reading is very recent (any reader can click).
            var stale = invalidation.Take(dc.Id);
            if (stale || (refresh && (!_ReadAt.TryGetValue(dc.Id, out var readAt) || now - readAt >= minRefresh)))
                _Plans.Invalidate(dc.Id);
            return _Plans.GetOrAddAsync(dc.Id, ttl, token => ReadAsync(dc, pbsNames, token), ct);
        }));
        return new BackupPlannerDto
        {
            Datacenters = [.. plans.Zip(visible, (p, dc) => p.Datacenter with { Color = DatacenterColors.Of(dc.Number, dc.Color) })],
            Jobs = [.. plans.SelectMany(p => p.Jobs)],
            Runs = [.. plans.SelectMany(p => p.Runs).OrderByDescending(r => r.Start)],
            DayStartHour = (int)settings.GetInteger(PlanificateurSettings.DayStartHour),
            DeadlineHour = (int)settings.GetInteger(PlanificateurSettings.DeadlineHour),
            LateRuns = (int)settings.GetInteger(PlanificateurSettings.LateRuns),
            UnknownMinutes = (int)settings.GetInteger(PlanificateurSettings.UnknownMinutes),
            SnapMinutes = (int)settings.GetInteger(PlanificateurSettings.SnapMinutes),
            MaxOccurrences = (int)settings.GetInteger(PlanificateurSettings.MaxOccurrences)
        };
    }

    private sealed record DatacenterPlan(BackupPlannerDatacenterDto Datacenter, IReadOnlyList<BackupPlannerJobDto> Jobs, IReadOnlyList<BackupRunDto> Runs);

    /// <summary>Name of the VM of manual single-VM runs without a name read from the log, from the inventory (unreadable or VM gone: the run keeps "VM n").</summary>
    private async Task<IReadOnlyList<BackupRunDto>> WithVmNamesAsync(DatacenterRecord dc, IReadOnlyList<BackupRunDto> runs, CancellationToken ct)
    {
        if (!runs.Any(r => r.VmId is not null))
            return runs;
        try
        {
            var names = (await inventory.GetGuestsAsync(dc, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
            return [.. runs.Select(r => r.VmId is { } vm && r.VmName is null && names.GetValueOrDefault(vm) is { Length: > 0 } name ? r with { VmName = name } : r)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation("Planificateur : VM de {Datacenter} illisibles pour les noms : {Message}", dc.Name, ex.Message);
            return runs;
        }
    }

    /// <summary>What the log of a finished task said (it no longer changes): volume written and reason of a failure.</summary>
    private sealed record TaskFacts(long? Written, string? Error, string? VmName = null);

    private async Task<DatacenterPlan> ReadAsync(DatacenterRecord dc, IReadOnlyDictionary<string, string> pbsNames, CancellationToken ct)
    {
        _ReadAt[dc.Id] = time.GetUtcNow();
        var head = new BackupPlannerDatacenterDto { Id = dc.Id, Name = dc.Name, Color = DatacenterColors.Of(dc.Number, dc.Color), Protection = dc.Protection };
        BackupJobsDto read;
        try
        {
            read = await config.GetBackupJobsAsync(dc.Id, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Planificateur : sauvegardes de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
            return new DatacenterPlan(head with { Error = ex.Message }, [], []);
        }

        if (read.Error is not null)
            return new DatacenterPlan(head with { Error = read.Error }, [], []);

        var reader = clients.CreateReader(dc);
        var targets = await TargetsAsync(dc, reader, pbsNames, ct);
        var now = time.GetUtcNow();
        var since = now.AddDays(-settings.GetInteger(PlanificateurSettings.HistoryDays));
        var tolerance = TimeSpan.FromSeconds(settings.GetInteger(PlanificateurSettings.ToleranceSeconds));
        var max = (int)settings.GetInteger(PlanificateurSettings.MaxOccurrences);
        var planned = read.Jobs.ToDictionary(j => j.Id, j => BackupPlannerRules.Occurrences(j.Schedule, since.Add(-tolerance), now, TimeZoneInfo.Local, max),
            StringComparer.Ordinal);
        IReadOnlyList<VzdumpTask> tasks;
        bool unread;
        try
        {
            (tasks, unread) = await TasksAsync(dc, reader, since, ct);
        }
        catch (ApiException ex)
        {
            // Unreadable nodes (cluster/resources): only this datacenter is in error, the others keep their schedule.
            logger.LogInformation("Planificateur : nœuds de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
            return new DatacenterPlan(head with { Error = ex.Message }, [], []);
        }

        // By time first; for tasks owned by no one or to be disambiguated: their first line says what they back up.
        var created = await CreatedAsync(dc.Id, read.Jobs, since, ct);
        var runs = BackupPlannerRules.Runs(dc.Id, read.Jobs, planned, tasks, tolerance, created);
        var placed = runs.Where(r => !r.Manual).SelectMany(r => r.Tasks).Select(t => t.Upid).ToHashSet(StringComparer.Ordinal);
        var unsure = tasks.Where(t => !placed.Contains(t.Upid)).ToList();
        if (unsure.Count > 0)
        {
            var commands = await CommandsAsync(reader, unsure, ct);
            runs = BackupPlannerRules.Runs(dc.Id, read.Jobs, planned, tasks.Select(t => commands.TryGetValue(t.Upid, out var c) ? t with { Command = c } : t), tolerance,
                created);
        }

        runs = await WithFactsAsync(reader, runs, ct);
        runs = await WithVmNamesAsync(dc, runs, ct);
        // Runs skipped during a maintenance pause: intended, not "not started".
        var pauses = await PausesAsync(dc.Id, ct);
        runs =
        [
            .. runs.Concat(BackupPlannerRules.Missed(dc.Id, read.Jobs, planned, runs, now, tolerance)
                .Where(m => !MaintenanceBackupRules.Paused(m.JobId, m.ScheduledAt, pauses))).OrderByDescending(r => r.Start)
        ];
        var count = (int)settings.GetInteger(PlanificateurSettings.EstimateRuns);

        var jobs = read.Jobs.Select(job =>
        {
            var target = job.Storage is { } storage && targets.TryGetValue(storage, out var t) ? t : (Label: job.Storage, Key: job.Storage is null ? null : $"{dc.Id}/{job.Storage}");
            var estimate = BackupPlannerRules.Estimate(runs.Where(r => r.JobId == job.Id), planned[job.Id], count);
            return new BackupPlannerJobDto
            {
                DatacenterId = dc.Id, Job = job, TargetLabel = target.Label, TargetKey = target.Key, EstimatedMinutes = estimate.Mean,
                LongestMinutes = estimate.Longest
            };
        }).ToList();
        return new DatacenterPlan(head with { Storages = read.Storages, TasksUnread = unread }, jobs, runs);
    }

    /// <summary>
    ///     Destination of each storage: a PBS storage is named after the PBS server registered at this address (otherwise the address),
    ///     and two storages to the same datastore overlap, even from one datacenter to another; the others, per datacenter.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, (string? Label, string? Key)>> TargetsAsync(DatacenterRecord dc, ProxmoxClient reader,
        IReadOnlyDictionary<string, string> pbsNames, CancellationToken ct)
    {
        List<PveStorageConfig> configs;
        try
        {
            configs = await reader.GetAsync<List<PveStorageConfig>>("storage", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Planificateur : stockages de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
            return new Dictionary<string, (string?, string?)>(StringComparer.Ordinal);
        }

        return configs.Where(c => c.Storage.Length > 0).GroupBy(c => c.Storage, StringComparer.Ordinal).ToDictionary(g => g.Key, g =>
        {
            var c = g.First();
            if (c.Type != "pbs" || string.IsNullOrWhiteSpace(c.Server))
                return ((string?)c.Storage, (string?)$"{dc.Id}/{c.Storage}");
            var host = c.Server.Trim().ToLowerInvariant();
            return (pbsNames.TryGetValue(host, out var name) ? name : c.Server.Trim(), $"pbs:{host}/{c.Datastore?.Trim()}");
        }, StringComparer.Ordinal);
    }

    /// <summary>Registered PBS servers, by host ("198.51.100.20" → "pbs-demo1").</summary>
    private async Task<IReadOnlyDictionary<string, string>> PbsNamesAsync(CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pbs in await pbsServers.GetAllAsync(ct))
        {
            if (Uri.TryCreate(pbs.ApiUrl, UriKind.Absolute, out var url))
                names.TryAdd(url.Host.ToLowerInvariant(), pbs.Name);
        }

        return names;
    }

    /// <summary>vzdump tasks of each online node since <paramref name="since" />; an unreadable node is skipped.</summary>
    /// <summary>vzdump tasks of each online node; <c>Unread</c>: a node did not answer.</summary>
    private async Task<(IReadOnlyList<VzdumpTask> Tasks, bool Unread)> TasksAsync(DatacenterRecord dc, ProxmoxClient reader, DateTimeOffset since, CancellationToken ct)
    {
        var limit = settings.GetInteger(PlanificateurSettings.TasksPerNode).ToString(CultureInfo.InvariantCulture);
        var nodes = (await inventory.GetNodesAsync(dc, ct)).Where(n => n.Online).ToList();
        var reads = await Task.WhenAll(nodes.Select(async node =>
        {
            try
            {
                var items = await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node.Name)}/tasks",
                    new Dictionary<string, string?>
                    {
                        ["typefilter"] = "vzdump", ["since"] = since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ["limit"] = limit, ["source"] = "all"
                    }, ct);
                return items.Where(t => t is { Type: "vzdump", Upid: not null, StartTime: not null }).Select(t =>
                {
                    // A running task carries "RUNNING" and the current time as end (pve-manager, Tasks.pm).
                    var running = string.IsNullOrEmpty(t.Status) || t.Status == "RUNNING";
                    return new VzdumpTask(t.Node ?? node.Name, t.Upid!, DateTimeOffset.FromUnixTimeSeconds(t.StartTime!.Value),
                        running || t.EndTime is null ? null : DateTimeOffset.FromUnixTimeSeconds(t.EndTime.Value), running ? null : t.Status);
                }).ToList();
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Planificateur : tâches de {Node} ({Datacenter}) illisibles : {Message}", node.Name, dc.Name, ex.Message);
                return null;
            }
        }));
        return ([.. reads.OfType<List<VzdumpTask>>().SelectMany(r => r)], reads.Any(r => r is null));
    }

    /// <summary>First line of the log of each task (two lines read, kept: it no longer changes), with bounded parallelism.</summary>
    private async Task<IReadOnlyDictionary<string, string>> CommandsAsync(ProxmoxClient reader, IReadOnlyList<VzdumpTask> tasks, CancellationToken ct)
    {
        var found = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(tasks, Parallelism(ct), async (task, token) =>
        {
            var key = $"planificateur-commande:{task.Upid}";
            if (!facts.TryGetValue(key, out string? command))
            {
                var log = await ReadLogAsync(reader, task.Node, task.Upid, "2", token);
                if (log is null)
                    return;
                command = log.FirstOrDefault(l => l.Contains("starting new backup job", StringComparison.Ordinal)) ?? "";
                facts.Set(key, command, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromDays(1), Size = 1 });
            }

            if (command is { Length: > 0 })
                found[task.Upid] = command;
        });
        return found;
    }

    /// <summary>
    ///     Volume written and failure reason of the most recent finished runs (parameter), read from the logs of their tasks with bounded
    ///     parallelism; only these two facts are kept, not the log.
    /// </summary>
    private async Task<IReadOnlyList<BackupRunDto>> WithFactsAsync(ProxmoxClient reader, IReadOnlyList<BackupRunDto> runs, CancellationToken ct)
    {
        var max = (int)settings.GetInteger(PlanificateurSettings.HistoryLogs);
        if (max <= 0)
            return runs;
        var lines = settings.GetInteger(PbsSettings.VzdumpLogLines).ToString(CultureInfo.InvariantCulture);
        var chosen = runs.Where(r => r.End is not null).Take(max).ToList();
        var read = new ConcurrentDictionary<string, TaskFacts>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(chosen.SelectMany(r => r.Tasks), Parallelism(ct), async (task, token) =>
        {
            if (await FactsAsync(reader, task, lines, token) is { } found)
                read[task.Upid] = found;
        });

        return runs.Select(run =>
        {
            if (!chosen.Contains(run))
                return run;
            var known = run.Tasks.Select(t => read.GetValueOrDefault(t.Upid)).OfType<TaskFacts>().ToList();
            var written = known.Any(f => f.Written is not null) ? known.Sum(f => f.Written ?? 0) : (long?)null;
            // The name the VM had at the time of the run (task log), not that of the VM that has taken its no. since.
            return run with
            {
                Bytes = written, Error = run.Ok ? null : known.Select(f => f.Error).FirstOrDefault(e => e is not null),
                VmName = run.VmId is not null ? known.Select(f => f.VmName).FirstOrDefault(n => n is not null) : run.VmName
            };
        }).ToList();
    }

    private async Task<TaskFacts?> FactsAsync(ProxmoxClient reader, BackupRunTaskDto task, string lines, CancellationToken ct)
    {
        var key = $"planificateur-faits:{task.Upid}";
        if (facts.TryGetValue(key, out TaskFacts? cached))
            return cached;
        if (await ReadLogAsync(reader, task.Node, task.Upid, lines, ct) is not { } log)
            return null;
        var error = PbsContentRules.VzdumpFailures(log).Select(f => string.Create(CultureInfo.InvariantCulture, $"VM {f.VmId} : {f.Message}")).FirstOrDefault()
                    ?? BackupPlannerRules.FirstError(log);
        var found = new TaskFacts(BackupPlannerRules.Written(log), error, BackupPlannerRules.GuestName(log));
        facts.Set(key, found, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromDays(1), Size = 1 });
        return found;
    }

    /// <summary>Creation time, from the log, of the backups created by wilco within the history window.</summary>
    private async Task<IReadOnlyDictionary<string, DateTimeOffset>> CreatedAsync(string datacenterId, IReadOnlyList<BackupJobDto> jobs, DateTimeOffset since,
        CancellationToken ct)
    {
        // Read by the log repository (audit database account), never by the application database.
        var page = await audits.QueryAsync(new AuditQuery { Action = AuditActions.BackupJob, DatacenterId = datacenterId, From = since, PageSize = 500 }, ct);
        return BackupPlannerRules.Created(jobs, page.Items.Where(e => e.Success).Select(e => (e.EntityName, e.Timestamp, e.Details)));
    }

    private async Task<IReadOnlyList<(string JobId, DateTimeOffset From, DateTimeOffset? To)>> PausesAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.BackupPauses.AsNoTracking().Where(p => p.DatacenterId == datacenterId).Select(p => new { p.JobId, p.PausedAt, p.ResumedAt }).ToListAsync(ct);
        return [.. rows.Select(r => (r.JobId, r.PausedAt, r.ResumedAt))];
    }

    private async Task<IReadOnlyList<string>?> ReadLogAsync(ProxmoxClient reader, string node, string upid, string lines, CancellationToken ct)
    {
        try
        {
            var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{Uri.EscapeDataString(node)}/tasks/{Uri.EscapeDataString(upid)}/log",
                new Dictionary<string, string?> { ["start"] = "0", ["limit"] = lines }, ct);
            return [.. log.OrderBy(l => l.N).Select(l => l.T ?? "")];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Planificateur : journal de {Upid} illisible : {Message}", upid, ex.Message);
            return null;
        }
    }

    private ParallelOptions Parallelism(CancellationToken ct) =>
        new() { MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(PlanificateurSettings.LogsParallel)), CancellationToken = ct };
}
