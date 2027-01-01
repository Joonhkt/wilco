using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: operations, tasks and jobs": short text of a job (one line in a list, the page with its subtasks and steps), of its
///     output, of its log, of an operation by its number, of a page of tasks and of the life of a VM. One "key: value" line per fact, never
///     JSON; lists go through <see cref="Describe" /> (secrets and JSON-hidden properties never returned).
/// </summary>
public static partial class InfraMcpRules
{
    private sealed record JobRow(string? Number, string Title, string State, string Datacenter, string RequestedBy, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
        int Steps, int Done, int? Failed, int? SkippedByPerson, string? Phase, string Id);

    private sealed record JobPageHead(int Total, int Page, int Pages);

    private sealed record JobPhaseRow(int Index, string Label, string State, string? Message, bool? AwaitingDecision, int? GuestMoves, DateTimeOffset? StartedAt,
        DateTimeOffset? EndedAt);

    private sealed record JobStepRow(int Index, string Label, string State, int Phase, string? Message, int? VmId, string? Upid, DateTimeOffset? StartedAt,
        DateTimeOffset? EndedAt, string? Waiting, string? Watch, bool? CanRetry, bool? CanPass, bool? SkippedByPerson);

    private sealed record JobSheetView
    {
        public string Id { get; init; } = "";
        public string? Number { get; init; }
        public string Title { get; init; } = "";
        public string Tool { get; init; } = "";
        public string State { get; init; } = "";
        public string Datacenter { get; init; } = "";
        public string RequestedBy { get; init; } = "";
        public string? Origin { get; init; }
        public DateTimeOffset StartedAt { get; init; }
        public DateTimeOffset? EndedAt { get; init; }
        public DateTimeOffset? ArmedUntil { get; init; }
        public bool Resumable { get; init; }
        public string? ResumeRefused { get; init; }
        public string? ResumedBy { get; init; }
        public int Steps { get; init; }
        public int Done { get; init; }
        public int? Failed { get; init; }
        public int? SkippedByPerson { get; init; }
        public IReadOnlyList<JobPhaseRow> Phases { get; init; } = [];
        public IReadOnlyList<JobStepRow> StepList { get; init; } = [];
    }

    private sealed record JobJournalRow(DateTimeOffset? At, string Step, JobJournalKind Kind, string Text, string? Upid);

    private sealed record LifeRow(DateTimeOffset At, GuestLifeEntryKind Kind, string? What, string? By, TaskState State, string? Node, string? Upid, string? Operation);

    /// <summary>State of a job, a subtask or a step in the words of the pages: "Skipped" when a person skipped it, never "OK" nor "Not started".</summary>
    private static string JobShown(JobState state, bool passed) => passed ? Messages.Mcp_JobState_Passed : ValueText(state);

    /// <summary>
    ///     A job of the list on one line: number, title, state, datacenter, launcher, start, end, steps done, failed and skipped by a person (these
    ///     are not done), current subtask.
    /// </summary>
    public static string JobLine(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var passed = JobRules.Passed(job);
        return Inline(new JobRow(job.OperationNumber, job.Title, JobShown(job.State, JobRules.OnlyPassed(job)), job.DatacenterName, job.RequestedBy, job.StartedAt, job.EndedAt,
            job.StepTotal, job.Done - passed, job.Failed > 0 ? job.Failed : null, passed > 0 ? passed : null, job.Phases.FirstOrDefault(p => p.State is JobState.Running or JobState.Waiting)?.Label, job.Id), 0);
    }

    /// <summary>A job of the history on one line (same facts as <see cref="JobLine(JobDto)" />).</summary>
    public static string JobLine(JobSummaryDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Inline(new JobRow(job.OperationNumber, job.Title, JobShown(job.State, job.OnlyPassed), job.DatacenterName, job.RequestedBy, job.StartedAt, job.EndedAt, job.StepCount,
            job.DoneCount - job.PassedCount, job.FailedCount > 0 ? job.FailedCount : null, job.PassedCount > 0 ? job.PassedCount : null, job.CurrentPhase, job.Id), 0);
    }

