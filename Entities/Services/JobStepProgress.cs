using Entities.Models;

namespace Entities.Services;

/// <summary>Color of the bar of a step: blue when running, green when done, red when failed.</summary>
public enum JobStepTone
{
    Running,
    Done,
    Failed
}

/// <summary>
///     Progress of the bar of each step line of a maintenance (pure core, tested), from 0 to 1. A subtask (Prepare, Evacuate,
///     Update, Reboot, Bring back…) = the average of its steps (<see cref="JobProgress.Of" />), a running step counted at its
///     read fraction (migration of a VM, apt log, Ceph); without a read fraction, 0 then 100% at the end. Never full as long as the subtask
///     is not finished.
/// </summary>
public static class JobStepProgress
{
    private const double RunningCeiling = 0.99;

    /// <summary>
    ///     Progress of an apt update read in its log (<see cref="AptProgressParser" />); null as long as the package total is not read
    ///     ("N upgraded, M newly installed"). 99% at most: the finished step does the rest.
    /// </summary>
    public static double? Apt(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var parser = new AptProgressParser();
        foreach (var line in lines)
            parser.Feed(line);
        return parser.Snapshot() is { Total: > 0 } snapshot ? snapshot.Fraction : null;
    }

    /// <summary>Read fraction of a running step: Ceph ("Ceph healthy" step), apt log (kept output), otherwise that of its Proxmox task; null: unknown.</summary>
    public static double? Fraction(JobStepDto step, double? taskFraction, IReadOnlyList<string>? output)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Recovery is { } recovery)
            return CephRecoveryProgress.Fraction(recovery);
        if (step.Upgrade is { Fraction: { } packages })
            return packages;
        if (step.HasOutput && output is not null && Apt(output) is { } apt)
            return apt;
        return taskFraction;
    }

    /// <summary>Progress of the subtask, from 0 to 1; <paramref name="fractionOf" /> gives the read fraction of a running step.</summary>
    public static double Of(JobPhaseDto phase, IReadOnlyList<JobStepDto> steps, Func<JobStepDto, double?>? fractionOf = null)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(steps);
        // Cut by "Stop" (shown "Interrupted 2 / 3", JobResume.ShownState): the bar stops at the started steps, never full.
        if (JobResume.CutShownDone(phase.State, steps))
            return (double)steps.Count(s => !JobPhases.NeverLaunched(s)) / steps.Count;
        if (phase.State is JobState.Ok or JobState.Warning)
            return 1;
        if (phase.State is JobState.Pending or JobState.Skipped)
            return 0;
        // Skipped steps carry no weight: the subtask does not stay stuck under 100% for a VM left aside.
        var counted = steps.Where(s => s.State != JobState.Skipped).ToList();
        if (counted.Count == 0)
            return phase.State is JobState.Error or JobState.Interrupted ? 1 : 0;
        var mean = counted.Sum(s => JobProgress.Of(s, s.State is JobState.Running or JobState.Waiting ? fractionOf?.Invoke(s) : null)) / counted.Count;
        return phase.State is JobState.Error or JobState.Interrupted ? Math.Clamp(mean, 0, 1) : Math.Clamp(mean, 0, RunningCeiling);
    }

    /// <summary>
    ///     Overall progress of a maintenance: the average of its subtasks weighted by <see cref="JobWeights" /> (a VM move weighs one
    ///     share per VM; a skipped subtask counts as done).
    /// </summary>
    public static double Overall(JobDto job, Func<JobStepDto, double?>? fractionOf = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Phases.Count == 0)
            return job.IsFinished ? 1 : 0;
        var weights = JobWeights.Of(job);
        var sum = job.Phases.Select((p, i) => weights[i] * (p is { State: JobState.Skipped, Planned: true } ? 1 : Of(p, JobPhases.StepsOf(job, p.Index), fractionOf))).Sum();
        return Math.Clamp(sum / weights.Sum(), 0, 1);
    }

    /// <summary>Color of the bar from the state: red when failed or interrupted, green when done (or with a warning), blue otherwise.</summary>
    public static JobStepTone Tone(JobState state) => state switch
    {
        JobState.Error or JobState.Interrupted => JobStepTone.Failed,
        JobState.Ok or JobState.Warning => JobStepTone.Done,
        _ => JobStepTone.Running
    };
}
