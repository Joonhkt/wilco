using Wilco.Connecteur.Proxmox;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface ITaskQueryService
{
    /// <summary>Recent tasks (/cluster/tasks) of one or all datacenters, and those of the PBS servers (read entirely).</summary>
    Task<IReadOnlyList<TaskDto>> GetRecentAsync(string? datacenterId, CancellationToken ct);

    /// <summary>Failed tasks of the last <paramref name="hours" /> hours, live and in the archive, within the caller's scope (like Health).</summary>
    Task<int> CountFailuresAsync(int hours, CancellationToken ct);

    /// <summary>
    ///     One slice of the Tasks page: running and recent tasks read live, merged with the task archive; null cursor: the
    ///     first one (running included), otherwise the finished ones older than the cursor.
    /// </summary>
    Task<TaskPageDto> GetPageAsync(string? datacenterId, TaskCursor? older, CancellationToken ct);

    /// <summary>One slice of the "Tasks" tab of a VM: its own (before a migration included), not those of a former VM with the same VMID.</summary>
    Task<TaskPageDto> GetGuestPageAsync(string datacenterId, int vmId, TaskCursor? older, CancellationToken ct);

    /// <summary>One slice of the tasks of a deleted VM: those of its last life, up to and including its deletion, kept by the archive.</summary>
    Task<TaskPageDto> GetGoneGuestPageAsync(string datacenterId, int vmId, TaskCursor? older, CancellationToken ct);

    /// <summary>
    ///     "Its life" of a VM: its Proxmox tasks (live, one read, and archive) and its wilco operations (with the permission to read
    ///     the log on the datacenter) gathered, from its creation to its deletion (<paramref name="gone" />); kept for a few seconds
    ///     (<see cref="InterfaceSettings.VmLifeCacheSeconds" />).
    /// </summary>
    Task<GuestLifeStoryDto> GetGuestLifeAsync(string datacenterId, int vmId, bool gone, CancellationToken ct);

    Task<TaskLogDto> GetLogAsync(string datacenterId, string upid, CancellationToken ct);
    Task<OperationResult> StopAsync(string datacenterId, string upid, AppUser user, CancellationToken ct);

    /// <summary>Follows a running task launched outside the application: it joins My tasks, same row and same end reported.</summary>
    Task<TaskDto> FollowAsync(string datacenterId, string upid, AppUser user, CancellationToken ct);
}

