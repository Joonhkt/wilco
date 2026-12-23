using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Resume of a job made of subtasks stopped before the end (interrupted, API restart, failure), from its page (pure core, tested):
///     the successful subtasks stay, the first one that is not and the following ones start again; the number and the requester do not change,
///     the person who resumes is noted next to them.
/// </summary>
public static class JobResume
{
    /// <summary>
    ///     Subtasks of the kept job and those rebuilt for the resume: same labels, in the same order, in at least one language
    ///     (<paramref name="labels" /> is rendered in each one: the one that wrote the job reads back its labels as they are, the person who
    ///     resumes may read another one).
    /// </summary>
    public static bool SamePhases(JobDto stored, Func<IEnumerable<string>> labels)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(labels);
        return LanguageScope.InAnyLanguage(() => stored.Phases.Select(p => p.Label).SequenceEqual(labels(), StringComparer.Ordinal));
    }

    /// <summary>
    ///     States of a job finished before the end, which can be resumed. "Partial failures" too: the job went on despite a failed action,
    ///     the resume starts again from that action (<see cref="FirstToRedo" />).
    /// </summary>
    public static bool ResumableState(JobState state) => state is JobState.Interrupted or JobState.Cancelled or JobState.Error or JobState.Warning;

    /// <summary>
    ///     Subtask carried through to its end: planned, no step failed or interrupted, successful (with or without warnings), or skipped as
    ///     a whole (useless action on this server).
    /// </summary>
    public static bool PhaseDone(JobPhaseDto phase, IReadOnlyCollection<JobStepDto> steps) =>
        JobPhases.PassedAtItsTurn(phase, steps)
        || (phase.Planned && !steps.Any(s => s.State is JobState.Error or JobState.Cancelled)
                          && JobPhases.PhaseState(phase, steps) is JobState.Ok or JobState.Warning);

    /// <summary>
    ///     Subtask cut by the end of the job: one of its steps was never started (<see cref="JobPhases.NeverLaunched" />). It is not
    ///     finished, even if its started steps succeeded: "Stop" during Evacuate leaves the power-off and the check of the emptying to be done
    ///     ("Redo Evacuate"). A finished subtask has none: the next one only starts once
    ///     all its steps have been started (<see cref="JobPhases.Next" />).
    /// </summary>
    public static bool PhaseCut(IReadOnlyCollection<JobStepDto> steps) => steps.Any(JobPhases.NeverLaunched);

    /// <summary>
    ///     Displayed state of a subtask: "Interrupted" when it was cut (<see cref="PhaseCut" />) although its started steps
    ///     succeeded, never "OK" (no Evacuate "OK" after "Stop" when the power-off and the check of the emptying were never started).
    ///     The job header follows the same rule (<see cref="CutShownDone" />): this subtask is not counted as finished, it is "interrupted".
    /// </summary>
    public static JobState ShownState(JobPhaseDto phase, IReadOnlyCollection<JobStepDto> steps)
    {
        ArgumentNullException.ThrowIfNull(phase);
        return CutShownDone(phase.State, steps) ? JobState.Cancelled : phase.State;
    }

    /// <summary>
    ///     Successful subtask (OK or warning) but cut (<see cref="PhaseCut" />): the tree shows it "Interrupted" (<see cref="ShownState" />) and the header
    ///     counts it "interrupted", neither finished nor "not started". Single source for both.
    /// </summary>
    public static bool CutShownDone(JobState state, IReadOnlyCollection<JobStepDto> steps) => state is JobState.Ok or JobState.Warning && PhaseCut(steps);

    /// <summary>
    ///     First subtask to redo, null if all succeeded (or job without subtasks): the first one not carried through to its end, or cut
    ///     (<see cref="PhaseCut" />); "Resume at Bring back" when Evacuate had finished, "Evacuate" redone when it was cut.
    /// </summary>
    public static int? FirstToRedo(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Phases.OrderBy(p => p.Index).FirstOrDefault(p => JobPhases.StepsOf(job, p.Index) is var steps && (!PhaseDone(p, steps) || PhaseCut(steps)))?.Index;
    }

    /// <summary>
    ///     Job that went all the way: successful, or "With warnings" without any failed action (warnings and
    ///     actions skipped by a person only); nothing to resume, the API refuses the resume.
    /// </summary>
    public static bool RanToEnd(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.IsFinished && (job.State == JobState.Ok || (job.State == JobState.Warning && !JobPhases.HasFailed(job.CountedSteps())));
    }

    /// <summary>The job can be resumed: finished before the end, what it takes to start it again kept, at least one subtask to redo.</summary>
    public static bool CanResume(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.IsFinished && ResumableState(job.State) && !RanToEnd(job) && job.Resumable && FirstToRedo(job) is not null;
    }

    /// <summary>
    ///     Job ready to start again: running, without an end; the subtasks from the first one to redo, set back to be planned; their unsuccessful
    ///     steps kept in the history, "not started" with the reason (their successful steps stay as they are).
    ///     <paramref name="alsoRedo" />: earlier subtasks redone too (checks of a maintenance: never the previous ones).
    /// </summary>
    public static JobDto Prepare(JobDto job, string resumedBy, DateTimeOffset now, IReadOnlyCollection<int>? alsoRedo = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (FirstToRedo(job) is not { } first)
            return job;
        // All the steps of the redone subtasks are marked (the successful ones keep their state): the subtask plans its own again,
        // a single pass counts in the totals (JobDto.CountedSteps).
        bool Redone(int phase) => phase >= first || alsoRedo?.Contains(phase) == true;
        var steps = job.Steps.Select(s => !Redone(s.Phase) ? s
            : s.State is not (JobState.Ok or JobState.Warning or JobState.Skipped)
                ? s with { State = JobState.Skipped, Message = Messages.Jobs_StepResumed, Watch = null, Resumed = true }
                : s with { Resumed = true }).ToList();
        var phases = job.Phases.Select(p => Redone(p.Index)
            ? p with
            {
                State = JobState.Pending, Planned = false, AwaitingDecision = false, ContinuedBy = null, Message = null, StartedAt = null, EndedAt = null
            }
            : p).ToList();
        return job with { State = JobState.Running, EndedAt = null, Steps = steps, Phases = phases, ResumedBy = resumedBy, ResumedAt = now };
    }
}
