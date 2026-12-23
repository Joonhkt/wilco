using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Place of a restore in the queue: taken on entry, given back when its Proxmox task is finished (or its job).
///     <see cref="Where" />: "zfs_local (pve-01)", told while waiting.
/// </summary>
public sealed record RestoreTicket(string Id, IReadOnlyList<RestoreLane> Lanes, string Where);

/// <summary>
///     Queue of restores: only one at a time per target storage and per node, because Proxmox sets a lock per storage and
///     makes the others fail ("can't lock file '/var/lock/pve-manager/pve-storage-…' - got timeout"). The following ones wait their turn
///     in a job (yellow step "rank 2 of 3" in My tasks), then start on their own. In memory: an API restart empties the queue
///     (waiting jobs are interrupted anyway).
/// </summary>
public interface IRestoreLine
{
    /// <summary>Queues up for restores on <paramref name="node" />, to these storages (none known: the whole node).</summary>
    RestoreTicket Enter(string datacenterId, string node, IEnumerable<string?> storages);

    /// <summary>Place in the queue: <see cref="RestoreRank.IsTurn" /> when it has the turn.</summary>
    RestoreRank Rank(RestoreTicket ticket);

    /// <summary>Waiting step of a job: returns when it is its turn (rank shown in yellow), throws if the step is stopped.</summary>
    Task<string?> WaitTurnAsync(RestoreTicket ticket, JobStepContext step, CancellationToken ct);

    /// <summary>Gives the place back (idempotent).</summary>
    void Release(RestoreTicket ticket);

    /// <summary>Gives the place back when this job is finished, however it ends.</summary>
    void ReleaseWhenJobEnds(RestoreTicket ticket, string jobId);

    /// <summary>Gives the place back when the Proxmox task <paramref name="upid" /> is finished (null: right away), in the background.</summary>
    void ReleaseWhenTaskEnds(RestoreTicket ticket, string? upid);
}

internal sealed class RestoreLineService : IRestoreLine, IDisposable
{
    private readonly IJobRunner _Jobs;
    private readonly ITaskTracker _Tracker;
    private readonly ISettingsService _Settings;
    private readonly TimeProvider _Time;
    private readonly ILogger<RestoreLineService> _Logger;
    private readonly Lock _Gate = new();
    private readonly RestoreLine _Queue = new();
    private readonly Dictionary<string, string> _TicketOfJob = new(StringComparer.Ordinal);
    private TaskCompletionSource _Changed = NewSignal();

    public RestoreLineService(IJobRunner jobs, ITaskTracker tracker, ISettingsService settings, TimeProvider time, ILogger<RestoreLineService> logger)
    {
        (_Jobs, _Tracker, _Settings, _Time, _Logger) = (jobs, tracker, settings, time, logger);
        _Jobs.Finished += OnJobFinished;
    }

    public void Dispose() => _Jobs.Finished -= OnJobFinished;

    public RestoreTicket Enter(string datacenterId, string node, IEnumerable<string?> storages)
    {
        var storageList = storages.ToList();
        var lanes = RestoreLine.Lanes(datacenterId, node, storageList);
        var names = string.Join(", ", lanes.Select(l => l.Storage).Where(s => s.Length > 0));
        var ticket = new RestoreTicket(Guid.NewGuid().ToString("N"), lanes, names.Length > 0 ? $"{names} ({node})" : node);
        lock (_Gate)
            _Queue.Enter(ticket.Id, lanes);
        return ticket;
    }

    public RestoreRank Rank(RestoreTicket ticket)
    {
        lock (_Gate)
            return _Queue.Rank(ticket.Id);
    }

    public async Task<string?> WaitTurnAsync(RestoreTicket ticket, JobStepContext step, CancellationToken ct)
    {
        var started = _Time.GetUtcNow();
        var poll = TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(OperationsSettings.LockWaitPollSeconds)));
        var deadline = started + TimeSpan.FromHours(Math.Max(1, _Settings.GetInteger(MaintenanceSettings.StepMaxHours)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, step.Interrupted);
        var shown = 0;
        try
        {
            while (true)
            {
                RestoreRank rank;
                Task changed;
                lock (_Gate)
                {
                    (rank, changed) = (_Queue.Rank(ticket.Id), _Changed.Task);
                }

                if (rank.IsTurn)
                    break;
                var now = _Time.GetUtcNow();
                await step.WatchAsync(new JobWatchDto
                {
                    Reason = F(Messages.RestoreQueue_Reason, ticket.Where),
                    Measure = F(Messages.RestoreQueue_Measure, rank.Rank, rank.Total),
                    Trend = WatchTrend.Stable, StartedAt = started, MeasuredAt = now, NextCheckAt = now + poll, Deadline = deadline
                });
                if (shown != rank.Rank)
                {
                    shown = rank.Rank;
                    await step.ReportAsync(F(Messages.RestoreQueue_Waiting, rank.Rank, rank.Total, ticket.Where));
                }

                // Woken up each time a restore leaves; the periodic reread is only a safety net.
                await Task.WhenAny(changed, Task.Delay(poll, _Time, linked.Token));
                linked.Token.ThrowIfCancellationRequested();
            }
        }
        catch
        {
            Release(ticket);
            throw;
        }

        await step.WatchAsync(null);
        await step.ReportAsync(Messages.RestoreQueue_Turn);
        return null;
    }

    public void Release(RestoreTicket ticket)
    {
        TaskCompletionSource previous;
        lock (_Gate)
        {
            if (!_Queue.Leave(ticket.Id))
                return;
            (previous, _Changed) = (_Changed, NewSignal());
        }

        previous.TrySetResult();
    }

    public void ReleaseWhenJobEnds(RestoreTicket ticket, string jobId)
    {
        lock (_Gate)
            _TicketOfJob[jobId] = ticket.Id;
        // Finished before being followed (immediate failure): the event has already passed.
        if (_Jobs.Get(jobId) is { IsFinished: true })
            ReleaseJob(jobId, ticket);
    }

    public void ReleaseWhenTaskEnds(RestoreTicket ticket, string? upid)
    {
        if (upid is null)
        {
            Release(ticket);
            return;
        }

        _ = WaitAndReleaseAsync();

        async Task WaitAndReleaseAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromHours(Math.Max(1, _Settings.GetInteger(MaintenanceSettings.StepMaxHours))), _Time);
                await _Tracker.WaitAsync(upid, timeout.Token);
            }
            catch (Exception ex)
            {
                // Task lost or followed too long: the queue moves on, better a lock failure than restores blocked forever.
                _Logger.LogWarning(ex, "File des restaurations : suivi de {Upid} interrompu, place rendue", upid);
            }
            finally
            {
                Release(ticket);
            }
        }
    }

    private void OnJobFinished(JobDto job)
    {
        string? id;
        lock (_Gate)
        {
            if (!_TicketOfJob.Remove(job.Id, out id))
                return;
        }

        Release(new RestoreTicket(id, [], ""));
    }

    private void ReleaseJob(string jobId, RestoreTicket ticket)
    {
        lock (_Gate)
            _TicketOfJob.Remove(jobId);
        Release(ticket);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
