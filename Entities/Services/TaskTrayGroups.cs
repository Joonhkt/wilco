using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Row of the task banner: a job (its Proxmox tasks filed under it, its progress, its current subtask), or a single
///     task.
/// </summary>
/// <param name="JobId">Job of the row, null for a single task.</param>
/// <param name="Job">Known job (in the page's memory); null if it is only known through the title carried by its tasks.</param>
/// <param name="Title">Title of the job, or label of the single task.</param>
/// <param name="Tasks">Tasks of the row, most recent first (only one for a single task).</param>
/// <param name="BulkId">Bulk action without a job of the row (several VMs at once), null otherwise.</param>
public sealed record TaskTrayEntry(string? JobId, JobDto? Job, string Title, IReadOnlyList<TaskDto> Tasks, string? BulkId = null)
{
    public bool IsJob => JobId is not null;

    /// <summary>Bulk action without a job (shut down 12 VMs): one row for all its tasks.</summary>
    public bool IsBulk => BulkId is not null;

    /// <summary>Something is still running: job not finished (including waiting for a person), or running task.</summary>
    public bool IsActive => Job is { IsFinished: false } || Tasks.Any(t => !t.IsFinished || t.BulkOpen);

    /// <summary>The job is waiting for a person (manual action, decision): the row recalls it.</summary>
    public bool IsWaiting => Job?.IsWaiting == true;

    /// <summary>Last activity: start of the most recent task, or of the job.</summary>
    public DateTimeOffset LastActivity =>
        Tasks.Select(t => t.StartedAt).Append(Job?.StartedAt ?? DateTimeOffset.MinValue).Max();
}

