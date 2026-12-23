using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Content of the Operations menu: what is running (waiting for a person first), then the latest finished ones.</summary>
public sealed record OperationsView(IReadOnlyList<TaskTrayEntry> Running, IReadOnlyList<TaskTrayEntry> Finished);

/// <summary>
///     Operations menu of the header (pure core, tested): same rows as the task banner (tasks grouped under their job), plus the
///     finished jobs without a visible task; a task or a job seen twice (followed live and read back) keeps its finished state if it
///     is finished. A bulk action (same type, same datacenter, started together) fits on one row; the subtitle does not repeat the
///     datacenter of the title.
/// </summary>
public static class OperationsPanel
{
    /// <summary>
    ///     Task started by the person in wilco, or followed by them ("Follow" gives it to them as author). Without an author (started by
    ///     Proxmox: scheduled backup, HA, replication, other tool): never theirs, it lives in Tasks › Proxmox tasks.
    /// </summary>
    public static bool IsMine(TaskDto task, string? user) =>
        task.RequestedBy is { Length: > 0 } && string.Equals(task.RequestedBy, user, StringComparison.OrdinalIgnoreCase);

    public static bool IsMine(JobDto job, string? user) => string.Equals(job.RequestedBy, user, StringComparison.OrdinalIgnoreCase);

    /// <param name="tasks">The person's tasks: those followed live first, then those read back.</param>
    /// <param name="jobs">The person's jobs, same order.</param>
    /// <param name="finished">Finished ones kept (setting "taches.operations.terminees").</param>
    /// <param name="bulkWindow">Maximum gap between two tasks of a bulk action (setting "taches.operations.regroupement"); zero: never.</param>
    public static OperationsView Build(IEnumerable<TaskDto> tasks, IEnumerable<JobDto> jobs, int finished, TimeSpan bulkWindow = default)
    {
        var taskList = tasks.GroupBy(t => t.Upid, StringComparer.Ordinal).Select(g => g.FirstOrDefault(t => t.IsFinished) ?? g.First()).ToList();
        var jobList = jobs.GroupBy(j => j.Id, StringComparer.Ordinal).Select(g => g.FirstOrDefault(j => j.IsFinished) ?? g.First()).ToList();
        var entries = GroupBulk(GroupByNumber(TaskTrayGroups.Build(taskList, jobList)), bulkWindow);
        entries.AddRange(jobList.Where(j => j.IsFinished && entries.All(e => e.JobId != j.Id)).Select(j => new TaskTrayEntry(j.Id, j, j.Title, [])));
        return new OperationsView(
            [.. entries.Where(e => e.IsActive)],
            [.. entries.Where(e => !e.IsActive).OrderByDescending(Ended).Take(Math.Max(0, finished))]);
    }

    /// <summary>Task started outside the application (Proxmox interface, HA, scheduled backup): without a known author and without a job.</summary>
    public static bool IsOutside(TaskDto task) => task.RequestedBy is null && task.JobId is null && !task.ByApplication;

    /// <summary>
    ///     "started outside the application" section of the menu: one row per task (duplicate between live and read-back: the finished
    ///     version), the running ones first, then the newest, at most <paramref name="limit" /> (setting "taches.operations.dehors").
    ///     The tasks must already be reduced to the person's scope.
    /// </summary>
    public static IReadOnlyList<TaskTrayEntry> Outside(IEnumerable<TaskDto> tasks, int limit) =>
    [
        .. tasks.Where(IsOutside)
            .GroupBy(t => (t.DatacenterId, t.Upid))
            .Select(g => g.FirstOrDefault(t => t.IsFinished) ?? g.First())
            .OrderBy(t => t.IsFinished)
            .ThenByDescending(t => t.StartedAt)
            .Take(Math.Max(0, limit))
            .Select(t => new TaskTrayEntry(null, null, TaskDisplay.Title(t), [t]))
    ];

    /// <summary>End of a finished row: that of the job, otherwise of its last task, otherwise its last activity.</summary>
    public static DateTimeOffset Ended(TaskTrayEntry entry) =>
        entry.Job?.EndedAt ?? entry.Tasks.Select(t => t.EndedAt).Max() ?? entry.LastActivity;

    /// <summary>
    ///     Link of a row: the operation page for a job, the log for a single task, the datacenter's tasks for a bulk action.
    /// </summary>
    public static string Href(TaskTrayEntry entry) =>
        entry.JobId is { } id ? JobRules.PagePath(id)
        : entry.Tasks.Count > 1 ? $"/tasks?tab=proxmox&dc={AppLinks.Dc(entry.Tasks[0].DatacenterId)}"
        : TaskLinks.Href(entry.Tasks[0].DatacenterId, entry.Tasks[0].Upid);

    /// <summary>
    ///     Bar of a running row: fraction done of a job (subtasks, otherwise steps) or of a bulk action (finished tasks); null for a
    ///     single task, whose progress is not read here (animated bar).
    /// </summary>
    public static double? Fraction(TaskTrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (done, total) = entry.Job is { } job ? JobPhases.Progress(job)
            : entry.Tasks.Count > 1 ? (entry.Tasks.Count(t => t.IsFinished), entry.Tasks.Count)
            : (0, 0);
        return total > 0 ? Math.Clamp((double)done / total, 0, 1) : null;
    }

