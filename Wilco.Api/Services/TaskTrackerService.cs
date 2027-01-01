using System.Collections.Concurrent;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Migration of a VM under HA: the followed task (hamigrate) is only a request passed to the HA manager. The tracking continues
///     until the VM runs on the target node (qmigrate / vzmigrate task launched by HA, HA state, node of the VM), or
///     until a refusal, an error, or one hour (<see cref="HaMigrationRules" />).
/// </summary>
public sealed record HaMigrationFollowUp(int VmId, string Sid, string SourceNode, string TargetNode);

/// <summary>Wait for the node of a followed task: node silent since <paramref name="Since" />, read again at <paramref name="NextCheckAt" />, until <paramref name="Deadline" />.</summary>
public sealed record TaskNodeWait(string Node, DateTimeOffset Since, DateTimeOffset MeasuredAt, DateTimeOffset NextCheckAt, DateTimeOffset Deadline);

public interface ITaskTracker
{
    /// <summary>Opens a bulk action without a job (<see cref="OperationScope.Bulk" />): its row stays running while its tasks are being launched.</summary>
    void BeginBulk(string bulkId);

    /// <summary>
    ///     Closes the launch of a bulk action: its tasks are broadcast again (no longer "open"), and a single signal goes to the bell. No
    ///     effect for an unknown or already closed action.
    /// </summary>
    Task EndBulkAsync(string bulkId);

    /// <summary>
    ///     Follows a task launched from the application until its end (state pushed by SignalR); with <paramref name="followUp" />, until
    ///     the real end of the migration requested from HA. Operation number: <paramref name="operationNumber" />, otherwise that of the running
    ///     job, otherwise that of the audit entry that carries the UPID (read again on the first tracking round).
    ///     Name of the target: <paramref name="targetName" /> (the bell says "Start web-01" even if the inventory no longer reads it).
    /// </summary>
    Task<TaskDto> TrackAsync(DatacenterRecord datacenter, string upid, string description, AppUser user, HaMigrationFollowUp? followUp = null,
        string? operationNumber = null, string? targetName = null);

    /// <summary>
    ///     Second read of the inventory, a few seconds later, for a write without a Proxmox task (config, resize):
    ///     Proxmox takes a little time to show the new value, the immediate read still gives the old one.
    /// </summary>
    void RefreshInventoryLater(string datacenterId);

    /// <summary>Followed tasks (running and recently finished), most recent first.</summary>
    IReadOnlyList<TaskDto> GetRecent();

    /// <summary>
    ///     Waits for the end of a followed task (tools chain their steps on the real end of the tasks). Task neither followed nor in
    ///     the history (never followed, or forgotten since): <see cref="Wilco.Api.Exceptions.ApiException" /> right away, no more endless wait.
    /// </summary>
    Task<TaskDto> WaitAsync(string upid, CancellationToken ct);

    /// <summary>
    ///     Last lines of the Proxmox log of a followed task (running or finished), to keep them in the output of a job step;
    ///     empty if the task is not followed or its log unreadable (never a failure: the log is a bonus).
    /// </summary>
    Task<IReadOnlyList<string>> ReadLogTailAsync(string upid, int maxLines, CancellationToken ct);

    /// <summary>
    ///     Attaches a followed task to the job it is a step of (the task banner files it under this job, with the link to the
    ///     operation page) and broadcasts it again. No effect for a task that is not (or no longer) followed. Migration requested from HA:
    ///     <paramref name="onProgressTask" /> receives once the UPID of the real migration (its log carries the progress).
    /// </summary>
    Task AttachJobAsync(string upid, string jobId, string jobTitle, Func<string, Task>? onProgressTask = null);

    /// <summary>
    ///     Wait for the node of a followed task (silent node): <paramref name="onWait" /> receives the wait on each reread
    ///     (right away if it has already started), null when the node is back. No effect for a task that is not (or no longer) followed.
    /// </summary>
    Task WatchNodeAsync(string upid, Func<TaskNodeWait?, Task> onWait);

    /// <summary>
    ///     Bar of a step that is not a Proxmox task (package update run in the VM): a banner entry, running
    ///     (indeterminate progress), filed under job <paramref name="jobId" /> if there is one. Returns its local identifier ("LOCAL:..."),
    ///     to be closed by <see cref="EndLocalAsync" />. Never queried from Proxmox.
    /// </summary>
    Task<string> BeginLocalAsync(DatacenterRecord datacenter, string description, AppUser user, string? jobId = null, string? jobTitle = null,
        string? targetId = null);

    /// <summary>
    ///     Progress of the bar opened by <see cref="BeginLocalAsync" /> (packages done over the announced total): broadcast at most once per
    ///     log refresh interval, and only if it changed. No effect for a closed or unknown bar.
    /// </summary>
    Task ReportLocalAsync(string localId, int done, int? total);

    /// <summary>Closes the bar opened by <see cref="BeginLocalAsync" />: green end, warning or red failure.</summary>
    Task EndLocalAsync(string localId, TaskState state, string? exitStatus = null);
}

