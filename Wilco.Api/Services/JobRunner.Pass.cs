using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>"Skip" a VM or a disk: the move step is left where it is, without failure, and the job continues.</summary>
internal sealed partial class JobRunner
{
    public async Task<JobDto> PassStepAsync(string id, int stepIndex, AppUser user)
    {
        var job = Live(id);
        var step = job.Snapshot.Steps.FirstOrDefault(s => s.Index == stepIndex) ?? throw ApiException.NotFound(Messages.SousTaches_StepNotFound);
        if (!job.StepDefs.TryGetValue(stepIndex, out var def) || def.Pass is not { } pass || JobPassRules.Decide(step.State, true) == JobPassMode.None)
            throw ApiException.InvalidState(Messages.Jobs_Pass_NotPassable);
        // Same rights as answering a manual action (controller function) and same arming: refusal audited, readable.
        await EnsureResolverArmedAsync(job, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_Pass), step.Label));

        // The turn of the step and "Skip" do not cross: either it has not started (marked skipped here), or it is running.
        await job.PassGate.WaitAsync();
        try
        {
            var now = job.Snapshot.Steps.First(s => s.Index == stepIndex);
            if (JobPassRules.Decide(now.State, true) == JobPassMode.BeforeStart)
            {
                var place = await pass.Where(job.Cancellation.Token);
                var message = F(pass.Kind == JobPassKind.Guest ? Messages.Jobs_Pass_Before_Guest : Messages.Jobs_Pass_Before_Disk,
                    user.Email, place.Subject, place.Where);
                message = JobPassRules.WithCause(message, now.Manual);
                job.PassedBeforeStart[stepIndex] = user;
                await NoteAsync(job, stepIndex, JobJournalKind.Decision, message);
                await EndStepAsync(job, stepIndex, JobState.Skipped, message, passed: true);
                await AuditPassAsync(job, user, AuditDetail.Of(nameof(Messages.AuditText_Job_PassBefore), job.Snapshot.Tool, step.Label, message), true);
                return job.Snapshot;
            }
        }
        finally
        {
            job.PassGate.Release();
        }

        if (!job.Passable.TryGetValue(stepIndex, out var running) || job.Snapshot.Steps.First(s => s.Index == stepIndex).State != JobState.Running)
            throw ApiException.InvalidState(Messages.Jobs_Pass_NotPassable);
        // Marked skipped BEFORE stopping the task: the step then ignores the outcome of its task (no failure, no next attempt, no restart).
        if (!job.PassedWhileRunning.TryAdd(stepIndex, user))
            throw ApiException.InvalidState(Messages.Jobs_Pass_Already);
        // Step finished in the meantime: the mark would go with it; nothing to skip.
        if (!job.Passable.TryGetValue(stepIndex, out var still) || !ReferenceEquals(still, running))
        {
            job.PassedWhileRunning.TryRemove(stepIndex, out _);
            throw ApiException.InvalidState(Messages.Jobs_Pass_NotPassable);
        }

        // The task re-read now (not before arming); finished (previous attempt, wait between two attempts): only the wait is cut.
        var current = job.Snapshot.Steps.First(s => s.Index == stepIndex);
        var upid = JobPassRules.TaskToStop(current.Upid, current.ProgressUpid);
        var followed = tracker.GetRecent().Where(t => t.Upid == upid).OrderByDescending(t => t.JobId == job.Snapshot.Id).FirstOrDefault();
        if (upid is not null && !JobPassRules.MayStop(followed?.State))
            upid = null;
        // Refused by Proxmox: nothing is skipped, the step continues.
        try
        {
            if (upid is not null && pass.Stop is { } stop)
                await stop(upid, PassContextOf(job, running.Context, user), CancellationToken.None);
        }
        catch
        {
            job.PassedWhileRunning.TryRemove(stepIndex, out _);
            throw;
        }

        await AuditPassAsync(job, user, AuditDetail.Of(nameof(Messages.AuditText_Job_PassRunning), job.Snapshot.Tool, step.Label), true);
        try
        {
            await running.Cancel.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // The step has already finished (its stopped task seen by the tracking): already skipped.
        }

        return job.Snapshot;
    }

    /// <summary>End of a step skipped while running: the VM (or the disk) awaited until settled on its source, then the sentence saying where it
    /// remains.</summary>
    private async Task EndPassedAsync(RunningJob job, int index, JobStepPass pass, JobStepContext context, AppUser by, CancellationToken ct)
    {
        try
        {
            var step = job.Snapshot.Steps.First(s => s.Index == index);
            var place = pass.Settle is { } settle ? await settle(PassContextOf(job, context, by), ct) : await pass.Where(ct);
            var upid = JobPassRules.TaskToStop(step.Upid, step.ProgressUpid);
            var cleaned = upid is not null && pass.Cleaned is { } read && await read(upid, ct);
            var message = F(pass.Kind == JobPassKind.Guest ? Messages.Jobs_Pass_Running_Guest : Messages.Jobs_Pass_Running_Disk,
                by.Email, place.Subject, place.Where) + (cleaned ? Messages.Jobs_Pass_Cleaned : "");
            message = JobPassRules.WithCause(message, step.Manual);
            await NoteAsync(job, index, JobJournalKind.Decision, message);
            await EndStepAsync(job, index, JobState.Skipped, message, passed: true);
        }
        catch (Exception ex)
        {
            if (ex is not (ApiException or OperationCanceledException))
                logger.LogError(ex, "Étape {Index} du job {JobId} : fin d'une étape passée en échec", index, job.Snapshot.Id);
            await EndStepAsync(job, index, JobState.Error, ex.Message);
        }
    }

    private JobPassContext PassContextOf(RunningJob job, JobStepContext context, AppUser by) =>
        new(by, context, (detail, success) => AuditPassAsync(job, by, detail, success));

    private Task AuditPassAsync(RunningJob job, AppUser user, AuditDetail detail, bool success) =>
        audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber, Success = success, Detail = detail
        });
}
