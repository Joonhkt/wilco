using Entities.Settings;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Manual actions and waits for a person: instruction, re-read observation, maximum wait.</summary>
internal sealed partial class JobRunner
{
    /// <summary>
    ///     Manual action: the step goes "pending" with its instruction, the requester is notified, then the job waits for "Done"
    ///     (step OK, possible verification), "Skip" (step not started) or, if the action can be observed, for the application to see it done
    ///     (step OK, "observed by the application"); a job interruption ends the wait.
    /// </summary>
    private async Task RunManualAsync(RunningJob job, int index, JobStep step, JobManualAction action)
    {
        var waiter = new TaskCompletionSource<(JobManualResolution Resolution, AppUser By)>(TaskCreationOptions.RunContinuationsAsynchronously);
        job.Manual[index] = waiter;
        if (action is { Detect: { } seen, DoneMustBeSeen: true })
            job.ManualDetect[index] = seen;
        if (action.NotYet is { } notYet)
            job.ManualNotYet[index] = notYet;
        var manual = new JobManualActionDto
        {
            Instruction = action.Instruction, Command = action.Command, Context = action.Context, CanSkip = action.CanSkip, Detects = action.Detect is not null,
            Gate = action.Gate, RequestedAt = time.GetUtcNow()
        };
        var waiting = await UpdateStepAsync(job, index, s => s with { State = JobState.Waiting, Manual = manual, Message = action.Instruction });
        await PersistOutputAsync(job, index);
        // Always audited, job with subtasks or not (HA maintenance at the head of Evacuate and Reintegrate): the answer is, through ResolveManualAsync.
        await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
        {
            EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualRequested), job.Snapshot.Tool, waiting.Label, action.Instruction)
        });
        await NotifyRequesterAsync(job, () => new NotificationText(
            F(Messages.SousTaches_Notify_ManualSubject, job.Snapshot.Title),
            F(Messages.SousTaches_Notify_ManualBody, job.Snapshot.Title, job.Snapshot.DatacenterName, action.Instruction,
                action.Command ?? "—")));
        using var detection = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token);
        var over = false;
        var detecting = action.Detect is { } detect ? DetectAsync(job, index, waiter, detect, detection.Token) : Task.CompletedTask;
        try
        {
            var (resolution, by) = await WaitForPersonAsync(job, waiter.Task);
            over = true;
            var detected = resolution == JobManualResolution.Detected;
            var resolved = manual with { Resolution = resolution, ResolvedBy = detected ? null : by.Email, ResolvedAt = time.GetUtcNow() };
            if (resolution == JobManualResolution.Skipped)
            {
                await EndStepAsync(job, index, JobState.Skipped, F(Messages.SousTaches_Manual_SkippedBy, by.Email), resolved);
                return;
            }

            if (detected)
            {
                // Observation by the application: audited like an answer (under the identity of the job requester, who started the wait).
                await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
                {
                    EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
                    Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualObserved), job.Snapshot.Tool, job.Snapshot.Steps.FirstOrDefault(s => s.Index == index)?.Label)
                });
            }

            // The instruction is over: followed again while the step goes on, it would undo what is being done.
            var answered = detected ? Messages.SousTaches_Manual_Detected : F(Messages.SousTaches_Manual_DoneBy, by.Email);
            await UpdateStepAsync(job, index, s => s with { State = JobState.Running, Manual = resolved, Message = answered });
            if (step.OnSuccess is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.StepMaxHours))));
                await step.OnSuccess(timeout.Token);
            }

            await EndStepAsync(job, index, JobState.Ok, answered, resolved);
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested)
        {
            // Answered already: it was no longer waiting for this action.
            await EndStepAsync(job, index, JobState.Cancelled, over && !job.WaitTimedOut ? Messages.SousTaches_Manual_CancelledAfter : WaitEndedMessage(job));
        }
        catch (Exception ex)
        {
            if (ex is not (ApiException or OperationCanceledException))
                logger.LogError(ex, "Étape {Index} du job {JobId} : vérification après l'action manuelle en échec", index, job.Snapshot.Id);
            await EndStepAsync(job, index, JobState.Error, ex.Message);
        }
        finally
        {
            job.Manual.TryRemove(index, out _);
            job.ManualDetect.TryRemove(index, out _);
            job.ManualNotYet.TryRemove(index, out _);
            await detection.CancelAsync();
            await detecting;
        }
    }

    /// <summary>
    ///     Multiple-choice question asked by a step that then continues according to the answer (<see cref="JobStepContext.AskAsync" />): like a
    ///     manual action (step "pending", requester notified, request and answer audited), but the step does not end: it resumes
    ///     with the id of the choice. A job interruption (or the maximum wait) raises the cancellation.
    /// </summary>
    private async Task<string> AskAsync(RunningJob job, int index, JobManualAction action, StepBudget budget, Action<AppUser?> answeredBy)
    {
        // Never a question without an action: without a choice, nobody could answer it.
        if (!JobQuestionRules.HasAnswers(action.Choices))
            throw new ArgumentException("A job question needs at least one choice.", nameof(action));
        var waiter = new TaskCompletionSource<(JobManualResolution Resolution, AppUser By)>(TaskCreationOptions.RunContinuationsAsynchronously);
        job.Manual[index] = waiter;
        if (action.ChoiceRoles is { } roles)
            job.ManualRoles[index] = roles;
        var asked = time.GetUtcNow();
        var manual = new JobManualActionDto
        {
            Instruction = action.Instruction, Command = action.Command, Context = action.Context, CanSkip = false, Choices = action.Choices,
            RequestedAt = asked, DefaultChoice = action.DefaultChoice,
            DefaultAt = action.DefaultChoice is null ? null : asked + (action.DefaultAfter ?? MaxWait)
        };
        try
        {
            var waiting = await UpdateStepAsync(job, index, s => s with { State = JobState.Waiting, Manual = manual, Message = action.Instruction });
            await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
            {
                EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualRequested), job.Snapshot.Tool, waiting.Label, action.Instruction)
            });
            await NotifyRequesterAsync(job, () => new NotificationText(
                F(Messages.SousTaches_Notify_ManualSubject, job.Snapshot.Title),
                F(Messages.SousTaches_Notify_ManualBody, job.Snapshot.Title, job.Snapshot.DatacenterName, action.Instruction,
                    string.Join(" / ", action.Choices.Select(c => c.Label)))));
            // Default choice: retained at the end of its wait (that of the question, otherwise the maximum wait), without interrupting the job.
            var defaulted = false;
            AppUser by;
            budget.Pause();
            try
            {
                (_, by) = await WaitForPersonAsync(job, waiter.Task, action.DefaultChoice is null ? null : () =>
                {
                    var taken = TakeDefault(waiter, job.User);
                    defaulted = taken.Defaulted;
                    return taken.Answer;
                }, action.DefaultChoice is null ? null : action.DefaultAfter);
            }
            finally
            {
                budget.Resume();
            }

            job.ManualChoice.TryRemove(index, out var choice);
            choice = defaulted ? action.DefaultChoice : choice;
            choice ??= action.Choices[^1].Id;
            if (defaulted)
            {
                var label = action.Choices.FirstOrDefault(c => c.Id == choice)?.Label ?? choice;
                await audit.LogAsync(job.User, AuditActions.RunTool, AuditEntityTypes.Job, job.Snapshot.Id, new AuditContext
                {
                    EntityName = job.Snapshot.Title, Datacenter = job.Datacenter, OperationNumber = job.Snapshot.OperationNumber,
                    Detail = AuditDetail.Of(nameof(Messages.AuditText_Job_ManualDefault), job.Snapshot.Tool, waiting.Label, label)
                });
                action.OnDefaulted?.Invoke();
            }

            await UpdateStepAsync(job, index, s => s with
            {
                State = JobState.Running,
                Manual = manual with { Resolution = JobManualResolution.Done, ResolvedBy = defaulted ? null : by.Email, ResolvedAt = time.GetUtcNow(), Choice = choice }
            });
            // The question and the answer (who, which option) stay in the log through the JobJournal.OfManual line; the answer is audited by ResolveManualAsync.
            answeredBy(defaulted ? null : by);
            return choice;
        }
        finally
        {
            job.Manual.TryRemove(index, out _);
            job.ManualRoles.TryRemove(index, out _);
        }
    }

    /// <summary>
    ///     Question timeout expired: the default choice is retained by reserving the answer under the same lock as
    ///     <see cref="ResolveManualAsync" />. If a person answered in the meantime, their answer counts, not the default.
    /// </summary>
    internal static ((JobManualResolution Resolution, AppUser By) Answer, bool Defaulted) TakeDefault(
        TaskCompletionSource<(JobManualResolution Resolution, AppUser By)> waiter, AppUser owner)
    {
        lock (waiter)
        {
            if (waiter.TrySetResult((JobManualResolution.Done, owner)))
                return ((JobManualResolution.Done, owner), true);
            return (waiter.Task.Result, false);
        }
    }

    /// <summary>Observation re-read once ("Done"); a failed reading counts as "nothing observed".</summary>
    private async Task<bool> SeenAsync(RunningJob job, int index, Func<CancellationToken, Task<bool>> detect)
    {
        try
        {
            return await detect(job.Cancellation.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Étape {Index} du job {JobId} : constat de l'action manuelle illisible", index, job.Snapshot.Id);
            return false;
        }
    }

    /// <summary>
    ///     Observation of a manual action during its wait: re-read at the interval "maintenance.attente.intervalle"; true, the wait ends
    ///     as on an answer ("observed by the application"). A failed reading counts as "not yet"; an answer from a
    ///     person or the job interruption stops the re-reading.
    /// </summary>
    private async Task DetectAsync(RunningJob job, int index, TaskCompletionSource<(JobManualResolution Resolution, AppUser By)> waiter,
        Func<CancellationToken, Task<bool>> detect, CancellationToken ct)
    {
        try
        {
            while (!waiter.Task.IsCompleted)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
                bool seen;
                try
                {
                    seen = await detect(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Étape {Index} du job {JobId} : constat de l'action manuelle illisible", index, job.Snapshot.Id);
                    seen = false;
                }

                if (seen && waiter.TrySetResult((JobManualResolution.Detected, job.User)))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
            // Answer from a person, or job interrupted.
        }
    }

    /// <summary>
    ///     Waits for a person (manual action, decision); the arming kept by the job holds, a job interruption ends it. Beyond
    ///     the configured maximum wait ("jobs.attente.duree-max"), the job is interrupted: an arming is not kept forever; except with
    ///     <c>timedOut</c>: its answer is retained (default choice of a question), after <c>after</c> if the question has its
    ///     own wait ("maintenance.question.attente").
    /// </summary>
    private async Task<T> WaitForPersonAsync<T>(RunningJob job, Task<T> wait, Func<T>? timedOut = null, TimeSpan? after = null)
    {
        var deadline = time.GetUtcNow() + (timedOut is null ? MaxWait : after ?? MaxWait);
        while (true)
        {
            var tick = Task.Delay(WaitTick, time, job.Cancellation.Token);
            if (await Task.WhenAny(wait, tick) == wait)
                return await wait;
            job.Cancellation.Token.ThrowIfCancellationRequested();
            if (time.GetUtcNow() >= deadline)
            {
                if (timedOut is not null)
                    return timedOut();
                job.WaitTimedOut = true;
                await job.Cancellation.CancelAsync();
                job.Cancellation.Token.ThrowIfCancellationRequested();
            }
        }
    }

    /// <summary>Maximum wait for a person ("jobs.attente.duree-max").</summary>
    private TimeSpan MaxWait => TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.WaitMaxHours)));

    /// <summary>Re-read pace of a wait (interruption, maximum wait): a third of the configured arming duration, at most one minute.</summary>
    private TimeSpan WaitTick => TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(SecuritySettings.ArmingMinutes) * 60 / 3, 5, 60));

    /// <summary>Message of a wait ended by the job interruption: on request, or for lack of an answer in time.</summary>
    private string WaitEndedMessage(RunningJob job) => job.WaitTimedOut
        ? F(Messages.SousTaches_Wait_TimedOut, Math.Max(1, settings.GetInteger(MaintenanceSettings.WaitMaxHours)))
        : Messages.SousTaches_Manual_Cancelled;
}