/// <summary>
///     Tracking of the Proxmox tasks (UPID): queries /nodes/{noeud}/tasks/{upid}/status at regular intervals,
///     broadcasts each change, carries the outcome into the audit and invalidates the datacenter's inventory.
/// </summary>
internal sealed class TaskTrackerService(
    IServiceScopeFactory scopes,
    IProxmoxClientFactory clients,
    IHubNotifier notifier,
    IInventoryService inventory,
    IAuditService audit,
    TimeProvider time,
    ISettingsService settings,
    ILogger<TaskTrackerService> logger,
    BackupListCache? backupLists = null) : BackgroundService, ITaskTracker
{
    private int MaxFinished => (int)Math.Max(1, settings.GetInteger(TasksSettings.TrackerFinished));

    /// <summary>Beyond this, the task is given up as failed, outcome unknown (errors other than a silent node: that one is waited for).</summary>
    private int MaxConsecutiveFailures => (int)Math.Max(1, settings.GetInteger(TasksSettings.TrackerMaxFailures));

    /// <summary>Maximum wait for a silent node: that of pending operations (locked VM).</summary>
    private TimeSpan NodeWaitMax => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(OperationsSettings.LockWaitMaxMinutes)));

    /// <summary>Reread of a task whose node is silent: that of pending operations.</summary>
    private TimeSpan NodeWaitPoll => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.LockWaitPollSeconds)));

    /// <summary>Tracking interval, read when the tracking starts ("restart required" parameter).</summary>
    private int PollMilliseconds => (int)Math.Max(100, settings.GetInteger(TasksSettings.PollMilliseconds));

    /// <summary>
    ///     What a followed task is known by. Its UPID alone is not enough: two PBS of the same name, copied from the same image and started together, number
    ///     their tasks alike.
    /// </summary>
    private readonly record struct TaskKey(string EndpointId, string Upid);

    // The local identifier of a bar is unique, and all that its owner gives back.
    private static TaskKey KeyOf(TaskDto task) => new(task.IsLocal ? "" : task.DatacenterId, task.Upid);

    private readonly ConcurrentDictionary<TaskKey, Tracked> _Running = new();
    private readonly ConcurrentQueue<TaskDto> _Finished = new();
    private readonly ConcurrentDictionary<TaskKey, Waiter> _Waiters = new();

    /// <summary>
    ///     Move of a task from "running" to the history, and read of this state by a wait: together, so that a wait never
    ///     sees a task between the two (neither running nor finished) and calls it unknown.
    /// </summary>
    private readonly Lock _Ending = new();

    /// <summary>Awaited end of a task: shared by its waits, forgotten when the last one leaves (cancelled) or at the end of the task.</summary>
    private sealed class Waiter
    {
        public TaskCompletionSource<TaskDto> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count { get; set; }
    }

    /// <summary>Bulk actions whose tasks are still being launched.</summary>
    private readonly ConcurrentDictionary<string, byte> _OpenBulks = new(StringComparer.Ordinal);

    public void BeginBulk(string bulkId) => _OpenBulks[bulkId] = 0;

    public async Task EndBulkAsync(string bulkId)
    {
        if (!_OpenBulks.TryRemove(bulkId, out _))
            return;
        foreach (var task in GetRecent().Where(t => t.BulkId == bulkId))
            await notifier.TaskUpdatedAsync(task);
        // End of the action: a single reread of the bell (its steps raise none).
        await notifier.NotificationsChangedAsync();
    }

    /// <summary>Followed task → job it is a step of (set by the job engine when it records the UPID).</summary>
    private readonly ConcurrentDictionary<TaskKey, (string Id, string Title)> _JobOf = new();

    /// <summary>Job step to notify of the wait for its task's node.</summary>
    private readonly ConcurrentDictionary<TaskKey, Func<TaskNodeWait?, Task>> _NodeWatchers = new();

    /// <summary>
    ///     The task that a caller means by this UPID, running or finished; null: not followed. Several servers gave it: the one of the job
    ///     <paramref name="jobId" />, otherwise one of no job, and the last followed among them.
    /// </summary>
    private TaskDto? Find(string upid, string? jobId)
    {
        lock (_Ending)
            return _Running.Values.Where(t => t.Task.Upid == upid).OrderByDescending(t => t.Order).Select(t => t.Task)
                .Concat(_Finished.Reverse().Where(t => t.Upid == upid)).Select(WithJob)
                .OrderBy(t => t.JobId is null ? 1 : t.JobId == jobId ? 0 : 2).FirstOrDefault();
    }

    public async Task<string> BeginLocalAsync(DatacenterRecord datacenter, string description, AppUser user, string? jobId = null, string? jobTitle = null,
        string? targetId = null)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(user);
        var id = TaskDto.LocalPrefix + Guid.NewGuid().ToString("N");
        var task = new TaskDto
        {
            Upid = id,
            DatacenterId = datacenter.Id,
            DatacenterName = datacenter.Name,
            EndpointKind = datacenter.Kind,
            Node = "",
            Type = "",
            TargetId = targetId,
            ProxmoxUser = "",
            RequestedBy = user.Email,
            RequestedById = user.Id,
            Description = description,
            StartedAt = time.GetUtcNow(),
            State = TaskState.Running,
            OperationNumber = string.IsNullOrEmpty(OperationScope.Current) ? null : OperationScope.Current,
            JobId = jobId,
            JobTitle = jobTitle
        };
        if (jobId is not null && jobTitle is not null)
            _JobOf[KeyOf(task)] = (jobId, jobTitle);
        _Running[KeyOf(task)] = new Tracked(datacenter.Id, task, null);
        await notifier.TaskUpdatedAsync(task);
        return id;
    }

    public async Task ReportLocalAsync(string localId, int done, int? total)
    {
        if (!_Running.TryGetValue(new TaskKey("", localId), out var tracked) || tracked.Finishing == 1)
            return;
        var now = time.GetUtcNow();
        var interval = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.LogRefreshSeconds)));
        var changed = tracked.Task.ProgressDone != done || tracked.Task.ProgressTotal != total;
        if (!PackageBarRules.ShouldPush(tracked.LastPushed, now, interval, changed))
            return;
        tracked.LastPushed = now;
        tracked.Task = tracked.Task with { ProgressDone = done, ProgressTotal = total };
        await notifier.TaskUpdatedAsync(tracked.Task);
    }

    public async Task EndLocalAsync(string localId, TaskState state, string? exitStatus = null)
    {
        if (!_Running.TryGetValue(new TaskKey("", localId), out var tracked) || Interlocked.Exchange(ref tracked.Finishing, 1) == 1)
            return;
        var finished = WithJob(tracked.Task with { State = state, ExitStatus = exitStatus, EndedAt = time.GetUtcNow() });
        if (!Ended(finished))
            return;
        if (_Waiters.TryRemove(KeyOf(finished), out var waiter))
            waiter.Done.TrySetResult(finished);
        await notifier.TaskUpdatedAsync(finished);
    }

    public async Task<TaskDto> TrackAsync(DatacenterRecord datacenter, string upid, string description, AppUser user, HaMigrationFollowUp? followUp = null,
        string? operationNumber = null, string? targetName = null)
    {
        var parsed = Upid.TryParse(upid, out var parsedUpid) ? parsedUpid : null;
        var task = new TaskDto
        {
            Upid = upid,
            DatacenterId = datacenter.Id,
            DatacenterName = datacenter.Name,
            EndpointKind = datacenter.Kind,
            Node = parsed?.Node ?? "",
            Type = parsed?.Type ?? "",
            TargetId = parsed?.Id,
            TargetName = string.IsNullOrEmpty(targetName) ? null : targetName,
            ProxmoxUser = parsed?.User ?? "",
            RequestedBy = user.Email,
            RequestedById = user.Id,
            Description = description,
            StartedAt = parsed?.StartTime ?? time.GetUtcNow(),
            State = TaskState.Running,
            OperationNumber = string.IsNullOrEmpty(operationNumber) ? OperationScope.Current : operationNumber
        };

        // Launched by a job step: attached from its first broadcast (PopRules: a step never shows on its own, even for an instant).
        if (OperationScope.Job is { } job)
        {
            task = task with { JobId = job.Id, JobTitle = job.Title };
            _JobOf[KeyOf(task)] = job;
        }

        // Part of a bulk action (shut down 12 VMs): attached from its first broadcast, like a job step.
        if (task.JobId is null && OperationScope.Bulk is { } bulk)
            task = task with { BulkId = bulk.Id, BulkTitle = bulk.Title, BulkSize = bulk.Size, BulkOpen = _OpenBulks.ContainsKey(bulk.Id) };

        _Running[KeyOf(task)] = new Tracked(datacenter.Id, task, followUp);
        await notifier.TaskUpdatedAsync(task);
        return task;
    }

    public Task<TaskDto> WaitAsync(string upid, CancellationToken ct)
    {
        Waiter waiter;
        TaskKey key;
        lock (_Ending)
        {
            var task = Find(upid, OperationScope.Job?.Id);
            key = task is null ? default : KeyOf(task);
            if (task is null || !_Running.ContainsKey(key))
            {
                // Already finished: the result from the history; unknown (never followed, or gone from the history): refusal right away,
                // no more wait kept in memory until the API stops.
                return task is not null
                    ? Task.FromResult(Outcome(task))
                    : Task.FromException<TaskDto>(ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Tasks_WaitUnknown, upid)));
            }

            waiter = _Waiters.GetOrAdd(key, _ => new Waiter());
            waiter.Count++;
        }

        if (!ct.CanBeCanceled)
            return waiter.Done.Task;
        // Wait that may leave before the end (cancelled, timeout): the last one to leave forgets the entry; the end, for its part, has already removed it.
        var wait = waiter.Done.Task.WaitAsync(ct);
        _ = wait.ContinueWith(_ =>
        {
            lock (_Ending)
                if (--waiter.Count == 0)
                    _Waiters.TryRemove(new KeyValuePair<TaskKey, Waiter>(key, waiter));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return wait;
    }

    /// <summary>
    ///     What a wait returns: a task stopped before its end is a failure for whoever goes on from there (the original of a cut copy is never
    ///     removed). The lists keep it as "Interrupted".
    /// </summary>
    private static TaskDto Outcome(TaskDto finished) =>
        finished.State == TaskState.Warning && !TaskExitRules.Succeeded(finished.State, finished.ExitStatus) ? finished with { State = TaskState.Error } : finished;

    /// <summary>
    ///     The task leaves "running" for the (bounded) history in a single action as seen by the waits; false if another end already took it out.
    /// </summary>
    private bool Ended(TaskDto finished)
    {
        lock (_Ending)
        {
            if (!_Running.TryRemove(KeyOf(finished), out _))
                return false;
            _Finished.Enqueue(finished);
            while (_Finished.Count > MaxFinished && _Finished.TryDequeue(out var old))
                _JobOf.TryRemove(KeyOf(old), out _);
            return true;
        }
    }

    /// <summary>Waits kept in memory (tests: none remains after the end of a task).</summary>
    internal int PendingWaiters => _Waiters.Count;

    public async Task<IReadOnlyList<string>> ReadLogTailAsync(string upid, int maxLines, CancellationToken ct)
    {
        try
        {
            var task = Find(upid, OperationScope.Job?.Id);
            if (task is null || task.IsLocal || maxLines < 1)
                return [];
            var reader = clients.CreateReader(await inventory.GetDatacenterAsync(task.DatacenterId, ct));
            var path = $"nodes/{reader.Connection.TaskNode(task.Node)}/tasks/{Uri.EscapeDataString(upid)}/log";
            // The end of the log, not its beginning: read by pages (set size) up to the last one, only the last lines kept.
            var page = (int)Math.Max(100, settings.GetInteger(TasksSettings.LogMaxLines));
            var tail = new Queue<string>();
            for (var start = 0; ; start += page)
            {
                var log = await reader.GetAsync<List<PveTaskLogLine>>(path, new Dictionary<string, string?>
                {
                    ["start"] = start.ToString(CultureInfo.InvariantCulture), ["limit"] = page.ToString(CultureInfo.InvariantCulture)
                }, ct: ct);
                foreach (var line in log.Where(l => l.N > start && !string.IsNullOrEmpty(l.T)))
                {
                    tail.Enqueue(line.T!);
                    if (tail.Count > maxLines)
                        tail.Dequeue();
                }

                if (log.Count < page)
                    break;
            }

            return [.. tail];
        }
        catch (Exception ex) when (ex is ProxmoxApiException or ApiException or HttpRequestException)
        {
            logger.LogDebug("Journal de {Upid} illisible : non gardé dans l'étape ({Message})", upid, ex.Message);
            return [];
        }
    }

    /// <remarks>
    ///     One row per task: the running one first, otherwise the most recent end. A task that finishes during the read (copied from "running",
    ///     then already in the finished ones) or followed again after its end was there twice: the task list (Tasks page,
    ///     list_tasks of the MCP server) failed with an unexpected error (duplicate key).
    /// </remarks>
    public IReadOnlyList<TaskDto> GetRecent() =>
        _Running.Values.Select(t => t.Task).Concat(_Finished.Reverse()).DistinctBy(KeyOf).Select(WithJob)
            .OrderByDescending(t => t.StartedAt).ToList();

    public async Task AttachJobAsync(string upid, string jobId, string jobTitle, Func<string, Task>? onProgressTask = null)
    {
        if (Find(upid, jobId) is not { } task)
            return;
        var key = KeyOf(task);
        _JobOf[key] = (jobId, jobTitle);
        if (_Running.TryGetValue(key, out var tracked))
        {
            tracked.Task = tracked.Task with { JobId = jobId, JobTitle = jobTitle };
            await notifier.TaskUpdatedAsync(tracked.Task);
            if (onProgressTask is null)
                return;
            // HA migration already found before the attachment: notified right away, otherwise when it is discovered (only once).
            string? found;
            lock (tracked.Gate)
            {
                tracked.OnMigrationFound = onProgressTask;
                found = tracked.MigrationUpid;
            }

            if (found is not null)
                await NotifyProgressTaskAsync(onProgressTask, found);
        }
        else if (_Finished.FirstOrDefault(t => KeyOf(t) == key) is { } done)
            await notifier.TaskUpdatedAsync(WithJob(done));
        else
            _JobOf.TryRemove(key, out _);
    }

    public async Task WatchNodeAsync(string upid, Func<TaskNodeWait?, Task> onWait)
    {
        if (Find(upid, OperationScope.Job?.Id) is not { } task || !_Running.TryGetValue(KeyOf(task), out var tracked))
            return;
        _NodeWatchers[KeyOf(task)] = onWait;
        // Wait started before registration: shown right away.
        if (tracked.NodeWait is { } wait)
            await NotifyNodeWaitAsync(tracked, wait);
    }

    /// <summary>Task with the job it is a step of, if known.</summary>
    private TaskDto WithJob(TaskDto task)
    {
        if (task.JobId is null && _JobOf.TryGetValue(KeyOf(task), out var job))
            task = task with { JobId = job.Id, JobTitle = job.Title };
        // Bulk action: "open" while its tasks are being launched (computed on each read, never stale).
        return task.BulkId is { } bulk && task.BulkOpen != _OpenBulks.ContainsKey(bulk) ? task with { BulkOpen = !task.BulkOpen } : task;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(PollMilliseconds), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (_Running.IsEmpty)
                continue;

            try
            {
                await PollAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Suivi des taches Proxmox en echec");
            }
        }
    }

    internal async Task PollAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IEndpointResolver>();
        var datacenters = (await resolver.AllAsync(ct)).ToDictionary(d => d.Id, StringComparer.Ordinal);
        await NumberAsync(scope.ServiceProvider, ct);

        await Parallel.ForEachAsync(_Running.Values.Where(t => !t.Task.IsLocal).ToList(), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (tracked, token) =>
            {
                if (!datacenters.TryGetValue(tracked.DatacenterId, out var datacenter))
                {
                    await FinishAsync(tracked, TaskState.Error, Messages.Tasks_FollowUpEndpointDeleted);
                    return;
                }

                await PollOneAsync(datacenter, tracked, token);
            });
    }

    /// <summary>
    ///     Followed tasks without an operation number (launched outside a job, number not passed): the number of the audit entry that carries their UPID,
    ///     read again on the first tracking rounds only (the entry may be written just after the launch). A read failure does not disturb the tracking.
    /// </summary>
    private async Task NumberAsync(IServiceProvider services, CancellationToken ct)
    {
        var missing = _Running.Values.Where(t => !t.Task.IsLocal && t.Task.OperationNumber is null && t.NumberLookups < MaxNumberLookups).ToList();
        if (missing.Count == 0 || services.GetService<IAuditRepository>() is not { } repository)
            return;
        try
        {
            var numbers = await repository.FindNumbersByUpidsAsync([.. missing.Select(t => t.Task.Upid)], ct);
            foreach (var tracked in missing)
            {
                tracked.NumberLookups++;
                if (!numbers.TryGetValue(tracked.Task.Upid, out var number))
                    continue;
                tracked.Task = tracked.Task with { OperationNumber = number };
                await notifier.TaskUpdatedAsync(WithJob(tracked.Task));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug("N° des tâches suivies illisible : {Message}", ex.Message);
        }
    }

    /// <summary>Tracking rounds where the number of a task is looked up in the audit, at most.</summary>
    private const int MaxNumberLookups = 3;

    private async Task PollOneAsync(DatacenterRecord datacenter, Tracked tracked, CancellationToken ct)
    {
        var upid = tracked.Task.Upid;
        // Silent node: read again at the pace of pending operations, not on every round.
        if (tracked.NodeWait is { } waiting && time.GetUtcNow() < waiting.NextCheckAt)
            return;
        // Bounded read (setting): a node that does not answer no longer holds up the whole round; the elapsed timeout counts as a read failure.
        var stop = ct;
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(stop);
        bounded.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.PollReadSeconds))));
        ct = bounded.Token;
        try
        {
            if (tracked.Following)
            {
                await FollowHaMigrationAsync(datacenter, tracked, ct);
                return;
            }

            var reader = clients.CreateReader(datacenter);
            var status = await reader
                .GetAsync<PveTaskStatus>($"nodes/{reader.Connection.TaskNode(tracked.Task.Node)}/tasks/{Uri.EscapeDataString(upid)}/status", ct: ct);
            tracked.Failures = 0;
            await NodeBackAsync(tracked);

            var state = TaskStateMapper.From(status.Status, status.ExitStatus);
            if (state == TaskState.Running)
                return;

            // Read again when its node is back, cut by its shutdown: its real outcome (failure), with "Retry the task".
            if (tracked.NodeWaited && TaskNodeWaitRules.DiedWithNode(state, status.ExitStatus))
            {
                await FinishAsync(tracked, TaskState.Error,
                    F(Messages.Tasks_DiedWithNode, tracked.Task.Node, status.ExitStatus), lost: true);
                return;
            }

            if (tracked.FollowUp is not null && TaskExitRules.Succeeded(state, status.ExitStatus))
            {
                // Request accepted by HA: the real migration is still to come, the tracking continues.
                tracked.Following = true;
                await DescribeAsync(tracked, Messages.N3_HaMigration_Requested);
                return;
            }

            var exitStatus = status.ExitStatus;
            // Deletion finished with warnings only for disks already absent: the VM is gone, successful outcome.
            if (state == TaskState.Warning && DestroyWarnings.IsDestroy(tracked.Task.Type)
                && await MissingDisksOnlyAsync(reader, tracked.Task, ct) is { } missing)
                (state, exitStatus) = (TaskState.Ok, DestroyWarnings.Summary(missing));
            // Failed migration: Proxmox's reason (last ERROR line of the log), not only "migration aborted".
            if (state == TaskState.Error && HaMigrationRules.IsMigrationTask(tracked.Task.Type))
                exitStatus = await MigrationReasonAsync(reader, tracked.Task.Node, tracked.Task.Upid, exitStatus, ct);
            await FinishAsync(tracked, state, exitStatus);
        }
        // Any error (not only from Proxmox: inventory, unexpected response) counts as a failure of this task alone: it does not break
        // the tracking of the others, and ends up given up beyond the threshold instead of being read again endlessly.
        catch (Exception ex) when (ex is not OperationCanceledException || !stop.IsCancellationRequested)
        {
            await ReadFailedAsync(tracked, ex);
        }
    }

    /// <summary>
    ///     Failed read: a silent node is waited for, in yellow on the job step, at most "Waiting operation: maximum
    ///     duration"; beyond that, or task not found, failed, outcome unknown, can be retried. Another error is read again up to the
    ///     "taches.suivi.echecs" threshold.
    /// </summary>
    private async Task ReadFailedAsync(Tracked tracked, Exception ex)
    {
        var upid = tracked.Task.Upid;
        if (ex is not ProxmoxApiException)
            logger.LogWarning(ex, "Suivi de la tache {Upid} : erreur inattendue", upid);
        var api = ex as ApiException;
        var failure = TaskNodeWaitRules.Classify(api?.Code is ApiErrorCodes.ProxmoxUnreachable or ModuleErrorCodes.Unreachable || ex is HttpRequestException or OperationCanceledException,
            (ex as ProxmoxApiException)?.ProxmoxStatus, ex.Message, api?.TechnicalDetails);
        var now = time.GetUtcNow();
        var since = tracked.NodeWait?.Since ?? now;
        var node = tracked.FollowUp?.SourceNode ?? tracked.Task.Node;
        switch (TaskNodeWaitRules.Decide(failure, ++tracked.Failures, MaxConsecutiveFailures, since, now, NodeWaitMax))
        {
            case TaskFollowUpAction.KeepTrying:
                logger.LogDebug("Statut de la tache {Upid} illisible ({Failures}) : {Message}", upid, tracked.Failures, ex.Message);
                return;
            case TaskFollowUpAction.WaitNode:
                if (tracked.NodeWait is null)
                    logger.LogWarning("Suivi de la tache {Upid} : noeud {Node} muet, attente de son retour ({Message})", upid, node, ex.Message);
                tracked.NodeWait = new TaskNodeWait(node, since, now, now + NodeWaitPoll, since + NodeWaitMax);
                await NotifyNodeWaitAsync(tracked, tracked.NodeWait);
                return;
            case TaskFollowUpAction.Missing:
                logger.LogWarning("Suivi de la tache {Upid} : introuvable sur {Node} ({Message})", upid, node, ex.Message);
                await FinishAsync(tracked, TaskState.Error, F(Messages.Tasks_TaskMissing, node), lost: true);
                return;
            default:
                logger.LogWarning("Suivi de la tache {Upid} abandonne apres {Failures} echecs : {Message}", upid, tracked.Failures, ex.Message);
                // Outcome unknown: never counted as successful (a job does not launch the next part, an update does not start on a snapshot not seen finished).
                var message = failure == TaskReadFailure.NodeUnreachable
                    ? F(Messages.Tasks_NodeLost, node, Math.Max(1, (int)Math.Round((now - since).TotalMinutes)))
                    : F(Messages.Tasks_FollowUpLost, ex.Message.TrimEnd('.', ' '));
                await FinishAsync(tracked, TaskState.Error, message, lost: true);
                return;
        }
    }

    /// <summary>Node reachable again after a wait: the job step leaves yellow, the task is read again normally.</summary>
    private async Task NodeBackAsync(Tracked tracked)
    {
        if (tracked.NodeWait is null)
            return;
        logger.LogInformation("Suivi de la tache {Upid} : noeud {Node} de retour", tracked.Task.Upid, tracked.NodeWait.Node);
        tracked.NodeWait = null;
        tracked.NodeWaited = true;
        await NotifyNodeWaitAsync(tracked, null);
    }

    /// <summary>Node wait passed on to the job step: a failure here does not disturb the tracking.</summary>
    private async Task NotifyNodeWaitAsync(Tracked tracked, TaskNodeWait? wait)
    {
        if (!_NodeWatchers.TryGetValue(KeyOf(tracked.Task), out var onWait))
            return;
        try
        {
            await onWait(wait);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Attente du noeud de {Upid} non transmise au job", tracked.Task.Upid);
        }
    }

    /// <summary>Reason for a failed migration (<see cref="HaMigrationRules.FailureReason" />); log unreadable: the exit status.</summary>
    private async Task<string?> MigrationReasonAsync(ProxmoxClient reader, string node, string upid, string? exitStatus, CancellationToken ct)
    {
        try
        {
            var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{reader.Connection.TaskNode(node)}/tasks/{Uri.EscapeDataString(upid)}/log",
                new Dictionary<string, string?> { ["start"] = "0", ["limit"] = "5000" }, ct: ct);
            return HaMigrationRules.FailureReason(log.Select(l => l.T ?? ""), exitStatus);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug("Journal de {Upid} illisible : statut de fin gardé ({Message})", upid, ex.Message);
            return exitStatus;
        }
    }

    /// <summary>Disks already absent, only warnings of a deletion's log (<see cref="DestroyWarnings" />); null otherwise or if unreadable.</summary>
    private async Task<int?> MissingDisksOnlyAsync(ProxmoxClient reader, TaskDto task, CancellationToken ct)
    {
        try
        {
            var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{reader.Connection.TaskNode(task.Node)}/tasks/{Uri.EscapeDataString(task.Upid)}/log",
                new Dictionary<string, string?> { ["start"] = "0", ["limit"] = "500" }, ct: ct);
            return DestroyWarnings.MissingDisksOnly(log.Select(l => l.T ?? ""));
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogDebug("Journal de {Upid} illisible : avertissements gardés ({Message})", task.Upid, ex.Message);
            return null;
        }
    }

    private async Task FinishAsync(Tracked tracked, TaskState state, string? exitStatus, bool lost = false)
    {
        if (Interlocked.Exchange(ref tracked.Finishing, 1) == 1 || !_Running.ContainsKey(KeyOf(tracked.Task)))
            return;

        // The audit first: a task seen finished (list, job wait) already has its outcome in the log (otherwise "running" read just after).
        try
        {
            await audit.CompleteTaskAsync(tracked.Task.Upid, state, exitStatus);
        }
        catch (Exception ex) when (++tracked.AuditFailures < MaxConsecutiveFailures)
        {
            // Audit failed (database unavailable for a moment): the end will be written again on the next round, otherwise the task stayed running forever.
            logger.LogWarning("Suivi de la tache {Upid} : issue pas encore ecrite a l'audit, nouvel essai au prochain tour ({Message})", tracked.Task.Upid, ex.Message);
            Interlocked.Exchange(ref tracked.Finishing, 0);
            return;
        }
        catch (Exception ex)
        {
            // Threshold reached: the task ends without its outcome in the audit rather than hold its job forever.
            logger.LogError(ex, "Suivi de la tache {Upid} : issue non ecrite a l'audit apres {Failures} essais", tracked.Task.Upid, tracked.AuditFailures);
        }

        var finished = WithJob(tracked.Task with { State = state, ExitStatus = exitStatus, EndedAt = time.GetUtcNow(), Lost = lost });
        if (!Ended(finished))
            return;

        _NodeWatchers.TryRemove(KeyOf(finished), out _);

        // Successful start or stop: the list shows the new state right away, Proxmox publishes it about ten seconds later.
        if (TaskExitRules.Succeeded(state, exitStatus) && PowerOutcome(finished.Upid) is { } power)
            inventory.NotePower(tracked.DatacenterId, power.VmId, power.Status);
        inventory.Invalidate(tracked.DatacenterId);
        // End of a backup or of a backup deletion, successful or not: the list read during the task is stale (Lab t10).
        if (Upid.TryParse(finished.Upid, out var ended) && ended.Type is "vzdump" or "imgdel" or "prunebackups")
            backupLists?.InvalidateAndWarm(tracked.DatacenterId);
        if (_Waiters.TryRemove(KeyOf(finished), out var waiter))
            waiter.Done.TrySetResult(Outcome(finished));
        await notifier.TaskUpdatedAsync(finished);
        await notifier.InventoryChangedAsync(tracked.DatacenterId);
        if (finished.RequestedById is { } owner)
            await notifier.InventoryChangedForAsync(tracked.DatacenterId, [owner]);
        ScheduleInventoryRefresh(tracked.DatacenterId, finished.RequestedById);
    }

    /// <summary>Running state of a VM or a container after its start, resume, stop or shutdown task; null for any other task.</summary>
    internal static (int VmId, string Status)? PowerOutcome(string upid)
    {
        if (!Upid.TryParse(upid, out var parsed) || !int.TryParse(parsed.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return null;
        return parsed.Type switch
        {
            "qmstart" or "vzstart" or "qmresume" => (vmId, GuestStatuses.Running),
            "qmstop" or "vzstop" or "qmshutdown" or "vzshutdown" => (vmId, GuestStatuses.Stopped),
            _ => null
        };
    }

    /// <summary>Second inventory read planned, per datacenter: its time (pushed back by each task end of a bulk job).</summary>
    private readonly InventoryRefreshSchedule _RefreshAt = new();

    /// <summary>
    ///     People to notify of the second read, per datacenter: those who launched the finished tasks, even without reading the infrastructure
    ///     (My Lab › Shut down: otherwise the card stayed "running" until reload).
    /// </summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _RefreshFor = new(StringComparer.Ordinal);

    /// <summary>
    ///     Second read of the inventory, a few seconds after the end of a task ("taches.inventaire.relecture" parameter): Proxmox
    ///     shows the new state (VM started) a little after the end of its task; without it, the list stayed on the old state. Only one per
    ///     datacenter, after the last finished task (end of a bulk job).
    /// </summary>
    public void RefreshInventoryLater(string datacenterId) => ScheduleInventoryRefresh(datacenterId, null);

    private void ScheduleInventoryRefresh(string datacenterId, string? requestedById)
    {
        var delay = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(TasksSettings.InventoryRefreshSeconds)));
        if (delay == TimeSpan.Zero)
            return;
        if (requestedById is not null)
            _RefreshFor.GetOrAdd(datacenterId, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[requestedById] = 0;
        var due = time.GetUtcNow() + delay;
        if (!_RefreshAt.Schedule(datacenterId, due))
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                // The entry is only removed if the due time has not moved: a task finished in the meantime pushed it back, the loop then keeps waiting.
                while (_RefreshAt.Remaining(datacenterId, time.GetUtcNow()) is { } wait)
                    await Task.Delay(wait, time);

                inventory.Invalidate(datacenterId);
                await notifier.InventoryChangedAsync(datacenterId);
                if (_RefreshFor.TryRemove(datacenterId, out var owners))
                    await notifier.InventoryChangedForAsync(datacenterId, [.. owners.Keys]);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _RefreshAt.Clear(datacenterId);
                _RefreshFor.TryRemove(datacenterId, out _);
                logger.LogDebug("Seconde lecture de l'inventaire de {Datacenter} impossible : {Message}", datacenterId, ex.Message);
            }
        });
    }

    /// <summary>
    ///     Migration requested from HA: finds the migration task launched by HA on the source node, reads the HA state of the VM and
    ///     its node, and lets <see cref="HaMigrationRules.Decide" /> decide (wait, success, explicit failure).
    /// </summary>
    private async Task FollowHaMigrationAsync(DatacenterRecord datacenter, Tracked tracked, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now < tracked.NextFollowUp)
            return;
        tracked.NextFollowUp = now + TimeSpan.FromMilliseconds(Math.Max(300, 3 * PollMilliseconds));

        var follow = tracked.FollowUp!;
        var reader = clients.CreateReader(datacenter);
        var requestedAt = tracked.Task.StartedAt;
        if (tracked.MigrationUpid is null)
        {
            // source=all: without it, Proxmox only lists finished tasks (archive), not the running migration.
            var tasks = await reader.GetAsync<List<PveTaskListItem>>($"nodes/{follow.SourceNode}/tasks", new Dictionary<string, string?>
            {
                ["vmid"] = follow.VmId.ToString(CultureInfo.InvariantCulture), ["source"] = "all", ["limit"] = "50",
                ["since"] = requestedAt.AddSeconds(-5).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            }, ct);
            if (HaMigrationRules.FindMigrationTask(tasks, follow.VmId, requestedAt) is { Upid: { } found })
            {
                Func<string, Task>? onFound;
                lock (tracked.Gate)
                {
                    tracked.MigrationUpid = found;
                    onFound = tracked.OnMigrationFound;
                }

                tracked.MigrationSeen = true;
                await DescribeAsync(tracked, Messages.N3_HaMigration_Running);
                if (onFound is not null)
                    await NotifyProgressTaskAsync(onFound, found);
            }
        }

        TaskState? migration = null;
        string? migrationExit = null;
        if (tracked.MigrationUpid is { } migrationUpid)
        {
            var status = await reader.GetAsync<PveTaskStatus>($"nodes/{follow.SourceNode}/tasks/{Uri.EscapeDataString(migrationUpid)}/status", ct: ct);
            migration = TaskStateMapper.From(status.Status, status.ExitStatus);
            migrationExit = migration == TaskState.Error
                ? await MigrationReasonAsync(reader, follow.SourceNode, migrationUpid, status.ExitStatus, ct)
                : status.ExitStatus;
            // Migration finished: the VM's node is read again from the source, not from the cache.
            if (migration != TaskState.Running)
                inventory.Invalidate(tracked.DatacenterId);
        }

        var service = (await reader.GetAsync<List<PveHaStatusItem>>("cluster/ha/status/current", ct: ct))
            .FirstOrDefault(s => s.Type == "service" && s.Sid == follow.Sid);
        var haState = service?.CrmState ?? service?.State;
        if (haState is "migrate" or "relocate")
            tracked.MigrationSeen = true;
        // HA sees the VM on the target: the VM's node is read again from the source, not from the cache.
        if (string.Equals(service?.Node, follow.TargetNode, StringComparison.Ordinal))
            inventory.Invalidate(tracked.DatacenterId);
        var guest = (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == follow.VmId);
        tracked.Failures = 0;
        await NodeBackAsync(tracked);

        var (outcome, message) = HaMigrationRules.Decide(new HaMigrationObservation(follow.SourceNode, follow.TargetNode, now - requestedAt,
            tracked.MigrationSeen, migration, migrationExit, haState, service?.Node, guest?.Node), new HaMigrationLimits(
            TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(TasksSettings.HaMigrationTimeoutMinutes))),
            TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(TasksSettings.HaMigrationGraceMinutes)))));
        if (outcome == HaMigrationOutcome.Succeeded)
            await FinishAsync(tracked, TaskState.Ok, "OK");
        else if (outcome == HaMigrationOutcome.TakenBack)
        {
            // Migration done, then HA moved the VM: the step ends right away, with a warning, with the HA rule that wanted it.
            var affinities = await ClusterFacts.ReadHaAffinityAsync(reader, ct);
            var taken = HaMigrationRules.TakenBackMessage(follow.TargetNode, guest?.Node ?? service?.Node ?? "?", affinities.GetValueOrDefault(follow.Sid));
            logger.LogInformation("Migration HA de {Sid} vers {Target} faite, VM reprise par la HA : {Message}", follow.Sid, follow.TargetNode, taken);
            await FinishAsync(tracked, TaskState.Warning, taken);
        }
        else if (outcome == HaMigrationOutcome.Failed)
        {
            logger.LogWarning("Migration HA de {Sid} vers {Target} en echec : {Message}", follow.Sid, follow.TargetNode, message);
            await FinishAsync(tracked, TaskState.Error, message);
        }
    }

    /// <summary>The real migration of an HA request, given to the job (progress bar of the step): a failure here does not disturb the tracking.</summary>
    private async Task NotifyProgressTaskAsync(Func<string, Task> onProgressTask, string migrationUpid)
    {
        try
        {
            await onProgressTask(migrationUpid);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Migration HA {Upid} non transmise au job", migrationUpid);
        }
    }

    /// <summary>Stage of the tracking of an HA migration added to the task label (task banner).</summary>
    private async Task DescribeAsync(Tracked tracked, string format)
    {
        tracked.Task = tracked.Task with { Description = F(format, tracked.Description) };
        await notifier.TaskUpdatedAsync(tracked.Task);
    }

    private sealed class Tracked(string datacenterId, TaskDto task, HaMigrationFollowUp? followUp)
    {
        private static long _Last;

        /// <summary>The last followed has the highest.</summary>
        public long Order { get; } = Interlocked.Increment(ref _Last);

        public string DatacenterId { get; } = datacenterId;
        public TaskDto Task { get; set; } = task;
        public int Failures { get; set; }

        /// <summary>Times its outcome could not be written to the audit.</summary>
        public int AuditFailures { get; set; }

        /// <summary>Rounds where the operation number was looked up in the audit.</summary>
        public int NumberLookups { get; set; }

        /// <summary>Last broadcast of the progress of a local task (pace of <see cref="ReportLocalAsync" />).</summary>
        public DateTimeOffset? LastPushed { get; set; }

        /// <summary>End being written (1): only once, even if two rereads see it.</summary>
        public int Finishing;

        /// <summary>Original label ("Migration of web-01 to pve2").</summary>
        public string? Description { get; } = task.Description;

        /// <summary>Migration requested from HA: the end of the followed task is not the end of the migration.</summary>
        public HaMigrationFollowUp? FollowUp { get; } = followUp;

        /// <summary>Demande acceptee : on suit maintenant la vraie migration.</summary>
        public bool Following { get; set; }

        public string? MigrationUpid { get; set; }

        /// <summary>Job to notify of <see cref="MigrationUpid" /> (under <see cref="Gate" />, with it: notified only once).</summary>
        public Func<string, Task>? OnMigrationFound { get; set; }

        public Lock Gate { get; } = new();

        /// <summary>A migration task or a "migrate" HA state has already been seen.</summary>
        public bool MigrationSeen { get; set; }

        public DateTimeOffset NextFollowUp { get; set; }

        /// <summary>Current wait for the task's (silent) node; null otherwise.</summary>
        public TaskNodeWait? NodeWait { get; set; }

        /// <summary>The node was waited for then came back: a task cut by its shutdown can be retried.</summary>
        public bool NodeWaited { get; set; }
    }
}
