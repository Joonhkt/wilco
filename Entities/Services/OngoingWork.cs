using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Kind of a row of the "In progress" widget.</summary>
public enum OngoingKind
{
    /// <summary>Running operation.</summary>
    Running,

    /// <summary>Operation waiting for a person (manual action, decision).</summary>
    Waiting,

    /// <summary>Operation finished with failed steps.</summary>
    PartlyFailed,

    /// <summary>Failed or interrupted operation.</summary>
    Failed
}

/// <summary>Row of the "In progress" widget: an operation (job) or a Proxmox task, and the time that places it in the list.</summary>
public sealed record OngoingItem(OngoingKind Kind, DateTimeOffset At, JobDto? Job = null, TaskDto? Task = null)
{
    public bool Active => Kind is OngoingKind.Running or OngoingKind.Waiting;
}

/// <summary>
///     What is in progress and the number of recent failures (pure core, tested), for the "In progress" widget of the home page:
///     running operations and Proxmox tasks, with the progress of operations; the failures as a single link to the Tasks page.
/// </summary>
public static class OngoingWork
{
    /// <summary>
    ///     Progress of an operation: rank of the current subtask over the number of subtasks ("3/6" for a node maintenance); without
    ///     subtasks, finished steps over steps. Finished: all.
    /// </summary>
    public static (int Current, int Total) Progress(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Phases.Count == 0)
            return (job.IsFinished ? job.StepTotal : job.Done, job.StepTotal);
        var phases = job.Phases.OrderBy(p => p.Index).ToList();
        var current = job.IsFinished ? null : JobPhases.Current(job);
        var rank = current is null ? phases.Count : phases.FindIndex(p => p.Index == current.Index) + 1;
        return (Math.Clamp(rank, 0, phases.Count), phases.Count);
    }

    /// <summary>Progress as a fraction (0 to 1) for the bar; 0 without a known step.</summary>
    public static double Fraction((int Current, int Total) progress) =>
        progress.Total <= 0 ? 0 : Math.Clamp((double)progress.Current / progress.Total, 0, 1);

    /// <summary>
    ///     Widget rows: what is running right now, newest first; operations in progress or waiting, and running Proxmox tasks that are not
    ///     the step of an operation (already counted by it); at most <paramref name="max" /> rows. Failures are not there:
    ///     <see cref="Failures" /> counts them.
    /// </summary>
    public static IReadOnlyList<OngoingItem> Items(IEnumerable<JobDto> jobs, IEnumerable<TaskDto> tasks, int max)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(tasks);
        var activeJobs = jobs.Where(j => !j.IsFinished)
            .Select(j => new OngoingItem(j.IsWaiting ? OngoingKind.Waiting : OngoingKind.Running, j.StartedAt, Job: j));
        // "reader" session of a PBS client (Files of a backup): an open read, not a job.
        var runningTasks = tasks.Where(t => t is { State: TaskState.Running, JobId: null } && t.Type != "reader")
            .Select(t => new OngoingItem(OngoingKind.Running, t.StartedAt, Task: t));
        return activeJobs.Concat(runningTasks).OrderByDescending(i => i.At).Take(Math.Max(0, max)).ToList();
    }

    /// <summary>
    ///     Failures finished since <paramref name="since" />: Proxmox tasks in error, job steps included, like the "Failed tasks" Health
    ///     check and the <see cref="AppLinks.FailedTasks" /> link (jobs "with warnings" doubled the count).
    /// </summary>
    public static int Failures(IEnumerable<TaskDto> tasks, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return tasks.Count(t => t.State == TaskState.Error && (t.EndedAt ?? t.StartedAt) >= since);
    }

    /// <summary>
    ///     Failures of the window: the server's count (<paramref name="exact" />, the whole task archive, like the dashboard) when there
    ///     is one, otherwise those of the last tasks read (<see cref="Failures" />, bounded by the size of the list).
    /// </summary>
    public static int FailureCount(int? exact, IEnumerable<TaskDto> tasks, DateTimeOffset since) => exact ?? Failures(tasks, since);

    /// <summary>
    ///     Target of a Proxmox task: the VM name when the target is a VMID known to its datacenter ("sql-prod-02"), otherwise the target
    ///     as is, or null without a target.
    /// </summary>
    public static string? TargetName(TaskDto task, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(guests);
        if (string.IsNullOrWhiteSpace(task.TargetId))
            return null;
        if (int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
            && guests.FirstOrDefault(g => g.DatacenterId == task.DatacenterId && g.VmId == vmId) is { Name.Length: > 0 } guest)
            return guest.Name;
        return task.TargetId;
    }
}
