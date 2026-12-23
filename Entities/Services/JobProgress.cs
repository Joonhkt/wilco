using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Overall progress of an operation on several VMs (pure core, tested): the average of its steps, the same for the big bar of the
///     operation page and for the "N %" of My tasks. Step done or failed = 100% (finished, as far as progress goes), running = its
///     fraction read in the Proxmox log (0% if it writes none), waiting or not started = 0%. Never full as long as a step
///     is not finished.
/// </summary>
public static class JobProgress
{
    /// <summary>A running step never counts as a finished step: the last hundredth comes from the state of the step, not from the log.</summary>
    private const double RunningCeiling = 0.99;

    /// <summary>Share of the step in the progress, from 0 to 1; <paramref name="fraction" />: fraction read for a running step, if known.</summary>
    public static double Of(JobStepDto step, double? fraction)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.State switch
        {
            JobState.Ok or JobState.Warning or JobState.Error or JobState.Interrupted => 1,
            JobState.Running or JobState.Waiting => Math.Clamp(fraction ?? 0, 0, RunningCeiling),
            _ => 0
        };
    }

    /// <summary>Overall progress from 0 to 1: average of the steps; <paramref name="stepFraction" /> gives the read fraction of a running step (null: unknown).</summary>
    public static double Overall(JobDto job, Func<JobStepDto, double?>? stepFraction = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Maintenance (subtasks): the average of its subtasks, because their steps are only known when each one starts.
        if (job.Phases.Count > 0)
            return JobStepProgress.Overall(job, stepFraction);
        if (job.Steps.Count == 0)
            return job.IsFinished ? 1 : 0;
        var sum = job.Steps.Sum(s => Of(s, s.State is JobState.Running or JobState.Waiting ? stepFraction?.Invoke(s) : null));
        return Math.Clamp(sum / job.Steps.Count, 0, 1);
    }

    /// <summary>Whole percentage (a half rounds up); 99 at most as long as a step is not finished.</summary>
    public static int Percent(JobDto job, Func<JobStepDto, double?>? stepFraction = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        var percent = (int)Math.Round(Overall(job, stepFraction) * 100, MidpointRounding.AwayFromZero);
        if (job.Phases.Count > 0)
            return job.Phases.All(p => p.State is JobState.Ok or JobState.Warning or JobState.Error or JobState.Interrupted or JobState.Skipped) ? percent : Math.Min(percent, 99);
        var allFinished = job.Steps.All(s => s.State is JobState.Ok or JobState.Warning or JobState.Error or JobState.Interrupted);
        return allFinished || job.Steps.Count == 0 ? percent : Math.Min(percent, 99);
    }

    /// <summary>
    ///     Progress that never goes back (the bar moves forward gradually): the highest already seen, 99% at most as long as
    ///     the operation is not finished (a log that cannot be read for a moment does not make the bar fall back).
    /// </summary>
    public static double Monotone(double current, double previousPeak, bool finished) =>
        finished ? Math.Clamp(current, 0, 1) : Math.Min(Math.Max(Math.Clamp(current, 0, 1), previousPeak), RunningCeiling);
}
