using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>State of a row of "My actions".</summary>
public enum MyActionState
{
    Running,
    Waiting,
    Ok,
    Warning,
    Failed
}

/// <summary>
///     Row of "My actions": an operation of the person (a job and its Proxmox tasks, or a lone task), its number, its title with the
///     VM name, the wilco account that launched it, its time and its outcome.
/// </summary>
public sealed record MyActionRow(string Key, string? Number, string Title, string Who, DateTimeOffset At, MyActionState State, string Href);

/// <summary>
///     "My actions" view of the Tasks page (pure core, tested): the operations launched by the person from wilco, one
///     row each, searchable by VM name, title or number; VM names and wilco accounts, never "qemu-104" or "wilco@pve". What is
///     running (or waiting) first, then the most recent.
/// </summary>
public static class MyActionsRules
{
    /// <param name="tasks">Proxmox tasks read by the page.</param>
    /// <param name="jobs">Recent jobs.</param>
    /// <param name="user">Account of the person.</param>
    /// <param name="search">Search (VM, title, number).</param>
    /// <param name="clientRuns">
    ///     Client tasks they launched ("Restart the application", catalogue operations): one row each, to the
    ///     client's Operations tab.
    /// </param>
    public static IReadOnlyList<MyActionRow> Build(IEnumerable<TaskDto> tasks, IEnumerable<JobDto> jobs, string? user, string? search,
        IEnumerable<ClientRunDto>? clientRuns = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(jobs);
        var mineTasks = tasks.Where(t => OperationsPanel.IsMine(t, user));
        // Job that follows a client task: the task already has its row, to the client page.
        var mineJobs = jobs.Where(j => OperationsPanel.IsMine(j, user) && !(clientRuns is not null && j.Tool == ToolIds.ClientRun));
        var view = OperationsPanel.Build(mineTasks, mineJobs, int.MaxValue);
        var rows = view.Running.Concat(view.Finished).Select(Row).Concat((clientRuns ?? []).Select(Row)).ToList();
        return [.. rows.Where(r => Matches(r, search))
            .OrderByDescending(r => r.State is MyActionState.Running or MyActionState.Waiting)
            .ThenByDescending(r => r.At)];
    }

    private static MyActionRow Row(TaskTrayEntry entry)
    {
        var task = entry.Tasks.Count > 0 ? entry.Tasks[0] : null;
        var title = entry.Title;
        // Lone task without a VM name in its label ("Boot"): the target in plain words after it; not when the target is only a number or a
        // raw storage and the application label already names its object ("Forcer l'arrêt t7-vm2", not "· 112").
        if (!entry.IsJob && entry.Tasks.Count == 1 && task is not null && TaskDisplay.Target(task) is { Length: > 0 } target && !title.Contains(target, StringComparison.OrdinalIgnoreCase)
            && (task.TargetName is { Length: > 0 } || string.IsNullOrWhiteSpace(task.Description)))
            title = $"{title} · {target}";
        title = Label(title);
        var who = entry.Job is { RequestedBy: { Length: > 0 } by } ? PersonNames.Display(by) : task is null ? "" : TaskDisplay.Who(task);
        var at = entry.Job?.StartedAt ?? (entry.Tasks.Count > 0 ? entry.Tasks.Min(t => t.StartedAt) : entry.LastActivity);
        return new MyActionRow(entry.JobId ?? task?.Upid ?? title, entry.Job?.OperationNumber ?? task?.OperationNumber, title, who, at, State(entry),
            OperationsPanel.Href(entry));
    }

    /// <summary>Client task: "Relance des services de l'application · Citadelle Assurances", to the client's Operations tab.</summary>
    private static MyActionRow Row(ClientRunDto run) =>
        new($"client-run:{run.Id}", run.OperationNumber, $"{run.Label} · {run.ClientName}", run.User, run.StartedAt, run.Status switch
        {
            SemaphoreTaskStatus.Waiting => MyActionState.Waiting,
            SemaphoreTaskStatus.Starting or SemaphoreTaskStatus.Running or SemaphoreTaskStatus.Stopping => MyActionState.Running,
            SemaphoreTaskStatus.Success => MyActionState.Ok,
            SemaphoreTaskStatus.Stopped => MyActionState.Warning,
            _ => MyActionState.Failed
        }, AppLinks.Client(run.ClientCode, "operations"));

    private static readonly string[] _Separators = [" · ", " : ", " — ", " – "];

    /// <summary>Noun → verb ("Migration" → "Migrate"), read from the messages ("Name=Verb;…").</summary>
    private static Dictionary<string, string> _Verbs => _VerbsByLanguage.Value;

    private static readonly PerLanguage<Dictionary<string, string>> _VerbsByLanguage = new(() => Messages.MyActions_Verbs.Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal));

    /// <summary>
    ///     Label of a row: the title of the Operations tab, only the name of a Proxmox task becomes a verb ("Migration · passe8"
    ///     → "Migrate · passe8", "Clone · passe9" → "Clone · passe9"); separators and titles already in verb form kept ("Move · the
    ///     disks" does not cut the title).
    /// </summary>
    public static string Label(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var text = title.Trim();
        var cut = _Separators.Select(s => text.IndexOf(s, StringComparison.Ordinal)).Where(at => at > 0).DefaultIfEmpty(-1).Min();
        var head = cut < 0 ? text : text[..cut];
        return _Verbs.TryGetValue(head, out var verb) ? verb + (cut < 0 ? "" : text[cut..]) : text;
    }

    private static MyActionState State(TaskTrayEntry entry)
    {
        if (entry.IsWaiting)
            return MyActionState.Waiting;
        if (entry.IsActive)
            return MyActionState.Running;
        if (OperationsPanel.Failed(entry))
            return MyActionState.Failed;
        var warning = entry.Job is { } job
            ? job.State is JobState.Warning or JobState.Cancelled
            : entry.Tasks.Any(t => t.State == TaskState.Warning);
        return warning ? MyActionState.Warning : MyActionState.Ok;
    }

    /// <summary>Search: a number ("26A-42") finds that operation; otherwise the text in the title (VM name) or the account.</summary>
    private static bool Matches(MyActionRow row, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;
        if (OperationNumber.SearchKey(search) is { } number)
            return OperationNumber.Matches(row.Number, number);
        var term = search.Trim();
        // "12345" also finds operation "26B-12345".
        if (OperationNumber.MatchesSequence(row.Number, term))
            return true;
        return row.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || row.Who.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
