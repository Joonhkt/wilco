using Entities.Settings;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>End of job, updates (memory, SignalR, database), audit and notifications.</summary>
internal sealed partial class JobRunner
{
    private async Task FinishAsync(RunningJob job, JobState state)
    {
        JobDto final;
        lock (job.Lock)
            final = JobPhases.Complete(job.Snapshot, state, time.GetUtcNow());

        // No step is running any more: the whole job is rewritten (steps not started included) before being published as finished, so
        // that a job seen as finished is already in the history (a restart right after will not believe it interrupted).
        await PersistAsync(final.Id, ct => WriteAsync(job, () => store.SaveAsync(final, ct), ct));
        await UpdateAsync(job, _ => final);
        if (job.Audited)
            await AuditEndAsync(final, job.Datacenter, job.User);
        logger.LogInformation("Job {Tool} {JobId} terminé ({State}) : {Done}/{Total}, {Failed} en échec", final.Tool, final.Id, final.State, final.Done,
            final.Steps.Count, final.Failed);
        // Maintenance finished, node added or removed, VM deleted: the datacenter's Health is re-read in the background, its points to look at follow.
        health.AfterJob(final);
    }

    // ============================================================================ updates (memory, SignalR, database)

    private async Task EndStepAsync(RunningJob job, int index, JobState state, string? message, JobManualActionDto? manual = null, bool canRetry = false, bool passed = false)
    {
        var step = await UpdateStepAsync(job, index, s => s with
        {
            State = state, Message = message, EndedAt = time.GetUtcNow(), Manual = manual ?? s.Manual, Watch = null, Recovery = null, Upgrade = null, CanRetry = canRetry, Passed = passed || s.Passed
        });
        await PersistOutputAsync(job, index);
        if (job.Snapshot.Phases.Count > 0)
        {
            var phase = job.Snapshot.Phases.FirstOrDefault(p => p.Index == step.Phase)?.Label ?? "";
            await AuditPhasedAsync(job,
                AuditDetail.Of(nameof(Messages.AuditText_Step_End), phase, step.Label, EndDetail(state, partial: false, passed: JobRules.WasPassed(step)))
                + (string.IsNullOrEmpty(message) ? null : AuditDetail.Of(nameof(Messages.AuditText_Parenthesis), message)),
                success: state != JobState.Error);
        }
    }

