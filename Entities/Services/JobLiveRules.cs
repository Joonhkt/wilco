using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Progress of a running job, as My tasks shows it (Jobs tab of the Tasks page): the estimated remaining time (that of the
///     Proxmox task read in its log, otherwise the pace of the steps already done) and the done share (finished steps out of the total).
/// </summary>
public static class JobLiveRules
{
    /// <summary>
    ///     Estimated remaining time: that of the log of the running task (<paramref name="progress" />); otherwise, for a job of a bulk
    ///     action, the estimated end of <see cref="BulkJobRules.EstimatedEnd" />; otherwise the average pace of the finished steps applied to
    ///     the remaining ones. Null: nothing to estimate (no finished step, finished job, single step).
    /// </summary>
    public static TimeSpan? Remaining(JobDto job, TaskProgress? progress, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.IsFinished)
            return null;
        if (progress?.Remaining is { } fromLog)
            return fromLog;
        if (BulkJobRules.IsBulk(job))
            return BulkJobRules.EstimatedEnd(job, now) is { } end ? Max(end - now) : null;
        var total = job.StepTotal;
        var done = job.Done;
        var elapsed = now - job.StartedAt;
        return done > 0 && done < total && elapsed > TimeSpan.Zero ? elapsed / done * (total - done) : null;
    }

    /// <summary>Done share, from 0 to 1: finished steps out of the total; null without a known step.</summary>
    public static double? StepFraction(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.StepTotal == 0 ? null : Math.Clamp(job.Done / (double)job.StepTotal, 0, 1);
    }

    private static TimeSpan Max(TimeSpan span) => span < TimeSpan.Zero ? TimeSpan.Zero : span;
}