internal sealed class TaskQueryService(
    IDatacenterRepository repository,
    IPbsServerRepository pbsServers,
    IPbsService pbs,
    IEndpointResolver resolver,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    IAuditService audit,
    IAuditRepository auditLog,
    IAccessContext access,
    IInfraScope scope,
    IJobRunner jobs,
    IInventoryService inventory,
    ISettingsService settings,
    ITaskArchiveStore archive,
    IGuestOperationsService guests,
    TimeProvider time,
    ILogger<TaskQueryService> logger,
    IMemoryCache? cache = null) : ITaskQueryService
{
    /// <summary>Archive slices read at most to fill a page when the scope hides part of them.</summary>
    private const int MaxArchiveScans = 20;

    private int MaxTasks => (int)Math.Max(1, settings.GetInteger(TasksSettings.QueryMaxTasks));

    private int GuestTasks => (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmTaskCount));

    public async Task<IReadOnlyList<TaskDto>> GetRecentAsync(string? datacenterId, CancellationToken ct) => (await GetPageAsync(datacenterId, null, ct)).Tasks;

    // "9 failures in 24 h" on the dashboard against 12 in Health: same base, the live read and the archive over the whole window.
    public async Task<int> CountFailuresAsync(int hours, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddHours(-Math.Max(1, hours));
        var (live, endpoints) = await ReadLiveAsync(null, ct);
        var archived = await ReadFailuresAsync(query => ArchivedAsync(query, ct), endpoints, since, MaxTasks);
        return (await VisibleAsync(live, ct)).Concat(await VisibleAsync(archived, ct))
            .Where(t => t.State == TaskState.Error && (t.EndedAt ?? t.StartedAt) >= since)
            .DistinctBy(t => (t.DatacenterId, t.Upid)).Count();
    }

    /// <summary>All failed tasks of the archive since <paramref name="since" />, read in slices of <paramref name="pageSize" /> (not only the first).</summary>
    internal static async Task<IReadOnlyList<TaskDto>> ReadFailuresAsync(Func<TaskArchiveQuery, Task<IReadOnlyList<TaskDto>>> page, IReadOnlyList<DatacenterRecord> endpoints,
        DateTimeOffset since, int pageSize)
    {
        var failures = new List<TaskDto>();
        TaskCursor? cursor = null;
        while (true)
        {
            var rows = await page(new TaskArchiveQuery(endpoints, cursor, pageSize) { After = since, State = TaskState.Error });
            failures.AddRange(rows);
            if (rows.Count < pageSize)
                return failures;
            var next = TaskArchiveRules.CursorAfter(rows.OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Upid, StringComparer.Ordinal).Last());
            if (next == cursor)
                return failures;
            cursor = next;
        }
    }

    public async Task<TaskPageDto> GetPageAsync(string? datacenterId, TaskCursor? older, CancellationToken ct)
    {
        var (live, endpoints) = await ReadLiveAsync(datacenterId, ct);
        var limit = MaxTasks;
        // Scope applied BEFORE cutting at the limit: otherwise a restricted person sees almost empty pages.
        var visibleLive = await VisibleAsync(live, ct);
        var cursor = TaskCursorProtection.Reveal(older);
        var tasks = new List<TaskDto>();
        var finished = 0;
        TaskCursor? next = null;
        for (var scan = 0; scan < MaxArchiveScans; scan++)
        {
            var raw = await ArchivedAsync(new TaskArchiveQuery(endpoints, cursor, limit + 1), ct);
            var page = TaskArchiveRules.Page(visibleLive, await VisibleAsync(raw, ct), cursor, Math.Max(1, limit - finished));
            var known = tasks.Select(t => (t.DatacenterId, t.Upid)).ToHashSet();
            var added = page.Tasks.Where(t => known.Add((t.DatacenterId, t.Upid))).ToList();
            tasks.AddRange(added);
            finished += added.Count(t => t.IsFinished);
            next = page.Older;
            // The archive has more (limit + 1 rows read) but the scope hid enough of them: we continue further.
            if (next is not null || finished >= limit || raw.Count <= limit)
                break;
            cursor = TaskArchiveRules.CursorAfter(raw.OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Upid, StringComparer.Ordinal).ElementAt(limit - 1));
            next = TaskCursorProtection.Hide(cursor);
        }

        return new TaskPageDto { Tasks = await LinkAsync(BackupLaunchRules.Link(await RenameCurrentLifeAsync(tasks, endpoints, ct)), ct), Older = next };
    }

    /// <summary>
    ///     The tasks of a VM done after its last deletion carry the current name of the VM, not the one an archive or a log
    ///     had noted with an inventory then lagging behind (VMID reused, validation 6: "Start" of the new VM named like the old one).
    /// </summary>
    private async Task<IReadOnlyList<TaskDto>> RenameCurrentLifeAsync(List<TaskDto> tasks, IReadOnlyList<DatacenterRecord> endpoints, CancellationToken ct)
    {
        if (!tasks.Any(GuestTaskHistory.IsSuccessfulDestroy))
            return tasks;
        var names = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal);
        foreach (var dc in endpoints.Where(e => tasks.Any(t => t.DatacenterId == e.Id && GuestTaskHistory.IsSuccessfulDestroy(t))))
            names[dc.Id] = await NamesAsync(dc, ct);
        return GuestTaskHistory.RenameCurrentLife(tasks,
            t => names.TryGetValue(t.DatacenterId, out var byId) ? GuestTaskHistory.NameIn(t, byId) : null);
    }

    public async Task<TaskPageDto> GetGuestPageAsync(string datacenterId, int vmId, TaskCursor? older, CancellationToken ct)
    {
        // Live: current node and cluster, already reduced to the current VM (VMID reused), author and job taken over.
        var live = await guests.GetGuestTasksAsync(datacenterId, vmId, ct);
        var datacenter = await GetDatacenterAsync(datacenterId, ct);
        // Since the last "Deletion" of this VMID (that of a former VM), all nodes together (before a migration): archive,
        // live cluster list and log, the archive keeping it with a delay.
        var cluster = await RawClusterTasksAsync(datacenter, ct);
        var journal = await auditLog.GetGuestLifeJournalAsync(datacenter.Id, vmId, (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmLifeEntries)), ct);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var after = GuestTaskHistory.LastDestroyAt([.. await DestroysAsync(datacenter, vmId, 1, ct), .. cluster.Where(t => t.Id == id).Select(t => ToDto(datacenter, t))],
            journal, vmId);
        var limit = GuestTasks;
        var archived = await ArchivedAsync(new TaskArchiveQuery([datacenter], older, limit + 1) { VmId = vmId, After = after }, ct);
        var current = after is { } cut ? [.. live.Where(t => t.StartedAt > cut)] : live;
        // Clone: its qmclone task (under the source's number) is the first of its life.
        if (older is null)
            current = [.. current, .. BirthTasks(datacenter, vmId, after, journal, cluster).Where(b => current.All(t => t.Upid != b.Upid))];
        // wilco actions without a Proxmox task (failed package update): the rows specific to "Its life", only with the
        // permission to read the log; on each slice, the cursor files them among the others (a row already read live wins).
        if (access.Scope(Capabilities.AuditRead).CoversDatacenter(datacenterId))
            current = [.. current, .. GuestLifeStoryRules.WilcoOnlyTasks(vmId, datacenter.Id, datacenter.Name, [.. current, .. archived], journal, after)];
        var page = TaskArchiveRules.Page(current, archived, older, limit);
        return page with { Tasks = await FinishOneAsync(page.Tasks, ct) };
    }

    public async Task<TaskPageDto> GetGoneGuestPageAsync(string datacenterId, int vmId, TaskCursor? older, CancellationToken ct)
    {
        var datacenter = await GetDatacenterAsync(datacenterId, ct);
        // Deleted recently: its last tasks still read live (not yet kept by the archive).
        var live = await ClusterTasksAsync(datacenter, vmId, ct);

        var life = GuestTaskHistory.LastLife([.. live, .. await DestroysAsync(datacenter, vmId, 2, ct)]);
        var limit = GuestTasks;
        var archived = await ArchivedAsync(new TaskArchiveQuery([datacenter], older, limit + 1) { VmId = vmId, After = life.After, UpTo = life.UpTo }, ct);
        var page = TaskArchiveRules.Page(live.Where(t => GuestTaskHistory.InLife(t, life)), archived, older, limit);
        return page with { Tasks = await FinishOneAsync(page.Tasks, ct) };
    }

    public async Task<GuestLifeStoryDto> GetGuestLifeAsync(string datacenterId, int vmId, bool gone, CancellationToken ct)
    {
        var withJournal = access.Scope(Capabilities.AuditRead).CoversDatacenter(datacenterId);
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(InterfaceSettings.VmLifeCacheSeconds)));
        var key = GuestLifeKey(datacenterId, vmId, gone, withJournal, access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId), access.Current?.PrincipalId);
        if (keep > TimeSpan.Zero && cache is not null && cache.TryGetValue(key, out GuestLife? kept) && kept is not null)
            return await NamedAsync(kept);
        var limit = (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmLifeEntries));
        var datacenter = await GetDatacenterAsync(datacenterId, ct);
        IReadOnlyList<TaskDto> live;
        DateTimeOffset? created = null;
        TaskArchiveQuery query;
        var destroys = await DestroysAsync(datacenter, vmId, 2, ct);
        if (gone)
        {
            // The VM no longer exists: its last tasks live (cluster index, one read), the archive bounded to its last life.
            live = await ClusterTasksAsync(datacenter, vmId, ct);
            var life = GuestTaskHistory.LastLife([.. live, .. destroys]);
            query = new TaskArchiveQuery([datacenter], null, limit) { VmId = vmId, After = life.After, UpTo = life.UpTo };
        }
        else
        {
            live = await guests.GetGuestTasksAsync(datacenterId, vmId, ct);
            created = (await guests.GetCreationAsync(datacenterId, vmId, ct)).Latest;
            query = new TaskArchiveQuery([datacenter], null, limit) { VmId = vmId, After = destroys is [var last, ..] ? last.StartedAt.AddSeconds(-1) : null };
        }

        var tasks = await FinishOneAsync([.. live.Concat(await ArchivedAsync(query, ct)).Concat(destroys).DistinctBy(t => t.Upid)], ct);
        var journal = withJournal ? await auditLog.GetGuestLifeJournalAsync(datacenterId, vmId, limit, ct) : [];
        // Running: after the last deletion of the number; deleted: cut by Merge.
        var births = await FinishOneAsync(await BirthTasksAsync(datacenter, vmId, !gone && destroys is [var lastDestroy, ..] ? lastDestroy.StartedAt : null, ct), ct);
        var story = GuestLifeStoryRules.Merge(vmId, tasks, journal, created, gone, births);
        // Kept without the names of the clone sources: they depend on what each caller sees, named on each call.
        var told = new GuestLife(story, journal);
        if (keep > TimeSpan.Zero && cache is not null)
            cache.Set(key, told, keep);
        return await NamedAsync(told);

        async Task<GuestLifeStoryDto> NamedAsync(GuestLife unnamed)
        {
            if (unnamed.Story.Entries.All(e => e.Source is null))
                return unnamed.Story;
            var record = await GetDatacenterAsync(datacenterId, ct);
            var read = access.Scope(Capabilities.Infrastructure);
            if (read.CoversDatacenter(datacenterId))
                return GuestLifeStoryRules.NameSources(unnamed.Story, unnamed.Journal, await GuestNamesAsync(record, null, ct));
            // Limited account: only their VMs and templates are named; a source from elsewhere disappears (neither name nor number).
            var mine = await GuestNamesAsync(record, read, ct);
            var story = GuestLifeStoryRules.HideForeignSources(unnamed.Story, id => mine.ContainsKey(id.ToString(CultureInfo.InvariantCulture)));
            return GuestLifeStoryRules.NameSources(story, [], mine);
        }
    }

    /// <summary>
    ///     Cache key of "Its life": the masked text depends on what the caller reads (other nodes, VMs of others) and on what they launched; only
    ///     a caller who reads the whole datacenter shares an entry, the others keep their own.
    /// </summary>
    internal static (string, string, int, bool, bool, string) GuestLifeKey(string datacenterId, int vmId, bool gone, bool withJournal, bool readsWholeDatacenter, string? principalId) =>
        ("guest-life", datacenterId, vmId, gone, withJournal, readsWholeDatacenter ? "" : principalId ?? "?");

    /// <summary>"Its life" kept in cache: the history and the log read, without the names that depend on the caller.</summary>
    private sealed record GuestLife(GuestLifeStoryDto Story, IReadOnlyList<AuditEntryDto> Journal);

    // Number → name of the datacenter's VMs (cached inventory), to name the source of a clone; empty if the inventory does not answer.
    // With a scope: only the VMs and templates it covers.
    private async Task<IReadOnlyDictionary<string, string>> GuestNamesAsync(DatacenterRecord datacenter, AccessScope? read, CancellationToken ct)
    {
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct))
                .Where(g => read is null || read.CoversGuest(g.DatacenterId, g.VmId, g.Pool) || read.CoversTemplate(g.DatacenterId, g.VmId, g.Pool))
                .DistinctBy(g => g.VmId)
                .ToDictionary(g => g.VmId.ToString(CultureInfo.InvariantCulture), g => g.Name, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or ApiException)
        {
            logger.LogInformation("Inventaire de {Datacenter} illisible pour « Sa vie » : {Message}", datacenter.Name, ex.Message);
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Live list of the cluster tasks (recent); empty if Proxmox does not answer.</summary>
    private async Task<IReadOnlyList<PveTaskListItem>> RawClusterTasksAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return [.. (await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct)).Where(t => t.Upid is not null)];
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Tâches de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return [];
        }
    }

    /// <summary>Birth by clone of the current VM (log), after <paramref name="after" />; the cluster list is only read if there is one.</summary>
    private async Task<IReadOnlyList<TaskDto>> BirthTasksAsync(DatacenterRecord datacenter, int vmId, DateTimeOffset? after, CancellationToken ct)
    {
        var journal = await auditLog.GetGuestLifeJournalAsync(datacenter.Id, vmId, (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmLifeEntries)), ct);
        return GuestLifeStoryRules.CloneBirths(vmId, journal, after).Count == 0 ? [] : BirthTasks(datacenter, vmId, after, journal, await RawClusterTasksAsync(datacenter, ct));
    }

    /// <summary>
    ///     qmclone tasks that gave birth to VM number <paramref name="vmId" /> after <paramref name="after" /> (wilco log, UPID only:
    ///     without the permission to read the log): read in the cluster index, otherwise derived from the UPID with the outcome kept by the log.
    /// </summary>
    private static IReadOnlyList<TaskDto> BirthTasks(DatacenterRecord datacenter, int vmId, DateTimeOffset? after, IReadOnlyList<AuditEntryDto> journal,
        IReadOnlyList<PveTaskListItem> cluster)
    {
        var rows = GuestLifeStoryRules.CloneBirths(vmId, journal, after);
        if (rows.Count == 0)
            return [];
        var upids = rows.Select(r => r.Upid!).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<TaskDto> indexed = [.. cluster.Where(t => upids.Contains(t.Upid!)).Select(t => ToDto(datacenter, t))];

        var births = new List<TaskDto>();
        foreach (var row in rows)
        {
            if (indexed.FirstOrDefault(t => t.Upid == row.Upid) is { } task)
                births.Add(task);
            else if (TaskLinks.FromUpid(datacenter.Id, datacenter.Name, row.Upid) is { } fromUpid)
                births.Add(fromUpid with { State = row.TaskStatus is null ? TaskState.Running : row.Success ? TaskState.Ok : TaskState.Error, ExitStatus = row.TaskStatus });
        }

        return births;
    }

    /// <summary>Tasks of a number in the cluster index (one read); unreadable: none.</summary>
    private async Task<IReadOnlyList<TaskDto>> ClusterTasksAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        try
        {
            return [.. (await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct))
                .Where(t => t.Upid is not null && t.Id == id).Select(t => ToDto(datacenter, t))];
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Tâches de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return [];
        }
    }

    /// <summary>Archive unreadable (database unavailable): only the tasks read live, as before the archive.</summary>
    private async Task<IReadOnlyList<TaskDto>> ArchivedAsync(TaskArchiveQuery query, CancellationToken ct)
    {
        try
        {
            return await archive.PageAsync(query, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Archive des tâches illisible : tâches lues en direct seulement");
            return [];
        }
    }

    private async Task<IReadOnlyList<TaskDto>> DestroysAsync(DatacenterRecord datacenter, int vmId, int count, CancellationToken ct)
    {
        try
        {
            return await archive.DestroysAsync(datacenter, vmId, count, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Archive des tâches illisible : suppressions de {VmId} inconnues", vmId);
            return [];
        }
    }

    /// <summary>Tasks of a VM: author and number of the tasks launched here (followed or according to the audit), link to the job they are a step of.</summary>
    private async Task<IReadOnlyList<TaskDto>> FinishOneAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        var tracked = tracker.GetRecent().GroupBy(t => (t.DatacenterId, t.Upid)).ToDictionary(g => g.Key, g => g.First());
        tasks = [.. tasks.Select(t => tracked.TryGetValue((t.DatacenterId, t.Upid), out var ours) ? TaskDisplay.Merge(t, ours) : t)];
        var launched = await WithLaunchesAsync(tasks, tracked.Values.GroupBy(t => t.Upid, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal), ct);
        return await scope.ScrubAsync(await jobs.LinkTasksAsync([.. launched], ct), ct);
    }

    /// <summary>Tasks read live (cluster/tasks of each datacenter, PBS read entirely) and the access points whose archive is read.</summary>
    private async Task<(IReadOnlyList<TaskDto> Live, IReadOnlyList<DatacenterRecord> Endpoints)> ReadLiveAsync(string? datacenterId, CancellationToken ct)
    {
        // Scope: datacenters where the caller sees something, then tasks of what they see (final filter).
        var read = access.Scope(Capabilities.Infrastructure);
        // PBS servers (read entirely only): all their tasks, or those of a single one.
        var servers = access.Scope(Capabilities.Pbs).IsEverything
            ? (await pbsServers.GetAllAsync(ct)).Where(s => string.IsNullOrEmpty(datacenterId) || s.Id == datacenterId).ToList()
            : [];
        if (servers.Count > 0 && !string.IsNullOrEmpty(datacenterId))
            return (await PbsTasksAsync(servers, ct), servers);
        var datacenters = string.IsNullOrEmpty(datacenterId)
            ? (await repository.GetAllAsync(ct)).Where(dc => read.TouchesDatacenter(dc.Id)).ToList()
            : [read.TouchesDatacenter(datacenterId)
                ? await GetDatacenterAsync(datacenterId, ct)
                : throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId))];
        // All datacenters: a datacenter not read in time ("Wait for a datacenter before calling it slow") gives none, the others
        // without waiting for it; a single one: the timeout of a call.
        var limit = datacenters.Count > 1 ? SlowReads.Limit(settings) : Timeout.InfiniteTimeSpan;
        var perDatacenter = await Task.WhenAll(datacenters.Select(async dc =>
        {
            try
            {
                var (read, tasks) = await SlowReads.WithinAsync(async token =>
                {
                    var list = await clients.CreateReader(dc).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: token);
                    var names = await NamesAsync(dc, token);
                    // VMID reused: the tasks of the VM deleted before do not take the name of the new one.
                    // HA migration: the request lasts until the end of the real migration ("Succeeded in 3 s" for ~18 s).
                    return HaMigrationTaskRules.Fold(GuestTaskHistory.NameCurrentGuests(list.Where(t => t.Upid is not null).Select(t => ToDto(dc, t)),
                        t => GuestTaskHistory.VmId(t) is { } id
                            ? names.TryGetValue(id, out var name) ? name : inventory.KnownGuestName(dc.Id, id)
                            : null));
                }, limit, time, keepReading: false, ct);
                if (!read)
                    logger.LogInformation("Taches de {Datacenter} non lues : {Message}", dc.Name, SlowReads.Message(dc, limit));
                return read ? tasks! : [];
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogInformation("Taches de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
                return [];
            }
        }));

        var all = perDatacenter.SelectMany(t => t).Concat(await PbsTasksAsync(servers, ct)).ToList();
        // Task followed here that Proxmox does not return (or not yet): kept, the Tasks page shows it from its launch.
        return (TaskArchiveRules.WithTracked(all, tracker.GetRecent(), datacenters.Select(dc => dc.Id)), [.. datacenters, .. servers]);
    }

    /// <summary>Tasks of the PBS servers (nodes/localhost/tasks); an unreadable server gives none.</summary>
    private async Task<IReadOnlyList<TaskDto>> PbsTasksAsync(IReadOnlyList<DatacenterRecord> servers, CancellationToken ct)
    {
        var perServer = await Task.WhenAll(servers.Select(async server =>
        {
            try
            {
                return await pbs.GetTasksAsync(server.Id, ct);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Tâches du PBS {Server} illisibles : {Message}", server.Name, ex.Message);
                return [];
            }
        }));
        return [.. perServer.SelectMany(t => t)];
    }

    /// <summary>Tasks launched by wilco but no longer followed: the person who launched them (not "wilco@pve"), their number and their target.</summary>
    private async Task<IReadOnlyList<TaskDto>> WithLaunchesAsync(IReadOnlyList<TaskDto> tasks, IReadOnlyDictionary<string, TaskDto> tracked, CancellationToken ct)
    {
        var missing = tasks.Where(t => !tracked.ContainsKey(t.Upid) && t.RequestedBy is null).Select(t => t.Upid).ToList();
        if (missing.Count == 0)
            return tasks;
        IReadOnlyDictionary<string, AuditEntryDto> launches;
        try
        {
            launches = await auditLog.FindLaunchesByUpidsAsync(missing, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Auteurs des tâches non relus dans l'audit");
            return tasks;
        }

        return
        [
            .. tasks.Select(t => launches.TryGetValue(t.Upid, out var e)
                ? t with
                {
                    RequestedBy = e.UserEmail, RequestedById = e.UserId, OperationNumber = t.OperationNumber ?? e.OperationNumber,
                    TargetName = t.TargetName ?? (string.IsNullOrEmpty(e.EntityName) ? null : e.EntityName)
                }
                : t)
        ];
    }

    /// <summary>Tracked tasks merged, then filtered by the person's scope.</summary>
    private async Task<IReadOnlyList<TaskDto>> VisibleAsync(IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        // The tasks launched here carry the author and a label: they take precedence over Proxmox's raw row.
        var tracked = tracker.GetRecent().ToDictionary(t => t.Upid, StringComparer.Ordinal);
        // wilco task no longer followed (API restart): author, number and name taken from the audit entry that launched it.
        tasks = await WithLaunchesAsync(tasks, tracked, ct);
        // Merge before the filter: the person who launched the task (known to the tracking only) keeps it, even out of their scope.
        return await scope.FilterTasksAsync([.. tasks.Select(t => tracked.TryGetValue(t.Upid, out var ours) ? TaskDisplay.Merge(t, ours) : t)], ct);
    }

    private async Task<IReadOnlyList<TaskDto>> LinkAsync(IReadOnlyList<TaskDto> visible, CancellationToken ct)
    {
        // Running tasks all kept, outside the limit (those launched early dropped off the list when the recent ones filled it).
        var recent = TaskDisplay.Keep(visible, MaxTasks).ToList();
        // Task that is a step of a job: link to the operation page.
        // After the link to the job (environment title), texts masked, another's job unlinked.
        return await scope.ScrubAsync(await jobs.LinkTasksAsync(recent, ct), ct);
    }

    public async Task<TaskLogDto> GetLogAsync(string datacenterId, string upid, CancellationToken ct)
    {
        var datacenter = await GetEndpointAsync(datacenterId, ct);
        // Task launched by the caller (still followed): they read its log, even out of their infrastructure scope (Lab).
        var mine = tracker.GetRecent().Any(t => t.Upid == upid && t.DatacenterId == datacenter.Id && scope.IsCallers(t.RequestedById));
        if (!mine)
            await scope.EnsureTaskAsync(Capabilities.Infrastructure, datacenter, upid, ct);
        var reader = clients.CreateReader(datacenter);
        var log = await ReadLogAsync(reader, upid, ct);
        log = Upid.TryParse(upid, out var request) && GuestSheetRules.IsHaRequest(request.Type)
            ? await WithHaMigrationAsync(reader, request, log, ct)
            : log;
        // Log of another's task, without node, address or VM out of their scope (API and MCP get_task_log).
        return mine ? log : NodeMemberRules.LogText(log, await scope.TextMaskAsync(datacenter.Id, ct));
    }

    /// <summary>Log and state of a task, read on its node (lines at most: "Lines read from a task log" parameter).</summary>
    private async Task<TaskLogDto> ReadLogAsync(ProxmoxClient reader, string upid, CancellationToken ct)
    {
        var node = reader.Connection.TaskNode(NodeOf(upid));
        var escaped = Uri.EscapeDataString(upid);
        var limit = settings.GetInteger(TasksSettings.LogMaxLines).ToString(CultureInfo.InvariantCulture);
        var logTask = reader.GetAsync<List<PveTaskLogLine>>($"nodes/{node}/tasks/{escaped}/log",
            new Dictionary<string, string?> { ["start"] = "0", ["limit"] = limit }, ct);
        var statusTask = reader.GetAsync<PveTaskStatus>($"nodes/{node}/tasks/{escaped}/status", ct: ct);
        try
        {
            await System.Threading.Tasks.Task.WhenAll(logTask, statusTask);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus is not null && ProxmoxErrorParser.IsMissingTask(ex.Message))
        {
            // Task that Proxmox no longer knows (old link, log erased): "Task not found" rather than the raw error.
            throw TaskNotFound();
        }

        var status = await statusTask;
        // Proxmox sometimes answers without error, with "unable to open file" as status: same case.
        if (ProxmoxErrorParser.IsMissingTask(status.ExitStatus))
            throw TaskNotFound();

        return new TaskLogDto
        {
            Lines = (await logTask).OrderBy(l => l.N).Select(l => l.T ?? "").ToList(),
            State = TaskStateMapper.From(status.Status, status.ExitStatus, Upid.TryParse(upid, out var parsedUpid) ? parsedUpid.Type : null),
            ExitStatus = status.ExitStatus
        };
    }

    /// <summary>
    ///     Successful HA migration request: the log of the real migration (qmigrate / vzmigrate then launched by the HA manager
    ///     on the same node) is chained to that of the request, and the displayed state is its own. A failed read of the task list or of the
    ///     log does no harm: the request's log stays displayed (<see cref="HaMigrationJournal" />).
    /// </summary>
    private async Task<TaskLogDto> WithHaMigrationAsync(ProxmoxClient reader, Upid request, TaskLogDto requestLog, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var wait = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(TasksSettings.HaJournalWaitMinutes)));
        if (HaMigrationJournal.Phase(request, requestLog.State, null, now, wait) == HaJournalPhase.NotApplicable)
            return requestLog;
        PveTaskListItem? migration = null;
        TaskLogDto? migrationLog = null;
        try
        {
            var node = reader.Connection.TaskNode(request.Node);
            // source=all: without it, Proxmox only lists finished tasks, not the running migration.
            var tasks = await reader.GetAsync<List<PveTaskListItem>>($"nodes/{node}/tasks", new Dictionary<string, string?>
            {
                ["vmid"] = request.Id, ["source"] = "all", ["limit"] = "100",
                ["since"] = request.StartTime.AddSeconds(-5).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            }, ct);
            var window = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(TasksSettings.HaMigrationTimeoutMinutes)));
            migration = HaMigrationJournal.FindMigration(request, tasks, window);
            if (migration?.Upid is { } found)
                migrationLog = await ReadLogAsync(reader, found, ct);
        }
        catch (Exception ex) when (ex is ApiException or ProxmoxApiException or HttpRequestException)
        {
            logger.LogDebug("Journal HA de {Vm} : migration illisible ({Message})", request.Id, ex.Message);
            return requestLog;
        }

        var phase = HaMigrationJournal.Phase(request, requestLog.State, migrationLog is null ? null : migration, now, wait);
        return requestLog with
        {
            Lines = HaMigrationJournal.Compose(requestLog.Lines, phase, migrationLog?.Lines, wait),
            State = HaMigrationJournal.State(phase, requestLog.State, migrationLog?.State),
            ExitStatus = phase == HaJournalPhase.Followed && migrationLog is not null ? migrationLog.ExitStatus : requestLog.ExitStatus
        };
    }

    public async Task<TaskDto> FollowAsync(string datacenterId, string upid, AppUser user, CancellationToken ct)
    {
        var datacenter = await GetEndpointAsync(datacenterId, ct);
        // Already followed (launched here or already added): the existing row is returned, without duplicate, but only to those who can read it.
        var known = tracker.GetRecent().FirstOrDefault(t => t.Upid == upid && t.DatacenterId == datacenter.Id && t.State == TaskState.Running);
        if (known is not null && scope.IsCallers(known.RequestedById))
            return known;
        // Same scope as the log: one only follows what one can read.
        await scope.EnsureTaskAsync(Capabilities.Infrastructure, datacenter, upid, ct);
        if (known is not null)
            return known;
        var node = ProxmoxConnection.From(datacenter).TaskNode(NodeOf(upid));
        if (await IsFinishedAsync(datacenter, node, upid, ct))
            throw ApiException.InvalidState(Messages.Error_Task_AlreadyFinished);
        // No description: the row carries the label of the task type, as in the list.
        return await tracker.TrackAsync(datacenter, upid, "", user);
    }

    public async Task<OperationResult> StopAsync(string datacenterId, string upid, AppUser user, CancellationToken ct)
    {
        var datacenter = await GetEndpointAsync(datacenterId, ct);
        var node = ProxmoxConnection.From(datacenter).TaskNode(NodeOf(upid));
        // Code of the task's object (VM, container, host, PBS), read in the UPID.
        var parsed = Upid.TryParse(upid, out var task) ? task : null;
        var code = OperationCodes.ForStopTask(parsed?.Type, parsed?.Id, datacenter.Kind, await IsContainerBackupAsync(datacenter, parsed, ct));
        try
        {
            // "Stop" function on the VM the task targets (or on the whole datacenter): a refusal is traced as a failure.
            await scope.EnsureTaskAsync(Capabilities.TasksStop, datacenter, upid, ct);
            // Task already finished: Proxmox accepts the stop without doing anything, the person must know it ("already finished", not "done").
            if (await IsFinishedAsync(datacenter, node, upid, ct))
                throw ApiException.InvalidState(Messages.Error_Task_AlreadyFinished);
            await clients.CreateWriter(datacenter, user).DeleteAsync($"nodes/{node}/tasks/{Uri.EscapeDataString(upid)}", ct: ct);
            var number = await audit.LogAsync(user, AuditActions.StopTask, AuditEntityTypes.Task, upid, new AuditContext { Datacenter = datacenter, Code = code });
            return new OperationResult { Upid = upid, OperationNumber = string.IsNullOrEmpty(number) ? null : number };
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StopTask, AuditEntityTypes.Task, upid,
                new AuditContext { Datacenter = datacenter, Success = false, Details = ex.Message, Code = code });
            throw;
        }
    }

    // A backup (vzdump) targets a VM or a container: the inventory says which, so that the audit carries the right code.
    private async Task<bool> IsContainerBackupAsync(DatacenterRecord datacenter, Upid? parsed, CancellationToken ct)
    {
        if (datacenter.Kind != EndpointKind.Pve || parsed is not { Type: "vzdump", Id: { } id } || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return false;
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct)).Any(g => g.VmId == vmId && g.Type == GuestType.Lxc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation("Inventaire de {Datacenter} illisible pour l'arrêt d'une sauvegarde : {Message}", datacenter.Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Task finished according to its status on the node; unknown to Proxmox: "Task not found"; status unreadable for another
    ///     reason: the stop is attempted anyway.
    /// </summary>
    private async Task<bool> IsFinishedAsync(DatacenterRecord datacenter, string node, string upid, CancellationToken ct)
    {
        try
        {
            var status = await clients.CreateReader(datacenter).GetAsync<PveTaskStatus>($"nodes/{node}/tasks/{Uri.EscapeDataString(upid)}/status", ct: ct);
            if (ProxmoxErrorParser.IsMissingTask(status.ExitStatus))
                throw TaskNotFound();
            return status.Status is not null && status.Status != "running";
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus is not null && ProxmoxErrorParser.IsMissingTask(ex.Message))
        {
            throw TaskNotFound();
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug(ex, "Statut de la tâche {Upid} illisible : arrêt tenté", upid);
            return false;
        }
    }

    /// <summary>Names of the datacenter's VMs (target of the tasks); inventory unreadable: no name, the numbers remain.</summary>
    private async Task<IReadOnlyDictionary<int, string>> NamesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            using var unrestricted = access.Unrestricted();
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Tâches de {Datacenter} : noms des VM illisibles ({Message})", datacenter.Name, ex.Message);
            return new Dictionary<int, string>();
        }
    }

    internal static TaskDto ToDto(DatacenterRecord datacenter, PveTaskListItem item)
    {
        var parsed = Upid.TryParse(item.Upid, out var upid) ? upid : null;
        var state = TaskStateMapper.FromListStatus(item.Status, item.EndTime, item.Type ?? parsed?.Type);
        var running = state == TaskState.Running;
        return new TaskDto
        {
            Upid = item.Upid!,
            DatacenterId = datacenter.Id,
            DatacenterName = datacenter.Name,
            EndpointKind = datacenter.Kind,
            Node = item.Node ?? parsed?.Node ?? "",
            Type = item.Type ?? parsed?.Type ?? "",
            TargetId = string.IsNullOrEmpty(item.Id) ? parsed?.Id : item.Id,
            ProxmoxUser = item.User ?? parsed?.User ?? "",
            ByApplication = string.Equals(item.User ?? parsed?.User, datacenter.TokenId, StringComparison.OrdinalIgnoreCase),
            StartedAt = item.StartTime is { } start ? DateTimeOffset.FromUnixTimeSeconds(start) : parsed?.StartTime ?? DateTimeOffset.MinValue,
            // Running task read on a node: Proxmox puts "RUNNING" and the current time as its end, neither is an end.
            EndedAt = !running && item.EndTime is > 0 ? DateTimeOffset.FromUnixTimeSeconds(item.EndTime.Value) : null,
            State = state,
            ExitStatus = running || string.IsNullOrEmpty(item.Status) ? null : item.Status
        };
    }

    /// <summary>Node carried by the UPID; validated, since it goes into the path of the Proxmox request.</summary>
    private static ApiException TaskNotFound() => new(ApiErrorCodes.TaskNotFound, Messages.Error_Task_NotFound, StatusCodes.Status404NotFound);

    private static string NodeOf(string upid) =>
        Upid.TryParse(upid, out var parsed) && ProxmoxValidator.NodeName(parsed.Node) is null
            ? parsed.Node
            : throw ApiException.Validation(F(Messages.Error_Task_InvalidUpid, upid));

    private async Task<DatacenterRecord> GetEndpointAsync(string id, CancellationToken ct) =>
        await resolver.FindAsync(id, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, id));

    private async Task<DatacenterRecord> GetDatacenterAsync(string datacenterId, CancellationToken ct) =>
        await repository.GetAsync(datacenterId, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));
}