/// <summary>
///     Grouping of the floating task banner (pure core, tested): the Proxmox tasks that are steps of a job are filed under that job; a job
///     still running (or waiting for a person) has its row even without a visible task; the rest is a single task. What is running
///     first, then the most recent.
/// </summary>
public static class TaskTrayGroups
{
    public static IReadOnlyList<TaskTrayEntry> Build(IEnumerable<TaskDto> tasks, IEnumerable<JobDto> jobs)
    {
        var known = jobs.GroupBy(j => j.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var entries = new List<TaskTrayEntry>();
        var visible = tasks.ToList();

        foreach (var group in visible.Where(t => t.JobId is not null).GroupBy(t => t.JobId!, StringComparer.Ordinal))
        {
            var job = known.GetValueOrDefault(group.Key);
            var title = job?.Title ?? group.Select(t => t.JobTitle).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? group.Key;
            entries.Add(new TaskTrayEntry(group.Key, job, title, group.OrderByDescending(t => t.StartedAt).ToList()));
        }

        // Running job without a visible task (checks, manual action, waiting for a node to return): its row recalls it. A job cut off
        // by an API restart (queued action) keeps it too, until the person dismisses it.
        foreach (var job in known.Values.Where(j => (!j.IsFinished || j.State == JobState.Interrupted) && entries.All(e => e.JobId != j.Id)))
            entries.Add(new TaskTrayEntry(job.Id, job, job.Title, []));

        // Bulk action without a job: one row for all its tasks (stable key from the first one, before the others are launched).
        foreach (var bulk in visible.Where(t => t.JobId is null && t.BulkId is not null).GroupBy(t => t.BulkId!, StringComparer.Ordinal))
        {
            var tasksOf = bulk.OrderByDescending(t => t.StartedAt).ToList();
            entries.Add(new TaskTrayEntry(null, null, tasksOf.Select(t => t.BulkTitle).FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? TaskDisplay.Title(tasksOf[0]), tasksOf, bulk.Key));
        }

        entries.AddRange(visible.Where(t => t.JobId is null && t.BulkId is null).Select(t => new TaskTrayEntry(null, null, TaskDisplay.Title(t), [t])));

        return entries.OrderByDescending(e => e.IsWaiting).ThenByDescending(e => e.IsActive).ThenByDescending(e => e.LastActivity).ToList();
    }

    /// <summary>"3 / 7": finished subtasks (or steps) out of the total; null if the job is not known.</summary>
    public static string? Progress(TaskTrayEntry entry)
    {
        if (entry.IsBulk)
        {
            // "9 / 12": finished tasks over the targeted VMs (the total never exceeds what is launched once the launch is over).
            var open = entry.Tasks.Any(t => t.BulkOpen);
            return $"{entry.Tasks.Count(t => t.IsFinished)} / {(open ? Math.Max(entry.Tasks.Max(t => t.BulkSize), entry.Tasks.Count) : entry.Tasks.Count)}";
        }

        if (entry.Job is not { } job)
            return null;
        var (position, total) = JobPhases.RunningPosition(job);
        return $"{position} / {total}";
    }

    /// <summary>
    ///     VM targeted by a single task (link to its page): a VMID (100 or more) as target; null for a node task (apt update,
    ///     services…), a cluster task or a PBS server task (its target is not a VM of a datacenter).
    /// </summary>
    public static int? GuestId(TaskDto task) =>
        task.EndpointKind == EndpointKind.Pve && int.TryParse(task.TargetId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var vmId) && vmId >= 100
            ? vmId
            : null;

    /// <summary>Rows that are still running (for the banner header).</summary>
    public static int ActiveCount(IEnumerable<TaskTrayEntry> entries) => entries.Count(e => e.IsActive);

    /// <summary>
    ///     State received late: "running" while the task has already been seen finished (the launch response arrives after the end pushed by
    ///     SignalR). To be ignored: a finished task never becomes running again.
    /// </summary>
    public static bool IsStale(TaskDto? known, TaskDto incoming) => known is { IsFinished: true } && !incoming.IsFinished;

    /// <summary>
    ///     Banner tasks read again from the tracking (load, reconnection): a task already shown takes the state read again (its end missed
    ///     during the outage, otherwise it stayed "running" and its duration kept rising endlessly), never a return to "running"; a new
    ///     task only enters if it is still running or finished after <paramref name="cutoff" />, <paramref name="max" /> at most. From most
    ///     recent to oldest.
    /// </summary>
    public static List<TaskDto> Reload(IEnumerable<TaskDto> shown, IEnumerable<TaskDto> tracked, DateTimeOffset cutoff, int max)
    {
        var list = shown.ToList();
        var added = 0;
        foreach (var task in tracked)
        {
            var index = list.FindIndex(t => t.Upid == task.Upid);
            if (index >= 0)
            {
                if (!IsStale(list[index], task))
                    list[index] = task;
            }
            else if (added < max && (!task.IsFinished || task.EndedAt > cutoff))
            {
                list.Add(task);
                added++;
            }
        }

        list.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
        return list;
    }

    /// <summary>
    ///     Jobs of the person shown when the banner opens: the running ones, and those that an API restart has just interrupted
    ///     (since <paramref name="cutoff" />, "taches.bandeau.recentes" duration): a queued action, cut off, does not disappear silently.
    /// </summary>
    public static bool ShownAtLoad(JobDto job, DateTimeOffset cutoff)
    {
        ArgumentNullException.ThrowIfNull(job);
        return !job.IsFinished || (job.State == JobState.Interrupted && job.EndedAt >= cutoff);
    }

    /// <summary>
    ///     Banner jobs read again on SignalR (re)connection: a job already shown takes the state read again (its end missed during the outage, otherwise
    ///     it stayed "running"), never a return to "running"; a new job only enters if it is still running.
    /// </summary>
    public static List<JobDto> ReloadJobs(IReadOnlyDictionary<string, JobDto> shown, IEnumerable<JobDto> read)
    {
        ArgumentNullException.ThrowIfNull(shown);
        return [.. read.Where(job => shown.ContainsKey(job.Id) ? !Outdated(shown, job) : !job.IsFinished)];
    }

    /// <summary>
    ///     A job read "running" whose end was pushed while the list was being read: the shown one is newer and stays.
    /// </summary>
    public static bool Outdated(IReadOnlyDictionary<string, JobDto> shown, JobDto read)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(read);
        return shown.TryGetValue(read.Id, out var known) && known.IsFinished && !read.IsFinished;
    }