    /// <summary>Recent jobs, the most recent first, cut at the limit.</summary>
    public static string JobList(IEnumerable<JobDto> jobs, int limit) =>
        Lines([.. jobs.OrderByDescending(j => j.StartedAt)], JobLine, limit);

    /// <summary>History page: the total, the page, then one line per job.</summary>
    public static string JobHistory(JobPage page, int limit)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Items.Count == 0
            ? Messages.Mcp_List_Empty
            : Inline(new JobPageHead(page.Total, page.Page, page.PageCount), 0) + Environment.NewLine + Lines([.. page.Items], JobLine, limit);
    }

    /// <summary>Page of a job: its facts, its subtasks, then its steps (message, Proxmox task, waiting for a person).</summary>
    public static string JobSheet(JobDto job, int limit)
    {
        ArgumentNullException.ThrowIfNull(job);
        var passed = JobRules.Passed(job);
        return Describe(new JobSheetView
        {
            Id = job.Id,
            Number = job.OperationNumber,
            Title = job.Title,
            Tool = job.Tool,
            State = JobShown(job.State, JobRules.OnlyPassed(job)),
            Datacenter = job.DatacenterName,
            RequestedBy = job.RequestedBy,
            Origin = job.Origin,
            StartedAt = job.StartedAt,
            EndedAt = job.EndedAt,
            ArmedUntil = job.ArmedUntil,
            Resumable = job.Resumable,
            ResumeRefused = job.ResumeRefused,
            ResumedBy = job.ResumedBy,
            Steps = job.StepTotal,
            Done = job.Done - passed,
            Failed = job.Failed > 0 ? job.Failed : null,
            SkippedByPerson = passed > 0 ? passed : null,
            Phases = [.. job.Phases.Select(p => new JobPhaseRow(p.Index, p.Label,
                JobShown(p.State, p.State == JobState.Skipped && JobPhases.StepsOf(job, p.Index).Any(JobRules.WasPassed)), p.Message, p.AwaitingDecision ? true : null, p.GuestMoves, p.StartedAt, p.EndedAt))],
            StepList = [.. job.Steps.Select(JobStep)]
        }, limit);
    }

    private static JobStepRow JobStep(JobStepDto step) =>
        new(step.Index, step.Label, JobShown(step.State, JobRules.WasPassed(step)), step.Phase, step.Message, step.Guest?.VmId, step.Upid, step.StartedAt, step.EndedAt,
            step is { State: JobState.Waiting, Manual.Instruction: { Length: > 0 } instruction } ? instruction : null,
            step.Watch is { } watch ? $"{watch.Reason} · {watch.Measure}" : null,
            step.CanRetry ? true : null, step.CanPass ? true : null, JobRules.WasPassed(step) ? true : null);

    /// <summary>A job followed by <c>wait_job</c>: its page, then what remains to be done (finished, waiting for a person, still running after the wait).</summary>
    public static string JobWait(JobDto job, int limit, bool finished, int waitedSeconds)
    {
        var sheet = JobSheet(job, limit);
        if (job.IsWaiting)
            return sheet + Environment.NewLine + Messages.Mcp_L11_JobWaitsForPerson;
        return finished ? sheet : sheet + Environment.NewLine + string.Format(C, Messages.Mcp_L11_JobWaitStill, waitedSeconds);
    }

    /// <summary>Technical output of a step: the reading state, then the last <paramref name="limit" /> lines.</summary>
    public static string JobOutput(JobStepOutputDto output, int limit)
    {
        ArgumentNullException.ThrowIfNull(output);
        var head = LectFacts(Words.Labeled("Running", LectYesNo(output.Running)), output.ScreenAt is { } at ? Words.Labeled("Screen at", LectAt(at)) : null);
        return head + Environment.NewLine + (output.Lines.Count == 0 ? Messages.Mcp_List_Empty : JobsTail(output.Lines, limit, MaskClientOutput));
    }

    /// <summary>Server screen capture: when, type and size; the image itself is not returned (text only).</summary>
    public static string JobScreen(DateTimeOffset at, string contentType, int bytes) =>
        string.Format(C, Messages.Mcp_L11_JobScreen, LectAt(at), contentType, DisplayFormat.Bytes(bytes));

    /// <summary>wilco log of a job: the state, then the last <paramref name="limit" /> lines (time, step, kind, text, Proxmox task), one entry per line.</summary>
    public static string JobJournal(JobJournalDto journal, int limit)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var head = Words.Labeled("Running", LectYesNo(journal.Running));
        return head + Environment.NewLine + (journal.Lines.Count == 0
            ? Messages.Mcp_List_Empty
            : JobsTail(journal.Lines, limit, l => Inline(new JobJournalRow(l.At, l.StepLabel, l.Kind, l.Text.ReplaceLineEndings(" "), l.Upid), 0)));
    }

    /// <summary>An operation by its number: the job that ran it, then its audit lines.</summary>
    public static string OperationSheet(OperationDto operation, int limit)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var lines = new List<string> { Words.Labeled("Number", operation.Number) };
        if (operation.Job is { } job)
            lines.Add(Words.Labeled("Job", JobLine(job)));
        if (operation.Truncated)
            lines.Add(Words.Labeled("Truncated", "the oldest audit entries are not listed"));
        if (operation.Entries.Count > 0)
        {
            lines.Add(Words.Labeled($"Audit entries ({operation.Entries.Count})", "").TrimEnd());
            lines.Add(Lines([.. operation.Entries], e => "- " + AuditLine(e), limit));
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    ///     A slice of the Tasks page: one line per task, then how to read the older ones. <paramref name="hide" /> makes opaque the marker taken
    ///     on a task whose UPID is shown masked (node and account of someone else), the marker remaining readable by the API.
    /// </summary>
    public static string TaskPage(TaskPageDto page, int limit, Func<TaskCursor, TaskCursor>? hide = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        var text = Lines([.. page.Tasks], Task, limit);
        // Out-of-scope marker (hidden task read from the archive): never its UPID, the oldest task seen instead.
        var older = page.Older is { } marker && page.Tasks.Any(t => string.Equals(t.Upid, marker.Upid, StringComparison.Ordinal))
            ? marker
            : page.Older is null ? null
            : page.Tasks.Where(t => t.IsFinished).OrderBy(t => t.StartedAt).ThenBy(t => t.Upid, StringComparer.Ordinal).Select(TaskArchiveRules.CursorAfter).FirstOrDefault();
        if (older is not null && hide is not null && page.Tasks.Any(t => t.UpidText is not null && string.Equals(t.Upid, older.Upid, StringComparison.Ordinal)))
            older = hide(older);
        return older is not null ? text + Environment.NewLine + string.Format(C, Messages.Mcp_L11_TaskOlder, older.Before, older.Upid) : text;
    }

    /// <summary>"Its life" of a VM: its creation and deletion, then each event, the oldest first.</summary>
    public static string GuestLife(GuestLifeStoryDto story, int limit)
    {
        ArgumentNullException.ThrowIfNull(story);
        var head = LectFacts(story.CreatedAt is { } created ? Words.Labeled(Messages.Mcp_Prop_CreatedAt, LectAt(created)) : null,
            story.DeletedAt is { } deleted ? Words.Labeled("Deleted at", LectAt(deleted)) : null);
        var body = Lines([.. story.Entries.OrderBy(e => e.At)], e => Inline(new LifeRow(e.At, e.Kind, e.Title ?? e.Action ?? e.TaskType, e.By, e.State, e.Node, e.UpidText ?? e.Upid, e.Operation), 0), limit);
        return head.Length == 0 ? body : head + Environment.NewLine + body;
    }

    /// <summary>The last lines of a list, with "last N of M" when it is cut.</summary>
    private static string JobsTail<T>(IReadOnlyList<T> items, int limit, Func<T, string> line)
    {
        var shown = items.Count > limit ? items.Skip(items.Count - limit).ToList() : [.. items];
        var text = string.Join(Environment.NewLine, shown.Select(line));
        return items.Count > limit ? string.Format(C, Messages.Mcp_L11_Tail, shown.Count, items.Count) + Environment.NewLine + text : text;
    }
}
