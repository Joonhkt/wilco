using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Subtasks: progress, green light, steps computed at start, end and decision after a blocking failure.</summary>
internal sealed partial class JobRunner
{
    private async Task RunPhaseAsync(RunningJob job, int phase)
    {
        var flat = job.Snapshot.Phases.Count == 0;
        if (!flat && !job.Snapshot.Phases[phase].Planned)
        {
            // Skipped at its turn (action useless on this server…): nothing started, neither green light nor step.
            if (job.Definitions[phase].SkipIf is { } skip && skip(job.Snapshot))
            {
                var now = time.GetUtcNow();
                await UpdatePhaseAsync(job, phase, p => p with { Planned = true, State = JobState.Skipped, StartedAt = now, EndedAt = now });
                return;
            }

            // "By hand" step: the green light first; refused (interruption, wait too long), the subtask stops there.
            if (job.Definitions[phase].Gate is { } approval && !await PassGateAsync(job, phase, approval))
            {
                await EndPhaseAsync(job, phase);
                return;
            }

            await PlanPhaseAsync(job, phase);
        }

        var pending = job.Snapshot.Steps.Where(s => s.Phase == phase && s.State == JobState.Pending).Select(s => s.Index).ToList();
        var parallelism = flat ? job.Snapshot.Parallelism : job.Snapshot.Phases[phase].Parallelism;
        using var gate = new SemaphoreSlim(parallelism);
        var running = new List<Task>();
        JobStepDto? failedGuard = null;
        foreach (var index in pending.Where(i => !job.StepDefs[i].Closing))
        {
            if (job.StepDefs[index].Guard)
            {
                // Precondition: alone, after the steps already started; on failure, nothing else in the subtask is started (never an update
                // or a restart of a node that is not empty).
                await Task.WhenAll(running);
                running.Clear();
                await RunStepAsync(job, index);
                // Skipped by its own choice ("Do not touch this node"): the rest of the subtask is not started either, without failure;
                // a manual action skipped by a person ("Skip") lets the rest run, as before.
                var guard = job.Snapshot.Steps.First(s => s.Index == index);
                if (guard.State == JobState.Error || (guard.State == JobState.Skipped && job.SkippedByChoice.ContainsKey(index)))
                {
                    failedGuard = guard;
                    break;
                }

                continue;
            }

            try
            {
                await gate.WaitAsync(job.Cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            running.Add(Task.Run(async () =>
            {
                try
                {
                    await RunStepAsync(job, index);
                }
                finally
                {
                    gate.Release();
                }
            }));
        }

        await Task.WhenAll(running);

        // Closing (check, summary): one by one, once all the other steps are finished (except after a failed precondition, unless "always").
        foreach (var index in pending.Where(i => job.StepDefs[i] is { Closing: true } def && (failedGuard is null || def.Always)))
            await RunStepAsync(job, index);

        // Steps left "to start" without interruption: after a failed precondition, not started with the reason; otherwise (a case
        // impossible in principle), not started, so as not to make the sequencer go round in circles.
        if (!job.Cancellation.IsCancellationRequested)
        {
            var reason = failedGuard is null ? null
                : failedGuard.State == JobState.Skipped ? failedGuard.Message
                : F(Messages.SousTaches_GuardFailed, failedGuard.Label);
            foreach (var index in job.Snapshot.Steps.Where(s => s.Phase == phase && s.State == JobState.Pending).Select(s => s.Index).ToList())
                await UpdateStepAsync(job, index, s => s with { State = JobState.Skipped, Message = reason ?? s.Message });
        }

        if (!flat)
            await EndPhaseAsync(job, phase);
    }

    /// <summary>
    ///     Green light of a "by hand" subtask: a manual action added at the head of the subtask (not skippable), awaited; true once
    ///     given. Otherwise the subtask is marked as planned (nothing else will be started in it): refused, the sequencer ends the job; skipped
    ///     ("Skip"), the rest continues.
    /// </summary>
    private async Task<bool> PassGateAsync(RunningJob job, int phase, JobManualAction gate)
    {
        var label = F(Messages.Maintenance_Gate_Label, job.Snapshot.Phases[phase].Label);
        // "Skip" only if the subtask allows it (green light of "Update"): the subtask is then skipped, the rest continues.
        var step = JobStep.ManualAction(label, gate with { Gate = true });
        var index = -1;
        var snapshot = await UpdateAsync(job, current =>
        {
            index = current.Steps.Count;
            job.StepDefs[index] = step;
            return current with { Steps = [.. current.Steps, new JobStepDto { Index = index, Label = label, Phase = phase }] };
        });
        await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
        await RunStepAsync(job, index);
        if (job.Snapshot.Steps.FirstOrDefault(s => s.Index == index) is { State: JobState.Ok })
            return true;
        await UpdatePhaseAsync(job, phase, p => p with { Planned = true, StartedAt = p.StartedAt ?? time.GetUtcNow() });
        return false;
    }

    /// <summary>Steps of the subtask computed now (current state), added to the job and written to the database.</summary>
    private async Task PlanPhaseAsync(RunningJob job, int phase)
    {
        var label = job.Snapshot.Phases[phase].Label;
        await UpdatePhaseAsync(job, phase, p => p with { StartedAt = time.GetUtcNow() });
        await AuditPhasedAsync(job, AuditDetail.Of(nameof(Messages.AuditText_Phase_Start), label), success: true);

        IReadOnlyList<JobStep> steps;
        try
        {
            steps = await job.Definitions[phase].Plan(CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (ex is not (ApiException or OperationCanceledException))
                logger.LogError(ex, "Sous-tâche « {Phase} » du job {JobId} : calcul des étapes en échec", label, job.Snapshot.Id);
            // Computation failed: a failed step carries the reason, the subtask fails like any other.
            var failure = ex;
            steps = [new JobStep(F(Messages.SousTaches_PlanFailed, label), _ => Task.FromException<string?>(failure)) { NoReplay = true }];
        }

        var snapshot = await UpdateAsync(job, current =>
        {
            var first = current.Steps.Count;
            for (var i = 0; i < steps.Count; i++)
                job.StepDefs[first + i] = steps[i];
            return current with
            {
                Steps = [.. current.Steps, .. steps.Select((s, i) => new JobStepDto { Index = first + i, Label = s.Label, Phase = phase, CanPass = s.Pass is not null, Guest = s.Guest })],
                Phases = current.Phases.Select(p => p.Index == phase ? p with { Planned = true } : p).ToList()
            };
        });
        await PersistAsync(snapshot.Id, ct => WriteAsync(job, () => store.SaveAsync(Latest(job), ct), ct));
    }

    private async Task EndPhaseAsync(RunningJob job, int phase)
    {
        var steps = JobPhases.StepsOf(job.Snapshot, phase);
        var failed = steps.FirstOrDefault(s => s.State == JobState.Error);
        var message = failed is null ? null : Words.Labeled(failed.Label, failed.Message);
        var updated = await UpdatePhaseAsync(job, phase, p => p with { EndedAt = time.GetUtcNow(), Message = message ?? p.Message });
        await AuditPhasedAsync(job,
            AuditDetail.Of(nameof(Messages.AuditText_Phase_End), updated.Label, EndDetail(updated.State, partial: failed is not null, passed: steps.Any(JobRules.WasPassed)))
            + (message is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Parenthesis), message)),
            success: updated.State != JobState.Error && failed is null);
    }

    /// <summary>
    ///     Failed blocking subtask: the rest waits for an admin to make it continue, or for the job to be interrupted; the requester is
    ///     notified. The requester's arming is extended during the wait.
    /// </summary>
    private async Task AwaitDecisionAsync(RunningJob job, int phase)
    {
        var decision = new TaskCompletionSource<AppUser>(TaskCreationOptions.RunContinuationsAsynchronously);
        job.Decision = decision;
        var awaiting = await UpdatePhaseAsync(job, phase, p => p with { AwaitingDecision = true });
        await AuditPhasedAsync(job, AuditDetail.Of(nameof(Messages.AuditText_Phase_Suspended), awaiting.Label), success: false);
        await NotifyRequesterAsync(job, () => new NotificationText(
            F(Messages.SousTaches_Notify_DecisionSubject, job.Snapshot.Title),
            F(Messages.SousTaches_Notify_DecisionBody, awaiting.Label, job.Snapshot.Title, job.Snapshot.DatacenterName,
                awaiting.Message ?? "?")));
        try
        {
            var by = await WaitForPersonAsync(job, decision.Task);
            // Blocking lifted by a step retried successfully: nobody made it continue despite the failure.
            var cleared = job.ClearedByRetry;
            job.ClearedByRetry = false;
            await UpdatePhaseAsync(job, phase, p => p with { AwaitingDecision = false, ContinuedBy = cleared ? p.ContinuedBy : by.Email });
        }
        catch (OperationCanceledException)
        {
            await UpdatePhaseAsync(job, phase, p => p with
            {
                AwaitingDecision = false, Message = job.WaitTimedOut ? $"{p.Message} ; {WaitEndedMessage(job)}" : p.Message
            });
        }
        finally
        {
            job.Decision = null;
        }
    }
}
