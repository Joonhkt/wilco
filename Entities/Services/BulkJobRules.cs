using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Counters of a bulk action: VMs done, in progress, failed, waiting (or not started, once the job has finished).</summary>
public sealed record BulkJobFigures(int Done, int Running, int Failed, int Pending, int Total)
{
    /// <summary>VMs that a person skipped: neither done, nor "not started".</summary>
    public int Passed { get; init; }

    /// <summary>Progress from 0 to 100: finished VMs (done, failed or skipped) over the total, rounded down (100% only at the end).</summary>
    public int Percent => Total == 0 ? 100 : (Done + Failed + Passed) * 100 / Total;
}

/// <summary>
///     Bulk action on several VMs (migration, start, HA… from the inventory) seen as a maintenance in progress (pure core, tested):
///     one row in the task banner, a progress page with a global bar, four counters, then the VMs in progress, waiting
///     (locked), failed, and the rest collapsed.
/// </summary>
public static class BulkJobRules
{
    private static readonly HashSet<string> _BulkTools = new(StringComparer.Ordinal)
    {
        ToolIds.Migration, ToolIds.BulkPower, ToolIds.BulkHa, ToolIds.BulkSnapshot, ToolIds.BulkProtection, ToolIds.BulkAgent, ToolIds.BulkGuestPackages,
        ToolIds.PackagesSnapshotDelete
    };

    /// <summary>Job of a bulk action (one step per VM, without subtasks): shown as counters, never VM by VM in the banner.</summary>
    public static bool IsBulk(JobDto? job) => job is { Phases.Count: 0 } && _BulkTools.Contains(job.Tool);

    public static BulkJobFigures Figures(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        int done = 0, running = 0, failed = 0, pending = 0, passed = 0;
        foreach (var step in job.Steps)
        {
            switch (step.State)
            {
                case JobState.Ok or JobState.Warning:
                    done++;
                    break;
                case JobState.Running or JobState.Waiting:
                    running++;
                    break;
                case JobState.Error or JobState.Interrupted:
                    failed++;
                    break;
                case JobState.Skipped when JobRules.WasPassed(step):
                    passed++;
                    break;
                default:
                    pending++;
                    break;
            }
        }

        return new BulkJobFigures(done, running, failed, pending, job.Steps.Count) { Passed = passed };
    }

    /// <summary>VMs in progress, except those waiting on a locked VM.</summary>
    public static IReadOnlyList<JobStepDto> Running(JobDto job) => [.. job.Steps.Where(s => s.State is JobState.Running or JobState.Waiting && s.Watch is null)];

    /// <summary>VMs waiting (locked by another task, a backup…): the step waits then resumes on its own.</summary>
    public static IReadOnlyList<JobStepDto> Waiting(JobDto job) => [.. job.Steps.Where(s => s is { State: JobState.Running, Watch: not null })];

    public static IReadOnlyList<JobStepDto> Failed(JobDto job) => [.. job.Steps.Where(s => s.State is JobState.Error or JobState.Interrupted)];

    /// <summary>The rest, collapsed behind a button: the VMs done, then those waiting for their turn (or not started).</summary>
    public static IReadOnlyList<JobStepDto> Rest(JobDto job) =>
    [
        .. job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning),
        .. job.Steps.Where(s => s.State is JobState.Pending or JobState.Skipped or JobState.Cancelled)
    ];

    /// <summary>"126 done · 4 in progress · 2 failed · 168 waiting": the done ones always, the rest if there are any.</summary>
    public static string Summary(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var f = Figures(job);
        var parts = new List<string> { Words.Format(f.Done, Messages.BulkJob_DoneOne, Messages.BulkJob_DoneMany) };
        if (f.Running > 0)
            parts.Add(F(Messages.BulkJob_Running, f.Running));
        if (f.Failed > 0)
            parts.Add(F(Messages.BulkJob_Failed, f.Failed));
        if (f.Pending > 0)
            parts.Add(PendingLabel(job, f.Pending));
        if (f.Passed > 0)
            parts.Add(Words.N(f.Passed, T("passée"), T("passées")));
        return string.Join(" · ", parts);
    }

    /// <summary>Fourth counter: "waiting" as long as the job runs, "not started" once finished (interrupted).</summary>
    public static string PendingLabel(JobDto job, int count)
    {
        ArgumentNullException.ThrowIfNull(job);
        return !job.IsFinished ? F(Messages.BulkJob_Pending, count)
            : Words.Format(count, Messages.BulkJob_NotLaunchedOne, Messages.BulkJob_NotLaunchedMany);
    }

    /// <summary>
    ///     Estimated end: the average pace since the launch applied to the remaining VMs; null as long as none has finished, or once the job
    ///     is over.
    /// </summary>
    public static DateTimeOffset? EstimatedEnd(JobDto job, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        var f = Figures(job);
        var finished = f.Done + f.Failed + f.Passed;
        if (job.IsFinished || finished >= f.Total)
            return null;
        if (job.Steps.Any(s => s.ExpectedSeconds is not null))
            return ExpectedEnd(job, now);
        if (finished == 0)
            return null;
        var elapsed = now - job.StartedAt;
        return elapsed <= TimeSpan.Zero ? null : now + elapsed / finished * (f.Total - finished);
    }

    // Steps with an expected duration (Windows installation) counted for that duration, from their start; the others at the average time of the
    // other finished steps: the estimated end does not drift from 2 min to 2 h 40 during a long wait.
    private static DateTimeOffset ExpectedEnd(JobDto job, DateTimeOffset now)
    {
        var spentOnExpected = job.Steps.Where(s => s is { ExpectedSeconds: not null, StartedAt: not null })
            .Aggregate(TimeSpan.Zero, (sum, s) => sum + ((s.EndedAt ?? now) - s.StartedAt!.Value));
        var plainDone = job.Steps.Count(s => s.ExpectedSeconds is null && !Open(s));
        var plainAverage = plainDone == 0 ? TimeSpan.Zero : (now - job.StartedAt - spentOnExpected) / plainDone;
        var left = TimeSpan.Zero;
        foreach (var step in job.Steps.Where(Open))
        {
            left += step.ExpectedSeconds is { } seconds
                ? step.StartedAt is { } started ? TimeSpan.FromTicks(Math.Max(0, (started + TimeSpan.FromSeconds(seconds) - now).Ticks)) : TimeSpan.FromSeconds(seconds)
                : plainAverage < TimeSpan.Zero ? TimeSpan.Zero : plainAverage;
        }

        return now + left;

        static bool Open(JobStepDto s) => s.State is JobState.Pending or JobState.Running or JobState.Waiting;
    }

    /// <summary>Name of a step's VM ("web-01" in "web-01 (101) pve-node-01 → pve-node-03"), in bold, and the rest.</summary>
    public static (string Name, string Tail) SplitLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var cut = label.IndexOf(" (", StringComparison.Ordinal);
        return cut <= 0 ? (label, "") : (label[..cut], label[cut..]);
    }

    /// <summary>Width of a segment of the global bar, in % of the total (invariant culture, for the style).</summary>
    public static string Width(int count, int total) =>
        string.Create(CultureInfo.InvariantCulture, $"{(total <= 0 ? 0 : Math.Clamp(count * 100.0 / total, 0, 100)):0.##}%");
}
