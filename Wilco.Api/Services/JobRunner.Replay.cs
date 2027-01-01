using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>"Fixed, try again": a failed blocking subtask replays its failed steps, then the rest resumes.</summary>
internal sealed partial class JobRunner
{
    public async Task<JobDto> RetryPhaseAsync(string id, AppUser user)
    {
        var job = Live(id);
        if (await SettledReplayAsync(job))
            return job.Snapshot;
        var phase = JobPhases.AwaitingDecision(job.Snapshot);
        if (phase is null || job.Decision is null)
            throw ApiException.InvalidState(Messages.SousTaches_Decision_NotWaiting);
        if (job.Cancellation.IsCancellationRequested)
            throw ApiException.InvalidState(Messages.Jobs_Retry_Interrupted);
        var replay = JobReplayRules.StepsToReplay(JobPhases.StepsOf(job.Snapshot, phase.Index), job.StepDefs);
        if (replay.Count == 0)
            throw ApiException.InvalidState(F(Messages.Jobs_RetryPhase_Nothing, phase.Label));
        await EnsureResolverArmedAsync(job, user, AuditDetail.Of(nameof(Messages.Jobs_Audit_Replay), phase.Label));
        if (job.TryStartRetry(needsDecision: true) is not { } taken)
            throw ApiException.InvalidState(Messages.SousTaches_Decision_NotWaiting);
        if (!taken)
            throw ApiException.Conflict(Messages.Jobs_Retry_Busy);

        try
        {
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_RetryPhase), job.Snapshot.Tool, phase.Label, replay.Count)
            });
            foreach (var index in replay)
                await NoteAsync(job, index, JobJournalKind.Decision, F(Messages.Journal_RetriedPhase, user.Email));
            await UpdateAsync(job, current => current with
            {
                Steps = current.Steps.Select(s => replay.Contains(s.Index)
                    ? s with { State = JobState.Pending, CanRetry = false, StartedAt = null, EndedAt = null, Message = null, Manual = null, Watch = null, Recovery = null, Upgrade = null, Return = null }
                    : s).ToList(),
                Phases = current.Phases.Select(p => p.Index == phase.Index ? p with { Message = null, EndedAt = null } : p).ToList()
            });
        }
        catch
        {
            Interlocked.Exchange(ref job.Retrying, 0);
            throw;
        }

        // The rights of the person who started the job, as for a retried step: this request will be over, its steps must not read everything.
        var launcher = job.Launcher ?? access?.Current;
        job.Replay = Task.Run(() => AsLauncherAsync(launcher, () => ReplayPhaseAsync(job, phase.Index, user)));
        return job.Snapshot;
    }

    /// <summary>
    ///     Previous retry that finished its steps (nothing left "to start", "running" or "pending": the screen already offers "Fixed,
    ///     try again" and "Continue anyway") but is still writing the end of its subtask (audit, database, slow under load): awaited, so that
    ///     a click at that moment is never refused as "already retried", the job being left suspended. A retry with a step still
    ///     running is not awaited (refusal "already retried", as before). The wait never throws the retry's error (logged by the retry);
    ///     true: the awaited retry lifted the decision, the job resumed.
    /// </summary>
    private static async Task<bool> SettledReplayAsync(RunningJob job)
    {
        if (Volatile.Read(ref job.Retrying) == 0 || job.Replay is not { IsCompleted: false } replay
            || job.Snapshot.Steps.Any(s => s.State is JobState.Pending or JobState.Running or JobState.Waiting))
            return false;
        await replay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        // The awaited retry lifted the decision (the job resumed): the click has no purpose any more, it answers with the job state, never an error.
        return JobPhases.AwaitingDecision(job.Snapshot) is null;
    }

    /// <summary>
    ///     Subtask replayed under the job's ID and arming: its steps reset to "to start" run again as at their turn (precondition alone,
    ///     end check after the others); nothing blocking left, the rest resumes (without "continue anyway"), otherwise the job stays
    ///     suspended on it.
    /// </summary>
    private async Task ReplayPhaseAsync(RunningJob job, int phase, AppUser user)
    {
        OperationScope.Current = job.Snapshot.OperationNumber;
        using var armingScope = arming.EnterJob(job.Snapshot.Id);
        try
        {
            await RunPhaseAsync(job, phase);
            if (JobPhases.Next(job.Snapshot, cancelled: false).Kind != JobNextKind.AwaitDecision && job.Decision is { } decision)
            {
                job.ClearedByRetry = true;
                decision.TrySetResult(user);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} : sous-tâche {Phase} rejouée, échec inattendu", job.Snapshot.Id, phase);
        }
        finally
        {
            Interlocked.Exchange(ref job.Retrying, 0);
        }
    }
}
