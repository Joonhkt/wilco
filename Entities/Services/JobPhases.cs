using Entities.Models;

namespace Entities.Services;

/// <summary>What the job engine does next.</summary>
public enum JobNextKind
{
    /// <summary>Plan (if needed) then run the waiting steps of the subtask <see cref="JobNext.Phase" />.</summary>
    RunPhase,

    /// <summary>Blocking subtask failed: wait for a decision (continue anyway, or stop).</summary>
    AwaitDecision,

    /// <summary>Nothing left to run: the job ends in the state <see cref="JobNext.FinalState" />.</summary>
    Finish
}

/// <summary>Decision of the subtask sequencer.</summary>
public sealed record JobNext(JobNextKind Kind, int Phase = -1, JobState FinalState = JobState.Ok)
{
    public static JobNext Run(int phase) => new(JobNextKind.RunPhase, phase);
    public static JobNext Await(int phase) => new(JobNextKind.AwaitDecision, phase);
    public static JobNext Finish(JobState state) => new(JobNextKind.Finish, FinalState: state);
}

/// <summary>
///     Sequencing of the subtasks of a job (pure core, tested). The subtasks follow one another in order; the state of each one derives from
///     its steps; a failed blocking subtask suspends what follows until a decision ("continue anyway", reserved for admins,
///     or stop); an interruption stops before the next step or subtask. A job without subtasks behaves like one
///     implicit non-blocking subtask (a failed step does not stop the others), as before subtasks.
/// </summary>
public static class JobPhases
{
    /// <summary>Subtasks of the job; for a job without subtasks, the implicit subtask (non-blocking, steps known from the launch).</summary>
    public static IReadOnlyList<JobPhaseDto> Effective(JobDto job) =>
        job.Phases.Count > 0
            ? job.Phases
            : [new JobPhaseDto { Index = 0, Label = job.Title, Planned = true, Blocking = false, Parallelism = job.Parallelism }];

