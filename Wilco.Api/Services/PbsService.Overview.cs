using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

/// <summary>
///     Reading of a PBS server for its page: node state, datastores (space, GC), scheduled jobs, token permissions, PVE storages that
///     write to it. Nothing is modified.
/// </summary>
internal sealed partial class PbsService
{
    /// <summary>
    ///     Reading of a server, without a user's arming (set on each response). When unreachable, it comes back as an error without making
    ///     the others fail.
    /// </summary>
    private async Task<PbsOverviewDto> ReadOverviewAsync(DatacenterRecord server, CancellationToken ct)
    {
        var dto = EndpointService.ToDto(server, arming.Status(AppUser.System.Id, server));
        var readAt = time.GetUtcNow();
        var reader = clients.CreateReader(server);
        try
        {
            var versionTask = reader.GetAsync<PveVersion>("version", ct: ct);
            var usageTask = reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct);
            var listTask = OptionalAsync(() => reader.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct));
            var statusTask = ReadNodeStatusAsync(server, reader, ct);
            var jobsTask = ReadJobsAsync(reader, ct);
            var writersTask = WritersAsync(server, false, ct);

            var version = await versionTask;
            var usage = await usageTask;
            var list = await listTask ?? [];
            var jobs = await jobsTask;
            var status = await statusTask;
            var serverWriters = await writersTask;