    /// <summary>
    ///     Changes a step in memory, broadcasts it, then writes it to the database (its row only: parallel steps do not step on each other),
    ///     with its subtask if the subtask's state changes.
    /// </summary>
    private async Task<JobStepDto> UpdateStepAsync(RunningJob job, int index, Func<JobStepDto, JobStepDto> change)
    {
        var before = job.Snapshot.Phases.ToDictionary(p => p.Index, p => p.State);
        var snapshot = await UpdateAsync(job, current => current with { Steps = current.Steps.Select(s => s.Index == index ? change(s) : s).ToList() });
        var step = snapshot.Steps.First(s => s.Index == index);
        // Read at writing time: two changes of the same step may reach the database in the other order.
        await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveStepAsync(snapshot.Id, Latest(job).Steps.First(s => s.Index == index), ct), ct));
        if (snapshot.Phases.FirstOrDefault(p => p.Index == step.Phase) is { } phase && before.GetValueOrDefault(phase.Index) != phase.State)
            await SavePhaseAsync(job, phase.Index);
        return step;
    }

    /// <summary>End of the arming held by the job: shown, and written with it for a resume after a restart.</summary>
    private async Task KeepArmedUntilAsync(RunningJob job, DateTimeOffset? until)
    {
        await UpdateAsync(job, current => current with { ArmedUntil = until });
        await PersistAsync(job.Snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
    }

    /// <summary>Person disarmed on this datacenter: their jobs hold no arming anymore, neither the running ones nor those a restart has cut.</summary>
    internal async Task ForgetArmingAsync(string userId, string datacenterId)
    {
        foreach (var job in _Jobs.Values.Where(j => j.Snapshot.ArmedUntil is not null && j.User.ArmingId == userId && j.Snapshot.DatacenterId == datacenterId).ToList())
        {
            JobDto snapshot;
            lock (job.Lock)
                snapshot = job.Snapshot = job.Snapshot with { ArmedUntil = null };
            await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
            await notifier.JobUpdatedAsync(snapshot);
        }
    }

    /// <summary>Lifts the warnings of the finished steps for this condition (<see cref="JobRules.LiftWarning" />): the condition is resolved.</summary>
    private async Task LiftWarningsAsync(RunningJob job, string kind, string message)
    {
        List<int> warned;
        lock (job.Lock)
            warned = [.. job.Snapshot.Steps.Where(s => s.State == JobState.Warning && s.WarningKind == kind).Select(s => s.Index)];
        foreach (var index in warned)
            await UpdateStepAsync(job, index, s => JobRules.LiftWarning(s, kind, message));
    }

    private async Task<JobPhaseDto> UpdatePhaseAsync(RunningJob job, int index, Func<JobPhaseDto, JobPhaseDto> change)
    {
        var snapshot = await UpdateAsync(job, current => current with { Phases = current.Phases.Select(p => p.Index == index ? change(p) : p).ToList() });
        var phase = snapshot.Phases.First(p => p.Index == index);
        await SavePhaseAsync(job, index);
        return phase;
    }

    private Task SavePhaseAsync(RunningJob job, int index) =>
        PersistAsync(job.Snapshot.Id, ct => WriteAsync(job, () => store.SavePhaseAsync(job.Snapshot.Id, Latest(job).Phases.First(p => p.Index == index), ct), ct));

    /// <summary>
    ///     Changes the job in memory (subtask and job states recomputed from the steps), then broadcasts it; a job that goes "waiting"
    ///     for a person (or leaves that state) is rewritten to the database, so that the history shows and filters it.
    /// </summary>
    private async Task<JobDto> UpdateAsync(RunningJob job, Func<JobDto, JobDto> change)
    {
        JobDto snapshot;
        JobState before;
        lock (job.Lock)
        {
            before = job.Snapshot.State;
            job.Snapshot = JobPhases.Refresh(change(job.Snapshot));
            snapshot = job.Snapshot;
        }

        if (!snapshot.IsFinished && snapshot.State != before)
            await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
        await notifier.JobUpdatedAsync(snapshot);
        if (snapshot.IsFinished && snapshot.State != before)
            RaiseFinished(snapshot);
        // Maintenance that goes to waiting for a person, or that ends: "Maintenance finished or paused" (Settings › Notifications).
        if (snapshot.State != before && (snapshot.IsFinished || snapshot.State == JobState.Waiting) && JobRules.MaintenanceNotice(snapshot) is { } notice)
            // In the background: a slow send (email, Teams) does not hold up the maintenance; RaiseAsync never throws.
            _ = events.RaiseAsync(new NotificationOccurrence(NotificationCatalog.Maintenance, job.Datacenter.Name, snapshot.Id, null,
                new LocalText(() => JobRules.MaintenanceNotice(snapshot) ?? notice),
                JobRules.PagePath(snapshot.Id)));
        return snapshot;
    }

    private void RaiseFinished(JobDto snapshot)
    {
        try
        {
            Finished?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Job {Job} : un abonné à sa fin a échoué", snapshot.Id);
        }
    }

    /// <summary>Technical output: kept in memory (last lines), signalled on the step at the first line, written to the database at the end of the
    /// step.</summary>
    private async Task AppendOutputAsync(RunningJob job, int index, IReadOnlyList<string> lines)
    {
        var first = job.Append(index, lines, (int)settings.GetInteger(MaintenanceSettings.StepOutputMaxLines));
        if (first)
            await UpdateStepAsync(job, index, s => s with { HasOutput = true });
    }

    /// <summary>
    ///     Proxmox log of a step's task kept in its output, to read it afterwards (written to the database with the step output).
    ///     Only if the step has no output yet (those already following their task have their lines there); best effort: never a failure of the step.
    /// </summary>
    private async Task KeepTaskLogAsync(RunningJob job, int index, string upid, CancellationToken ct, bool always = false)
    {
        try
        {
            // always: task followed by the step itself (JobStepContext.KeepTaskLogAsync), appended after the lines already written.
            if (!always && job.OutputOf(index).Count > 0)
                return;
            var lines = await tracker.ReadLogTailAsync(upid, (int)settings.GetInteger(MaintenanceSettings.StepOutputMaxLines), ct);
            if (lines.Count > 0)
                await AppendOutputAsync(job, index, lines);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Job {Job} étape {Step} : journal de {Upid} non gardé", job.Snapshot.Id, index, upid);
        }
    }

    /// <summary>
    ///     A line in the wilco log of the step: kept in memory for live reading, written to the database for later; secrets
    ///     masked first of all. Same text as the step's previous one: nothing added.
    /// </summary>
    private async Task NoteAsync(RunningJob job, int index, JobJournalKind kind, string text, string? upid = null)
    {
        var entry = new JobJournalEvent(index, time.GetUtcNow(), kind, AiExplainRules.RedactSecrets(text), upid);
        if (!job.AddEvent(entry))
            return;
        await PersistAsync(job.Snapshot.Id, ct => store.AddStepEventAsync(job.Snapshot.Id, entry, ct));
    }

    private Task PersistOutputAsync(RunningJob job, int index)
    {
        var lines = job.OutputOf(index);
        return lines.Count == 0 ? Task.CompletedTask : PersistAsync(job.Snapshot.Id, ct => store.SaveStepOutputAsync(job.Snapshot.Id, index, lines, ct));
    }

    /// <summary>Database write: a failure is logged and never propagated (the job continues, memory remains the reference).</summary>
    /// <summary>
    ///     Write of the job under its write lock: the full state is re-read at writing time (<see cref="Latest" />), never a
    ///     snapshot taken before a step finishes and writes itself.
    /// </summary>
    private static async Task WriteAsync(RunningJob job, Func<Task> write, CancellationToken ct)
    {
        await job.Writes.WaitAsync(ct);
        try
        {
            await write();
        }
        finally
        {
            job.Writes.Release();
        }
    }

    private static JobDto Latest(RunningJob job)
    {
        lock (job.Lock)
            return job.Snapshot;
    }

    private async Task PersistAsync(string jobId, Func<CancellationToken, Task> write)
    {
        try
        {
            // Without cancellation: the write follows the job, not the request that started it.
            await write(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Écriture du job {JobId} en base impossible", jobId);
        }
    }

    // ============================================================================ audit, notifications

    /// <summary>Subtasks, steps and manual actions of a job with subtasks: each leaves an audit entry (success and failure).</summary>
    private Task AuditPhasedAsync(RunningJob job, AuditDetail details, bool success) =>
        job.Snapshot.Phases.Count == 0
            ? Task.CompletedTask
            : audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber, Success = success, Detail = AuditDetail.Of(nameof(Messages.AuditText_Colon), job.Snapshot.Tool, details)
            });

    /// <summary>Notifies the requester that they must act (email in their language, if configured); a failed send never stops the job.</summary>
    private async Task NotifyRequesterAsync(RunningJob job, Func<NotificationText> compose)
    {
        if (!settings.GetBoolean(MaintenanceSettings.NotifyManualAction) || JobRules.RequesterMail(job.Snapshot.RequestedBy) is not { } requesterMail)
            return;
        try
        {
            // Maintenance started by a member node: the email names no VM they do not see; unreadable names: no email.
            var mask = provider?.GetService(typeof(IMaintenanceViews)) is IMaintenanceViews views ? await views.OwnerMaskAsync(job.Snapshot, CancellationToken.None) : GuestMask.None;
            if (mask is null)
                return;
            Func<NotificationText> shown = mask.IsEmpty ? compose : () =>
            {
                var text = compose();
                return text with { Subject = mask.Text(text.Subject), Body = mask.Text(text.Body) };
            };
            await notifications.SendToUserAsync(requesterMail, shown,
                new NotificationLink(AuditEntityTypes.Job, job.Snapshot.Id, JobRules.PagePath(job.Snapshot.Id)), AppUser.System);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Job {JobId} : notification du demandeur impossible", job.Snapshot.Id);
        }
    }

    /// <summary>
    ///     End of the job in the audit, under the identity and correlation ID of its start: filtering by correlation shows the whole
    ///     chain (start, operations, end). Successful if no step failed and the job was not cut off by a restart.
    /// </summary>
    private Task AuditEndAsync(JobDto job, DatacenterRecord datacenter, AppUser user) =>
        audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, job.Id, new AuditContext
        {
            EntityName = job.Title,
            OperationNumber = job.OperationNumber,
            Datacenter = datacenter,
            Success = job.Failed == 0 && job.State is not (JobState.Interrupted or JobState.Error),
            Duration = (job.EndedAt ?? time.GetUtcNow()) - job.StartedAt,
            // Steps skipped by a person are not done: "0/1", as on the pages. The readable title (no longer "action-planner") and the reason of the 1st failed step, which the ID page shows.
            Details = (job.Phases.Count == 0
                ? $"{JobName(job)} : fin du job, {EndLabel(job)} ({job.Done - JobRules.Passed(job)}/{job.StepTotal} étape(s), {job.Failed} en échec)"
                : $"{JobName(job)} : fin du job, {EndLabel(job)} ({JobPhases.DoneCount(job)}/{job.Phases.Count} sous-tâche(s), {job.Done - JobRules.Passed(job)}/{job.StepTotal} " +
                  $"étape(s), {job.Failed} en échec)")
                      + (job.Steps.FirstOrDefault(s => s.State == JobState.Error && !string.IsNullOrWhiteSpace(s.Message)) is { } failed ? $" : {failed.Message}" : "")
        });

    private static string JobName(JobDto job) => string.IsNullOrWhiteSpace(job.Title) ? job.Tool : job.Title.Replace(" : ", " - ", StringComparison.Ordinal);

    private static string EndLabel(JobDto job) => job.State switch
    {
        JobState.Ok when JobRules.OnlyPassed(job) => "passée",
        JobState.Ok => "OK",
        JobState.Warning => job.Failed == 0 ? "avec avertissements" : "échecs partiels",
        JobState.Error => "en erreur",
        JobState.Cancelled => "interrompu à la demande",
        JobState.Interrupted => "interrompu par le redémarrage de l'API",
        JobState.Skipped => "non lancée",
        JobState.Waiting => "en attente",
        _ => job.State.ToString()
    };

    /// <summary>End of a job, subtask or step, in the language of whoever will read the log (<see cref="EndLabel" /> for the French text
    /// written). A warning is only "partial failures" when a step failed (<paramref name="partial" />); what a person skipped (<paramref name="passed" />)
    /// is not "not started".</summary>
    private static AuditDetail EndDetail(JobState state, bool partial, bool passed) => state switch
    {
        JobState.Ok => AuditDetail.Of(nameof(Messages.AuditText_JobState_Ok)),
        JobState.Warning => AuditDetail.Of(partial ? nameof(Messages.AuditText_JobState_Warning) : nameof(Messages.AuditText_JobState_Warned)),
        JobState.Error => AuditDetail.Of(nameof(Messages.AuditText_JobState_Error)),
        JobState.Cancelled => AuditDetail.Of(nameof(Messages.AuditText_JobState_Cancelled)),
        JobState.Interrupted => AuditDetail.Of(nameof(Messages.AuditText_JobState_Interrupted)),
        JobState.Skipped => AuditDetail.Of(passed ? nameof(Messages.AuditText_JobState_Passed) : nameof(Messages.AuditText_JobState_Skipped)),
        JobState.Waiting => AuditDetail.Of(nameof(Messages.AuditText_JobState_Waiting)),
        _ => state.ToString()
    };

    private static AuditDetail ResolutionDetail(JobManualResolution resolution) =>
        AuditDetail.Of(resolution == JobManualResolution.Done ? nameof(Messages.Jobs_Audit_ResolutionDone) : nameof(Messages.Jobs_Audit_ResolutionSkipped));

    /// <summary>Datacenter of a job re-read from the database, as the audit notes it (identifier and name: no Proxmox call is made from it).</summary>
    private static DatacenterRecord AuditDatacenter(JobDto job) =>
        new() { Id = job.DatacenterId, Name = job.DatacenterName, ApiUrl = "", TokenId = "", TokenSecret = "" };

    /// <summary>Starter of a job re-read from the database: its end keeps their identity and correlation ID.</summary>
    private static AppUser Requester(JobDto job) => new(job.RequestedById ?? AppUser.System.Id, job.RequestedBy, [], null, job.CorrelationId);

    private void Trim()
    {
        foreach (var old in _Jobs.Values.Where(j => j.Snapshot.IsFinished).OrderByDescending(j => j.Snapshot.StartedAt).Skip(MaxJobs).ToList())
            _Jobs.TryRemove(old.Snapshot.Id, out _);
    }
}