    /// <summary>
    ///     Steps of a subtask, in order. After "Resume", those of the previous pass that the resume has planned again are no longer there
    ///     (<see cref="JobDto.CountedSteps" />): the redone checks replace the old ones ("11 / 11", not "22 / 22" with each
    ///     line twice).
    /// </summary>
    public static IReadOnlyList<JobStepDto> StepsOf(JobDto job, int phase)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.CountedSteps().Where(s => s.Phase == phase).OrderBy(s => s.Index).ToList();
    }

    /// <summary>At least one step of the subtask has failed.</summary>
    public static bool HasFailed(IEnumerable<JobStepDto> steps) => steps.Any(s => s.State == JobState.Error);

    /// <summary>
    ///     State of a subtask from its steps: waiting as long as it is not planned (not started if the job ended
    ///     before), "waiting for a person" if a step waits for an action or if what follows waits for a decision, running as long as a
    ///     step is running or remains to be started, then the outcome of its steps (a skipped step counts neither as a success nor as a failure;
    ///     planned without a step: nothing to do, OK; skipped as a whole, without a step, "skipped as a whole": skipped).
    /// </summary>
    public static JobState PhaseState(JobPhaseDto phase, IReadOnlyCollection<JobStepDto> steps)
    {
        if (phase.AwaitingDecision || steps.Any(s => s.State == JobState.Waiting))
            return JobState.Waiting;
        if (!phase.Planned)
            return phase.State == JobState.Skipped ? JobState.Skipped : JobState.Pending;
        if (steps.Count == 0)
            return phase.State == JobState.Skipped ? JobState.Skipped : JobState.Ok;
        if (steps.Any(s => s.State == JobState.Running))
            return JobState.Running;
        if (steps.Any(s => s.State == JobState.Pending))
            return steps.All(s => s.State == JobState.Pending) ? JobState.Pending : JobState.Running;
        if (steps.All(s => s.State == JobState.Skipped))
            return JobState.Skipped;
        if (!HasFailed(steps) && steps.Any(s => s.State == JobState.Cancelled))
            return JobState.Cancelled;
        return JobRules.FinalState(steps.Where(s => s.State is JobState.Ok or JobState.Warning or JobState.Error).ToList(), cancelled: false);
    }

    /// <summary>
    ///     Step never started because the job ended before it (<see cref="Complete" />, <see cref="JobRules.Interrupt" />): "not
    ///     started" without a start, an end or a reason. A step skipped by a person or by its own choice has an end; one that a
    ///     precondition ruled out or that a resume replaced carries its reason. It does not count in the actions done of its subtask
    ///     (no "Evacuate 4 / 4" after "Stop", without the power-off nor the check of the emptying).
    /// </summary>
    public static bool NeverLaunched(JobStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step is { State: JobState.Skipped, Passed: false, StartedAt: null, EndedAt: null, Manual: null } && string.IsNullOrEmpty(step.Message);
    }

    /// <summary>
    ///     What comes next in the job: the first subtask not planned or that still has steps to start; before it, a failed blocking
    ///     subtask (that nobody made continue) suspends everything; otherwise the end. Interrupted: the end, without starting anything more.
    /// </summary>
    public static JobNext Next(JobDto job, bool cancelled)
    {
        if (cancelled)
            return JobNext.Finish(FinalState(job, cancelled: true));

        foreach (var phase in Effective(job).OrderBy(p => p.Index))
        {
            var steps = StepsOf(job, phase.Index);
            if (!phase.Planned || steps.Any(s => s.State == JobState.Pending))
                return JobNext.Run(phase.Index);
            if (Blocks(phase, steps))
                return JobNext.Await(phase.Index);
        }

        return JobNext.Finish(FinalState(job, cancelled: false));
    }

    /// <summary>
    ///     Final state: "Error" if a blocking subtask failed without the job being made to continue (what follows was not started);
    ///     otherwise "Interrupted" on request; otherwise "Error" for an operation on a single VM stopped by a failure
    ///     (<see cref="JobRules.SingleTargetStopped" />); otherwise the outcome of the steps (OK, partial failures, error).
    /// </summary>
    public static JobState FinalState(JobDto job, bool cancelled)
    {
        if (job.Phases.Count > 0 && job.Phases.Any(p => Blocks(p, StepsOf(job, p.Index))))
            return JobState.Error;
        if (cancelled)
            return JobState.Cancelled;
        if (JobRules.SingleTargetStopped(job))
            return JobState.Error;
        return JobRules.FinalState(job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning or JobState.Error).ToList(), cancelled: false);
    }

    /// <summary>State of a running job: "pending" if a person has to act (manual action, decision), otherwise "running".</summary>
    public static JobState LiveState(JobDto job) =>
        job.Phases.Any(p => p.AwaitingDecision) || job.Steps.Any(s => s.State == JobState.Waiting) ? JobState.Waiting : JobState.Running;

    /// <summary>Recomputes the state of each subtask from its steps, and that of the job if it is still running.</summary>
    public static JobDto Refresh(JobDto job)
    {
        if (job.Phases.Count == 0)
            return job.IsFinished ? job : job with { State = LiveState(job) };
        var phases = job.Phases.Select(p => p with { State = PhaseState(p, StepsOf(job, p.Index)) }).ToList();
        var refreshed = job with { Phases = phases };
        return job.IsFinished ? refreshed : refreshed with { State = LiveState(refreshed) };
    }

    /// <summary>
    ///     Job finished: steps never started "not started", subtasks never planned "not started", states recomputed, final state
    ///     and end date set.
    /// </summary>
    public static JobDto Complete(JobDto job, JobState state, DateTimeOffset now)
    {
        var steps = job.Steps.Select(s => s.State == JobState.Pending ? s with { State = JobState.Skipped } : s).ToList();
        var phases = job.Phases.Select(p => p.Planned ? p with { AwaitingDecision = false } : p with { State = JobState.Skipped }).ToList();
        var done = job with { Steps = steps, Phases = phases, State = state, EndedAt = job.EndedAt ?? now };
        return done with
        {
            Phases = done.Phases.Select(p => p with
            {
                State = PhaseState(p, StepsOf(done, p.Index)),
                EndedAt = p.EndedAt ?? (p.Planned ? now : null)
            }).ToList()
        };
    }

    /// <summary>Running subtask (or waiting for a person), otherwise the next one to start; null for a job without subtasks or finished.</summary>
    public static JobPhaseDto? Current(JobDto job)
    {
        if (job.Phases.Count == 0 || job.IsFinished)
            return null;
        return job.Phases.OrderBy(p => p.Index)
            .FirstOrDefault(p => PhaseState(p, StepsOf(job, p.Index)) is JobState.Running or JobState.Waiting or JobState.Pending);
    }

    /// <summary>
    ///     Subtasks carried through to their end (OK, warning or failure); a subtask never started or cancelled is not one, nor one that
    ///     "Stop" cut (<see cref="JobResume.CutShownDone" />, shown "Interrupted" in the tree, counted by <see cref="JobRules.InterruptedPhases" />).
    /// </summary>
    public static int DoneCount(JobDto job) =>
        job.Phases.Count(p => StepsOf(job, p.Index) is var steps && PhaseState(p, steps) is var state
                              && (state is JobState.Ok or JobState.Warning or JobState.Error && !JobResume.CutShownDone(state, steps) || PassedAtItsTurn(p, steps)));

    /// <summary>
    ///     Steps of the subtask shown as soon as it has some: a "by hand" subtask carries its go-ahead before being planned
    ///     (<see cref="JobPhaseDto.Planned" /> set after the go-ahead), and this go-ahead must be visible to be given.
    /// </summary>
    public static bool ShowSteps(JobPhaseDto phase, IReadOnlyCollection<JobStepDto> steps) => phase.Planned || steps.Count > 0;

    /// <summary>
    ///     Subtask skipped as a whole (the engine judges it useless before computing it): planned without a step, marked skipped (useless action on this server,
    ///     server already up to date). It counts as done; a subtask never started (job finished before) is not one.
    /// </summary>
    public static bool PassedAtItsTurn(JobPhaseDto phase, IReadOnlyCollection<JobStepDto> steps) =>
        phase.Planned && steps.Count == 0 && phase.State == JobState.Skipped;

    /// <summary>
    ///     Label of a subtask under its group: without the group name at the head ("pve1: Evacuate" → "Evacuate"); as is without a group.
    /// </summary>
    public static string ShortLabel(JobPhaseDto phase)
    {
        ArgumentNullException.ThrowIfNull(phase);
        if (string.IsNullOrEmpty(phase.Group) || !phase.Label.StartsWith(phase.Group, StringComparison.Ordinal))
            return phase.Label;
        var rest = phase.Label[phase.Group.Length..].TrimStart(' ', ':', '\u00A0', '\u202F');
        return rest.Length == 0 ? phase.Label : rest;
    }

    /// <summary>
    ///     Group of a zone of "Zone by zone" ("zone: n1, n2") rather than of a server: its subtasks carry the name of their server
    ///     or of the zone, never the group title at the head (those of a server start with its name).
    /// </summary>
    public static bool IsZoneGroup(string group, IReadOnlyList<JobPhaseDto> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        return phases.Count > 0 && !phases[0].Label.StartsWith(group, StringComparison.Ordinal);
    }

    /// <summary>Groups of the subtasks in order (servers of a cluster maintenance), each with its subtasks; empty without a group.</summary>
    public static IReadOnlyList<(string Group, IReadOnlyList<JobPhaseDto> Phases)> Groups(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var result = new List<(string, IReadOnlyList<JobPhaseDto>)>();
        foreach (var phase in job.Phases.OrderBy(p => p.Index).Where(p => !string.IsNullOrEmpty(p.Group)))
        {
            if (result.Count > 0 && result[^1].Item1 == phase.Group)
                ((List<JobPhaseDto>)result[^1].Item2).Add(phase);
            else
                result.Add((phase.Group!, new List<JobPhaseDto> { phase }));
        }

        return result;
    }

    /// <summary>
    ///     State of a group (a server) from its subtasks: a person awaited, running (started, not finished), upcoming, then the outcome
    ///     (error, warning); skipped if everything that follows its first subtask was (server up to date), otherwise OK.
    /// </summary>
    public static JobState GroupState(JobDto job, IReadOnlyList<JobPhaseDto> phases)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(phases);
        var states = phases.Select(p => PhaseState(p, StepsOf(job, p.Index))).ToList();
        if (states.Count == 0)
            return JobState.Pending;
        if (states.Contains(JobState.Waiting))
            return JobState.Waiting;
        if (states.Contains(JobState.Running))
            return JobState.Running;
        if (states.All(s => s == JobState.Pending))
            return JobState.Pending;
        if (states.Contains(JobState.Pending) && !job.IsFinished)
            return JobState.Running;
        if (states.Contains(JobState.Error))
            return JobState.Error;
        if (states.Contains(JobState.Cancelled))
            return JobState.Cancelled;
        if (states.Contains(JobState.Warning))
            return JobState.Warning;
        return states.Count > 1 && states.Skip(1).All(s => s == JobState.Skipped) || states.All(s => s == JobState.Skipped) ? JobState.Skipped : JobState.Ok;
    }

    /// <summary>
    ///     Displayed progress "X / Y": finished subtasks out of subtasks for a job that has some, finished steps out of steps otherwise.
    ///     Once the job is finished, a failure or a step skipped by a person is no longer counted as done ("1/2 · 1 failed", never "2/2").
    /// </summary>
    public static (int Done, int Total) Progress(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Phases.Count == 0)
            return (job.Done - (job.IsFinished ? job.Failed + JobRules.Passed(job) : 0), job.StepTotal);
        var failed = job.IsFinished ? job.Phases.Count(p => PhaseState(p, StepsOf(job, p.Index)) == JobState.Error) : 0;
        return (DoneCount(job) - failed, job.Phases.Count);
    }

    /// <summary>
    ///     Rank shown "X / Y" for a running job: finished subtasks, plus the one running (the 4th running after 3 finished reads "4 / 6",
    ///     like the operations tile); without a running subtask or without subtasks, like <see cref="Progress" />.
    /// </summary>
    public static (int Position, int Total) RunningPosition(JobDto job)
    {
        var (done, total) = Progress(job);
        var running = job.Phases.Count > 0 && Current(job) is { } current && PhaseState(current, StepsOf(job, current.Index)) == JobState.Running;
        return (running ? Math.Min(done + 1, total) : done, total);
    }

    /// <summary>Step that waits for a manual action, the first one if there are several.</summary>
    public static JobStepDto? WaitingStep(JobDto job) => job.Steps.OrderBy(s => s.Index).FirstOrDefault(s => s.State == JobState.Waiting && s.Manual is not null);

    /// <summary>Failed blocking subtask whose follow-up waits for a decision.</summary>
    public static JobPhaseDto? AwaitingDecision(JobDto job) => job.Phases.FirstOrDefault(p => p.AwaitingDecision);

    private static bool Blocks(JobPhaseDto phase, IReadOnlyList<JobStepDto> steps) => phase.Blocking && phase.ContinuedBy is null && HasFailed(steps);
}
