using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Busy VM: its datacenter, its name, what holds it ("backup running") and the estimated time of its release; the task that
///     holds it, or, for a lock left without a task (<see cref="Stale" />), the finished task that left it and its error lines.
/// </summary>
public sealed record GuestLockInfo(DatacenterRecord Datacenter, string GuestName, string What, DateTimeOffset? Eta)
{
    public GuestType Type { get; init; }
    public string Node { get; init; } = "";
    public string? Lock { get; init; }
    public TaskDto? Holding { get; init; }
    public bool Stale { get; init; }

    /// <summary>The VM is moving to another datacenter: its lock belongs to that job, even between two of its tasks.</summary>
    public bool Moving { get; init; }

    public TaskDto? Origin { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>"backup running, free around 14:35"; leftover lock: "'backup' lock left without a task, to be unlocked from the page".</summary>
    public string Waiting(DateTimeOffset now, TimeZoneInfo zone) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Lock_Waiting, What, Measure(now, zone));

    /// <summary>Measure of the yellow wait: estimated time, or the action expected for a leftover lock.</summary>
    public string Measure(DateTimeOffset now, TimeZoneInfo zone) => Stale ? Messages.Lock_StaleHint : GuestLockEta.Text(Eta, now, zone);

    public GuestLockDto ToDto() => new()
    {
        What = What, Eta = Eta, Lock = Lock, Stale = Stale && !Moving, Holding = Holding, Origin = Origin, Errors = Errors
    };
}

internal sealed partial class GuestOperationsService
{
    /// <summary>Log lines read for the progress of the task that holds the VM, or for the errors of the one that left it.</summary>
    private const int LockLogLines = 5000;