    /// <summary>
    ///     Banner collapsed or not after a change. Collapsed on first display; it no longer opens by itself when a task is launched
    ///     (the "1 running" badge and the toast are enough, it no longer overlaps the end toast); only a failure expands it (banner
    ///     page). When the last task finishes, it stays as is for a moment (the end is seen), then collapses on its own (delay
    ///     of the "taches.bandeau.repli" setting); otherwise unchanged (a click by the person remains).
    /// </summary>
    /// <param name="collapsed">Current state.</param>
    /// <param name="previousActive">Running rows at the previous computation; negative on the first one.</param>
    public static bool Collapsed(bool collapsed, int previousActive) => previousActive < 0 || collapsed;

    /// <summary>Stable key of a banner row: that of the job, otherwise that of its task (same key as long as it stays there).</summary>
    public static string Key(TaskTrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.IsJob ? "job:" + entry.JobId : entry.IsBulk ? "lot:" + entry.BulkId : "tache:" + (entry.Tasks.Count > 0 ? entry.Tasks[0].Upid : null);
    }

    /// <summary>
    ///     Expanded banner that must collapse into a badge once the delay has passed (collapsed by default after 5 s): nothing is running or
    ///     waiting anymore, whether it was expanded by hand or by itself, with or without a failure in the list, as soon as
    ///     all the actions are finished. It is a state, not an event: a failure that happened while it was open, or that stayed in the
    ///     list, no longer holds it; the failure is visible in its red bubble, which stays until clicked.
    /// </summary>
    /// <param name="collapsed">Current state.</param>
    /// <param name="active">Running rows.</param>
    /// <param name="waiting">Rows waiting for an action from the person.</param>
    public static bool AutoCollapses(bool collapsed, int active, int waiting) => !collapsed && active + waiting <= 0;

    /// <summary>
    ///     Badge of the collapsed banner: "2 running", "1 failure", "1 action expected", in this order; nothing (empty list) when nothing is
    ///     running, waiting or has failed: "Finished tasks" is never displayed anymore.
    /// </summary>
    public static IReadOnlyList<string> PillParts(int active, int waiting, int failed)
    {
        var parts = new List<string>();
        if (active > 0)
            parts.Add(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Ui_Tray_Running, active));
        if (failed > 0)
            parts.Add(Words.N(failed, Messages.Ui_Tray_Failure, Messages.Ui_Tray_Failures));
        if (waiting > 0)
            parts.Add(Words.N(waiting, Messages.Ui_Tray_Waiting, Messages.Ui_Tray_Waitings));
        return parts;
    }

    /// <summary>
    ///     The badge of the collapsed banner is shown only if something is running or waiting; "Finished tasks" is no longer displayed
    ///     (no operation toast, everything is in My tasks). A failure is visible in its red bubble, which stays until clicked;
    ///     once the bubble is closed nothing remains (only the "N running" badge, otherwise nothing). Expanded,
    ///     the header is always there.
    /// </summary>
    public static bool ShowsPill(bool collapsed, int active, int waiting) => !collapsed || active + waiting > 0;

    /// <summary>Rows that ended in failure: single task in error, or job failed or interrupted.</summary>
    public static int FailedCount(IEnumerable<TaskTrayEntry> entries) =>
        entries.Count(e => !e.IsActive && (e.Job is { State: JobState.Error or JobState.Interrupted } || (!e.IsJob && e.Tasks.Any(t => t.State == TaskState.Error))));

}