            var names = usage.Select(u => u.Store).Concat(list.Select(l => l.Store)).Distinct(StringComparer.Ordinal).ToList();
            var access = await ReadAccessAsync(server, reader, names.Concat(serverWriters.Select(w => w.Datastore)), false, ct);
            var gcJobs = jobs.Where(j => j.Type == "gc").GroupBy(j => j.Store ?? j.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var datastores = await Task.WhenAll(names.Select(name => ReadDatastoreAsync(reader, name, usage.FirstOrDefault(u => u.Store == name),
                list.FirstOrDefault(l => l.Store == name), gcJobs.GetValueOrDefault(name), ct)));

            return new PbsOverviewDto
            {
                Server = dto with { EntryPoints = clients.EntryPoints(server) },
                Reachable = true,
                Version = version.Version,
                StatusReadable = status is not null,
                UptimeSeconds = status?.Uptime ?? 0,
                CpuCount = status?.Cpuinfo?.Cpus,
                Kernel = PbsUpdates.RunningKernel(status),
                CpuUsage = status?.Cpu ?? 0,
                MemUsed = status?.Memory?.Used ?? 0,
                MemTotal = status?.Memory?.Total ?? 0,
                JobsReadable = access.PermissionsRead
                    ? access.Checks.Where(c => c.Privilege == PbsPrivileges.DatastoreAudit).All(c => c.Granted)
                    : datastores.Length > 0,
                TasksReadable = !access.PermissionsRead || access.Checks.Any(c => c is { Path: PbsPrivileges.TasksPath, Privilege: PbsPrivileges.SysAudit, Granted: true }),
                Datastores = datastores.OrderBy(d => d.Name, StringComparer.Ordinal).ToList(),
                Jobs = jobs.Where(j => j.Type != "gc" || gcJobs.Count > 0).ToList(),
                Access = access,
                Writers = serverWriters,
                ReadAt = readAt
            };
        }
        catch (ApiException ex)
        {
            logger.LogWarning("PBS {Server} illisible : {Message}", server.Name, ex.Message);
            return new PbsOverviewDto
            {
                Server = dto with { EntryPoints = clients.EntryPoints(server) },
                Reachable = false,
                Error = new ErrorDetail { Code = ex.Code, Message = ex.Message, TechnicalDetails = ex.TechnicalDetails, Context = ex.Context },
                ReadAt = readAt
            };
        }
    }

    /// <summary>Server state; null if refused (Sys.Audit missing) or unreadable.</summary>
    private async Task<PbsNodeStatus?> ReadNodeStatusAsync(DatacenterRecord server, ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<PbsNodeStatus>("nodes/localhost/status", ct: ct);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403)
        {
            logger.LogDebug("PBS {Server} : état du serveur refusé au jeton {Token} ({Message})", server.Name, server.TokenId, ex.Message);
            return null;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("PBS {Server} : état du serveur illisible : {Message}", server.Name, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     A datastore: usage (list of datastores), deduplication and counters (status), namespaces, last GC (GC job, otherwise
    ///     GC status). Each additional read can fail without hiding the others.
    /// </summary>
    private static async Task<PbsDatastoreDto> ReadDatastoreAsync(ProxmoxClient reader, string name, PbsDatastoreUsage? usage, PbsDatastoreListItem? item,
        PbsJobDto? gcJob, CancellationToken ct)
    {
        var path = DatastorePath(name);
        var statusTask = OptionalAsync(() => reader.GetAsync<PbsDatastoreStatus>($"{path}/status", new Dictionary<string, string?> { ["verbose"] = "true" }, ct));
        var namespacesTask = OptionalAsync(() => reader.GetAsync<List<PbsNamespaceItem>>($"{path}/namespace", ct: ct));
        var gcTask = gcJob is null ? ReadGcAsync(reader, name, ct) : Task.FromResult<(DateTimeOffset? Time, string? Status, string? Upid)?>(null);
        var status = await statusTask;
        var namespaces = await namespacesTask;
        var gc = await gcTask;

        var total = usage?.Total ?? status?.Total;
        var used = usage?.Used ?? status?.Used;
        var counts = status?.Counts?.All.ToList();
        return new PbsDatastoreDto
        {
            Name = name,
            Total = total ?? 0,
            Used = used ?? 0,
            Available = usage?.Avail ?? status?.Avail ?? 0,
            UsageReadable = total is > 0,
            EstimatedFull = PbsUnixTime.FromSecondsOrNull(usage?.EstimatedFullDate),
            Error = usage?.Error,
            LastGc = gcJob?.LastRunEnd ?? gc?.Time,
            LastGcStatus = gcJob?.LastRunState ?? gc?.Status,
            LastGcUpid = gc?.Upid,
            NextGc = gcJob?.NextRun,
            Comment = item?.Comment,
            Maintenance = PbsContentRules.Maintenance(item?.Maintenance),
            DedupFactor = status?.GcStatus?.Deduplication
                ?? (status?.GcStatus is { IndexDataBytes: > 0, DiskBytes: > 0 } g ? (double)g.IndexDataBytes.Value / g.DiskBytes.Value : null),
            Namespaces = namespaces?.Select(n => PbsContentRules.Namespace(n.Ns)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [],
            GroupCount = counts is { Count: > 0 } ? (int)counts.Sum(c => c.Groups ?? 0) : null,
            SnapshotCount = counts is { Count: > 0 } ? (int)counts.Sum(c => c.Snapshots ?? 0) : null
        };
    }

    /// <summary>Token permissions, kept for a few minutes; a gap is logged (without secret) on each new read.</summary>
    private async Task<PbsAccessDto> ReadAccessAsync(DatacenterRecord server, ProxmoxClient reader, IEnumerable<string> stores, bool refresh,
        CancellationToken ct)
    {
        var storeList = stores.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        // A module has a token of its own, with other rights.
        var key = $"{server.Id}|{server.UpdatedAt.UtcTicks}|{await reader.PlaceAsync(ct)}|{string.Join(',', storeList)}";
        if (refresh)
            _Access.Invalidate(key);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.AccessCacheSeconds));
        return await _Access.GetOrAddAsync(key, ttl, async token =>
        {
            var access = await PbsAccessReader.ReadAsync(reader, server.TokenId, storeList, (int)settings.GetInteger(PbsSettings.AccessMaxStores), token);
            if (PbsPrivileges.Summary(access.TokenId, access.Checks) is { } summary)
                logger.LogWarning("PBS {Server} : {Summary}", server.Name, summary);
            else if (!access.PermissionsRead)
                logger.LogWarning("PBS {Server} : {Error}", server.Name, access.PermissionsError);
            return access;
        }, ct);
    }

    private async Task<IReadOnlyList<PbsWriterDto>> WritersAsync(DatacenterRecord server, bool refresh, CancellationToken ct)
    {
        try
        {
            return (await writers.GetWritersAsync(refresh, ct)).For(server);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Stockages PBS des datacenters illisibles : {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>Scheduled jobs: each type is read separately, a missing type (PBS version, permissions) does not prevent the others.</summary>
    private static async Task<List<PbsJobDto>> ReadJobsAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var perType = await Task.WhenAll(_JobTypes.Select(async type =>
        {
            var jobs = await OptionalAsync(() => reader.GetAsync<List<PbsJob>>($"admin/{type}", ct: ct));
            return (jobs ?? []).Select(j => new PbsJobDto
            {
                Id = j.Id ?? j.Store ?? type,
                Type = type,
                Store = j.Store,
                Schedule = j.Schedule,
                Comment = j.Comment,
                LastRunState = j.LastRunState,
                LastRunEnd = j.LastRunEndTime is > 0 ? PbsUnixTime.FromSeconds(j.LastRunEndTime.Value) : null,
                NextRun = j.NextRun is > 0 ? PbsUnixTime.FromSeconds(j.NextRun.Value) : null,
                Namespace = string.IsNullOrEmpty(j.Ns) ? null : j.Ns,
                Disabled = j.Disable == true,
                MaxDepth = j.MaxDepth,
                KeepsSomething = type != "prune" || new[] { j.KeepLast, j.KeepHourly, j.KeepDaily, j.KeepWeekly, j.KeepMonthly, j.KeepYearly }.Any(k => k is > 0)
            });
        }));
        var all = perType.SelectMany(j => j).ToList();
        // The GC job of a PBS may not tell its schedule: it is in the datastore's configuration (gc-schedule).
        if (all.Any(j => j.Type == "gc" && string.IsNullOrWhiteSpace(j.Schedule)))
            all = WithGcSchedules(all, await OptionalAsync(() => reader.GetAsync<List<PbsDatastoreConfigItem>>("config/datastore", ct: ct)) ?? []);
        return all;
    }

    /// <summary>GC jobs without a schedule: that of the datastore (<c>gc-schedule</c>); other jobs and GCs that have their own stay as they are.</summary>
    internal static List<PbsJobDto> WithGcSchedules(IEnumerable<PbsJobDto> jobs, IReadOnlyCollection<PbsDatastoreConfigItem> stores) =>
    [
        .. jobs.Select(j => j.Type == "gc" && string.IsNullOrWhiteSpace(j.Schedule)
            && stores.FirstOrDefault(s => string.Equals(s.Name, j.Store ?? j.Id, StringComparison.Ordinal))?.GcSchedule is { Length: > 0 } schedule ? j with { Schedule = schedule } : j)
    ];

    /// <summary>Last GC of a datastore (PBS without scheduled GC jobs): the UPID carries the date, its status the outcome.</summary>
    private static async Task<(DateTimeOffset? Time, string? Status, string? Upid)?> ReadGcAsync(ProxmoxClient reader, string store, CancellationToken ct)
    {
        JsonElement gc;
        try
        {
            gc = await reader.GetAsync<JsonElement>(DatastorePath(store) + "/gc", ct: ct);
        }
        catch (ApiException)
        {
            return null;
        }

        if (gc.ValueKind != JsonValueKind.Object || !gc.TryGetProperty("upid", out var upidElement) || PveJson.Text(upidElement) is not { } upid)
            return null;
        if (!Upid.TryParse(upid, out var parsed))
            return (null, null, upid);

        var status = await OptionalAsync(() => reader.GetAsync<PveTaskStatus>($"nodes/localhost/tasks/{Uri.EscapeDataString(upid)}/status", ct: ct));
        var state = status is null ? (string?)null : TaskStateMapper.From(status.Status, status.ExitStatus) == TaskState.Running ? "running" : status.ExitStatus;
        return (parsed.StartTime, state, upid);
    }
}