    /// <summary>CSS width of the bar fill ("40%"); unknown: one third, the bar is then animated.</summary>
    public static string Width(double? fraction) => DisplayFormat.CssWidth(fraction ?? 0.3);

    /// <summary>Failed row (red): job in error or interrupted, or a task of the row in error.</summary>
    public static bool Failed(TaskTrayEntry entry) =>
        entry.Job is { } job ? job.State is JobState.Error or JobState.Interrupted : entry.Tasks.Any(t => t.State == TaskState.Error);

    /// <summary>
    ///     Subtitle of a row, like the banner: datacenter (unless the title already says it), node ("3 nodes" for a bulk action on
    ///     several), then the progress of a running job or the end time of a finished row.
    /// </summary>
    public static string Sub(TaskTrayEntry entry, DateTimeOffset now, TimeZoneInfo zone)
    {
        var where = entry.Job?.DatacenterName ?? (entry.Tasks.Count > 0 ? entry.Tasks[0].DatacenterName : null);
        if (where is not null && entry.Title.StartsWith(where, StringComparison.OrdinalIgnoreCase))
            where = null;
        var nodes = entry.IsJob ? [] : entry.Tasks.Select(t => t.Node).Distinct(StringComparer.Ordinal).ToList();
        var node = nodes.Count switch
        {
            0 => null,
            1 => nodes[0],
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Ui_Operations_Nodes, nodes.Count)
        };
        return string.Join(" · ", new[] { where, node, When(entry, now, zone) }.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>
    ///     State of a row, without the place (the operation's links give it): the progress of a running job, or the end time of a
    ///     finished row; empty if there is nothing to say.
    /// </summary>
    public static string When(TaskTrayEntry entry, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (entry.IsActive ? TaskTrayGroups.Progress(entry) : TaskDisplay.Start(Ended(entry), now, zone)) ?? "";
    }

    /// <summary>
    ///     Bulk action on several VMs (single tasks of the same type, same datacenter, same author, started less than
    ///     <paramref name="window" /> apart from each other): a single row "Start · 5 VMs".
    /// </summary>
    private static List<TaskTrayEntry> GroupBulk(IReadOnlyList<TaskTrayEntry> entries, TimeSpan window)
    {
        if (window <= TimeSpan.Zero)
            return [.. entries];
        var singles = entries.Where(e => !e.IsJob && !e.IsBulk && e.Tasks.Count == 1).ToList();
        var result = entries.Where(e => e.IsJob || e.IsBulk || e.Tasks.Count != 1).ToList();
        foreach (var kind in singles.GroupBy(e => (e.Tasks[0].DatacenterId, e.Tasks[0].Type, e.Tasks[0].RequestedBy ?? "")))
        {
            var bunch = new List<TaskTrayEntry>();
            foreach (var entry in kind.OrderBy(e => e.Tasks[0].StartedAt))
            {
                if (bunch.Count > 0 && entry.Tasks[0].StartedAt - bunch[^1].Tasks[0].StartedAt > window)
                {
                    result.Add(Bunch(bunch));
                    bunch = [];
                }

                bunch.Add(entry);
            }

            result.Add(Bunch(bunch));
        }

        return [.. result.OrderByDescending(e => e.IsWaiting).ThenByDescending(e => e.IsActive).ThenByDescending(e => e.LastActivity)];
    }

    /// <summary>
    ///     Bulk action started all at once (one number for all its VMs, bulk job 97): its single tasks of the same type and number fit
    ///     on one row ("Start · 5 VMs"), whatever the gap between their starts (My actions: one row per number).
    /// </summary>
    private static IReadOnlyList<TaskTrayEntry> GroupByNumber(IReadOnlyList<TaskTrayEntry> entries)
    {
        var numbered = entries.Where(e => !e.IsJob && !e.IsBulk && e.Tasks.Count == 1 && !string.IsNullOrEmpty(e.Tasks[0].OperationNumber)).ToList();
        if (numbered.Count < 2)
            return entries;
        var result = entries.Except(numbered).ToList();
        result.AddRange(numbered.GroupBy(e => (e.Tasks[0].OperationNumber!, e.Tasks[0].Type)).Select(g => Bunch([.. g])));
        return [.. result.OrderByDescending(e => e.IsWaiting).ThenByDescending(e => e.IsActive).ThenByDescending(e => e.LastActivity)];
    }

    private static TaskTrayEntry Bunch(List<TaskTrayEntry> bunch)
    {
        if (bunch.Count == 1)
            return bunch[0];
        var type = bunch[0].Tasks[0].Type;
        return new TaskTrayEntry(null, null, string.Format(CultureInfo.CurrentCulture, Messages.Ui_Operations_Bulk, TaskDisplay.TypeLabel(type) ?? type, bunch.Count),
            [.. bunch.Select(e => e.Tasks[0]).OrderByDescending(t => t.StartedAt)]);
    }
}