    /// <summary>
    ///     VM lock read at the source (cluster status and tasks), null if it is free or if it is a template (Proxmox clones
    ///     several at once from it). The estimated time comes from the progress of the task that holds it, otherwise from the duration of the same
    ///     past tasks; without a task holding it, the lock is left over: its cause is the last task of the same kind, with its error lines.
    /// </summary>
    public async Task<GuestLockInfo?> GetLockAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.IsTemplate)
            return null;
        var reader = clients.CreateReader(context.Datacenter);
        var tasksTask = reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        PveGuestStatus status;
        try
        {
            status = await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        }
        catch (ApiException)
        {
            // VM gone from its node since the last inventory read: the migration that held it has just finished (not yet seen
            // by the task follow-up, or started outside the application). Re-read on its new node instead of making the wait fail.
            inventory.Invalidate(datacenterId);
            var fresh = await inventory.FindGuestAsync(datacenterId, vmId, ct);
            if (string.Equals(fresh.Guest.Node, context.Guest.Node, StringComparison.Ordinal))
                throw;
            context = fresh;
            status = await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        }

        var tasks = (await tasksTask).Where(t => t.Upid is not null).Select(t => TaskQueryService.ToDto(context.Datacenter, t)).ToList();
        var node = context.Guest.Node;
        var holding = GuestLockRules.HoldingTask(vmId, node, status.Lock, tasks, status.Status);
        if (holding is null && !GuestLockRules.IsBusyLock(status.Lock))
            return null;

        if (holding is null)
        {
            var origin = GuestLockRules.OriginTask(vmId, node, status.Lock, tasks);
            var errors = origin is null ? [] : GuestLockRules.OriginErrors(await LogAsync(reader, origin, ct) ?? [], vmId);
            var moving = await IsMovingAsync(datacenterId, vmId, ct);
            var left = moving ? GuestSheetRules.LockTitle(status.Lock, null).ToLower(CultureInfo.CurrentCulture)
                : string.Format(CultureInfo.CurrentCulture, Messages.Lock_Stale, status.Lock);
            return new GuestLockInfo(context.Datacenter, context.Guest.Name, left, null)
            {
                Type = context.Guest.Type, Node = node, Lock = status.Lock, Stale = true, Moving = moving, Origin = origin, Errors = errors
            };
        }

        var what = GuestSheetRules.LockTitle(GuestLockRules.IsBusyLock(status.Lock) ? status.Lock : null, holding.Type).ToLower(CultureInfo.CurrentCulture);
        var history = tasks.Where(t => t.Type == holding.Type && t.TargetId == holding.TargetId && t.Node == holding.Node && t.State == TaskState.Ok
                                       && t.EndedAt is { } e && e > t.StartedAt)
            .Select(t => t.EndedAt!.Value - t.StartedAt).ToList();
        // Backup job of several VMs (without a number): the progress in the log is that of the current VM, related to the start of the job it
        // would distort the time; the usual duration of the job is then used.
        var progress = !string.IsNullOrEmpty(holding.TargetId) && await LogAsync(reader, holding, ct) is { } lines ? GuestLockEta.Progress(lines) : null;
        return new GuestLockInfo(context.Datacenter, context.Guest.Name, what, GuestLockEta.Estimate(holding.StartedAt, time.GetUtcNow(), progress, history))
        {
            Type = context.Guest.Type, Node = node, Lock = status.Lock, Holding = holding
        };
    }

    /// <summary>A job moves this VM to another datacenter now (original or copy); one that waits for an answer lets go of it.</summary>
    private async Task<bool> IsMovingAsync(string datacenterId, int vmId, CancellationToken ct) =>
        moves is not null && (await moves.UnfinishedAsync(datacenterId, [vmId], ct)).Any(r => r.JobId is { } id && jobs.Get(id) is { IsFinished: false, IsWaiting: false });

    /// <summary>
    ///     Waits for the VM to be free (re-read at a configured interval, at most "Waiting operation: maximum duration"), reason and estimated
    ///     time in yellow on the job step; stops on job interruption. Returns the time waited.
    /// </summary>
    public async Task<TimeSpan> WaitUnlockedAsync(string datacenterId, int vmId, JobStepContext context, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        var maxMinutes = settings.GetInteger(OperationsSettings.LockWaitMaxMinutes);
        var deadline = started + TimeSpan.FromMinutes(maxMinutes);
        var interval = TimeSpan.FromSeconds(settings.GetInteger(OperationsSettings.LockWaitPollSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, context.Interrupted);
        while (true)
        {
            GuestLockInfo? locked;
            try
            {
                locked = await GetLockAsync(datacenterId, vmId, linked.Token);
            }
            // Proxmox not answering for a moment says nothing about the lock: the wait goes on, up to its deadline.
            catch (ApiException ex) when (ex is ProxmoxApiException { ProxmoxStatus: null or >= 500 } or { Code: ApiErrorCodes.ProxmoxUnreachable }
                                          && time.GetUtcNow() < deadline)
            {
                logger.LogInformation("Verrou de la VM {VmId} illisible pendant l'attente : {Message}", vmId, ex.Message);
                await Task.Delay(interval, time, linked.Token);
                continue;
            }

            if (locked is null)
                break;
            var now = time.GetUtcNow();
            if (now >= deadline)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_TimedOut, locked.GuestName, maxMinutes));
            await context.WatchAsync(new JobWatchDto
            {
                Reason = locked.What, Measure = locked.Measure(now, time.LocalTimeZone), Trend = WatchTrend.Stable,
                StartedAt = started, MeasuredAt = now, NextCheckAt = now + interval, Deadline = deadline,
                StaleLock = locked.Stale ? new JobWatchLockDto { DatacenterId = datacenterId, VmId = vmId, Name = locked.GuestName } : null
            });
            // The wait is said once, by its measure (log: one line per change); no more duplicate message at each re-read.
            await Task.Delay(interval, time, linked.Token);
        }

        await context.WatchAsync(null);
        return time.GetUtcNow() - started;
    }

    /// <summary>
    ///     Step of a job (maintenance, rebalancing, bulk migration…) on a locked VM: it waits, in yellow,
    ///     instead of failing, then resumes. VM moved during the wait (the lock was a migration): refusal, the operation targeted the old node.
    ///     What the step had checked is checked again after the wait: same machine under the number, and, for a change built from a reading of
    ///     the configuration, same lines.
    /// </summary>
    private async Task WaitInJobAsync(GuestContext context, JobStepContext step, string auditAction, CancellationToken ct)
    {
        var raw = await clients.RawConfigAsync(context, ct);
        var before = GuestIdentityRules.WithoutGeneration(await IdentityOfAsync(context, context.Guest.VmId, raw, ct));
        var waited = await WaitUnlockedAsync(context.Datacenter.Id, context.Guest.VmId, step, ct);
        inventory.Invalidate(context.Datacenter.Id);
        var fresh = await inventory.FindGuestAsync(context.Datacenter.Id, context.Guest.VmId, ct);
        if (!string.Equals(fresh.Guest.Node, context.Guest.Node, StringComparison.Ordinal))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_MovedWhileWaiting, context.Guest.Name, context.Guest.Node, fresh.Guest.Node));
        if (await EnsureSameGuestAsync(before, true, false, null, ct) == GuestIdentityMatch.Gone)
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Lock_GuestGone, context.Guest.VmId, context.Guest.Name));
        if (GuestLockRules.BuiltFromReading(auditAction) && GuestLockRules.LinesChanged(raw, await clients.RawConfigAsync(fresh, ct)))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_ChangedWhileWaiting, context.Guest.Name));
        await step.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Lock_Waited, Math.Max(1, (int)Math.Ceiling(waited.TotalMinutes))));
    }

    /// <summary>Log of a task (null if unreadable: the estimate falls back to the usual duration, the cause to the exit code).</summary>
    private async Task<IReadOnlyList<string?>?> LogAsync(ProxmoxClient reader, TaskDto task, CancellationToken ct)
    {
        try
        {
            var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{task.Node}/tasks/{Uri.EscapeDataString(task.Upid)}/log",
                new Dictionary<string, string?> { ["start"] = "0", ["limit"] = LockLogLines.ToString(CultureInfo.InvariantCulture) }, ct: ct);
            return log.Select(l => l.T).ToList();
        }
        catch (ApiException ex)
        {
            logger.LogDebug(ex, "Journal de {Upid} illisible", task.Upid);
            return null;
        }
    }
}
