using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Texts of the Copy button: log of a Proxmox task preceded by a header line useful for a ticket, detail of a job, raw
///     lines. Line endings normalized to "\n" (the browser adapts them to the system when copying).
/// </summary>
public static partial class ClipboardText
{
    private const string Separator = " · ";

    /// <summary>
    ///     Lines of a log as displayed: one per line, without "\r" (CRLF or a lone CR become "\n") nor a line ending
    ///     left at the end of a line (it would double the line break).
    /// </summary>
    public static string Lines(IEnumerable<string?> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join('\n', lines.Select(l => NormalizeNewLines(l ?? "").TrimEnd('\n')));
    }

    /// <summary>
    ///     Log of a task to copy: the header line (<see cref="TaskHeader" />), an empty line, then the log as displayed;
    ///     the header alone if the log is empty or has not been read yet.
    /// </summary>
    public static string TaskLog(TaskDto task, TaskLogDto? log)
    {
        var header = TaskHeader(task, log);
        var body = log is null ? "" : Lines(log.Lines);
        return string.IsNullOrWhiteSpace(body) ? header : $"{header}\n\n{body}";
    }

    /// <summary>
    ///     Header line of a task for a ticket: label, type, target, datacenter, node, status (with the Proxmox exit status when
    ///     it says something else), start, UPID. An empty field is omitted. The state and exit status from the log, more recent, take precedence
    ///     over those of the task list.
    /// </summary>
    public static string TaskHeader(TaskDto task, TaskLogDto? log)
    {
        var state = log?.State ?? task.State;
        var exitStatus = OneLine(log?.ExitStatus ?? task.ExitStatus);
        var status = TaskStateText(state, log?.ExitStatus ?? task.ExitStatus);
        if (exitStatus.Length > 0 && !string.Equals(exitStatus, status, StringComparison.OrdinalIgnoreCase))
            status = $"{status} ({exitStatus})";

        return Join(
            OneLine(task.Description),
            Field(Messages.Clipboard_Type, task.Type),
            Field(Messages.Clipboard_Target, task.TargetId),
            Field(Messages.Clipboard_Datacenter, task.DatacenterName),
            Field(Messages.Clipboard_Node, task.Node),
            Field(Messages.Clipboard_Status, status),
            Field(Messages.Clipboard_Started, task.StartedAt == default ? null : DisplayFormat.DateTime(task.StartedAt)),
            OneLine(task.Upid));
    }

    /// <summary>
    ///     Label of a finished task with its exit status: a task stopped on request is "Interrupted" (<see cref="TaskExitRules" />), not
    ///     "Warnings"; otherwise <see cref="TaskStateText(TaskState)" />.
    /// </summary>
    public static string TaskStateText(TaskState state, string? exitStatus) =>
        state == TaskState.Warning && TaskExitRules.IsInterrupted(exitStatus) ? Messages.Clipboard_TaskState_Interrupted : TaskStateText(state);

    /// <summary>Label of a task state, like the badge: In progress, OK, Warnings, Error.</summary>
    public static string TaskStateText(TaskState state) => state switch
    {
        TaskState.Running => Messages.Clipboard_TaskState_Running,
        TaskState.Ok => Messages.Clipboard_TaskState_Ok,
        TaskState.Warning => Messages.Clipboard_TaskState_Warning,
        _ => Messages.Clipboard_TaskState_Error
    };

    /// <summary>
    ///     Detail of a job to copy: title; tool, datacenter, requester, state, start, duration, correlation; progress; then each numbered
    ///     step with its state, start and duration, its message and the UPID of its Proxmox task (the task log is copied
    ///     from its own window).
    /// </summary>
    /// <param name="job">Displayed job.</param>
    /// <param name="toolName">Readable name of the tool.</param>
    /// <param name="stateText">Label of the state of the job or of a subtask (that of the badge).</param>
    /// <param name="stepText">Label of the state of a step: it only warns, "partial failures" is for a job.</param>
    /// <param name="now">Time of the copy: duration of a job or step still in progress.</param>
    public static string Job(JobDto job, string toolName, Func<JobState, string> stateText, Func<JobStepDto, string> stepText, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(stateText);
        ArgumentNullException.ThrowIfNull(stepText);

        var text = new StringBuilder();
        text.Append(OneLine(job.Title)).Append('\n');
        text.Append(Join(
            Field(Messages.Clipboard_Tool, toolName),
            Field(Messages.Clipboard_Datacenter, job.DatacenterName),
            Field(Messages.Clipboard_RequestedBy, job.RequestedBy),
            Field(Messages.Clipboard_State, stateText(job.State)),
            Field(Messages.Clipboard_Started, DisplayFormat.DateTime(job.StartedAt)),
            Field(Messages.Clipboard_Duration, JobRules.Elapsed(job.StartedAt, job.EndedAt, now)),
            Field(Messages.Clipboard_Correlation, job.CorrelationId))).Append('\n');
        // A step skipped by a person is not done: "0 / 1", as on the pages.
        var done = job.Done - JobRules.Passed(job);
        text.Append(job.Failed > 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Clipboard_StepsDoneFailed, done, job.StepTotal, job.Failed)
            : string.Format(CultureInfo.CurrentCulture, Messages.Clipboard_StepsDone, done, job.StepTotal));

        var number = 0;
        if (job.Phases.Count == 0)
        {
            foreach (var step in job.Steps)
            {
                number++;
                AppendStep(text, step, number, number == 1 ? "\n\n" : "\n", stepText, now);
            }

            return text.ToString();
        }

        // Job with subtasks: each subtask (state, summary), then its steps, numbered from end to end.
        foreach (var phase in job.Phases.OrderBy(p => p.Index))
        {
            text.Append("\n\n").Append(string.Format(CultureInfo.CurrentCulture, Messages.Clipboard_Phase, phase.Index + 1, OneLine(phase.Label)))
                .Append(" [").Append(stateText(phase.State)).Append(']');
            if (!string.IsNullOrWhiteSpace(phase.Message))
                text.Append(Separator).Append(OneLine(phase.Message));
            if (phase.ContinuedBy is { } by)
                text.Append(Separator).Append(string.Format(CultureInfo.CurrentCulture, Messages.Clipboard_PhaseContinuedBy, by));
            foreach (var step in JobPhases.StepsOf(job, phase.Index))
                AppendStep(text, step, ++number, "\n", stepText, now);
        }

        return text.ToString();
    }

    /// <summary>A step: "n. [state] label · start · duration", then its message, its UPID and the command of a manual action, indented.</summary>
    private static void AppendStep(StringBuilder text, JobStepDto step, int number, string before, Func<JobStepDto, string> stepText, DateTimeOffset now)
    {
        text.Append(before);
        text.Append(CultureInfo.InvariantCulture, $"{number}. [{stepText(step)}] {OneLine(step.Label)}");
        if (step.StartedAt is { } started)
            text.Append(Separator).Append(Join(
                Field(Messages.Clipboard_Started, DisplayFormat.DateTime(started)),
                Field(Messages.Clipboard_Duration, JobRules.Elapsed(started, step.EndedAt, now))));
        if (!string.IsNullOrWhiteSpace(step.Message))
            foreach (var line in NormalizeNewLines(step.Message.Trim()).Split('\n'))
                text.Append("\n   ").Append(line);
        if (!string.IsNullOrWhiteSpace(step.Upid))
            text.Append("\n   ").Append(step.Upid.Trim());
        if (step.Manual is { Command: { } command } && !string.IsNullOrWhiteSpace(command))
            text.Append("\n   ").Append(Field(Messages.Clipboard_ManualCommand, command));
    }

    /// <summary>
    ///     Ceph check to copy, like <c>ceph health detail</c>: "HEALTH_WARN CODE : message", then its detail lines.
    /// </summary>
    public static string CephCheck(CephCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return Lines([$"{check.Severity} {check.Code} : {OneLine(check.Message)}", .. check.Details]);
    }

    private static string? Field(string label, string? value)
    {
        var text = OneLine(value);
        return text.Length == 0 ? null : $"{label} : {text}";
    }

    private static string Join(params string?[] parts) => string.Join(Separator, parts.Where(p => !string.IsNullOrEmpty(p)));

    // Value of a header field: on a single line, without surrounding spaces.
    private static string OneLine(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : string.Join(' ', NormalizeNewLines(value).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string NormalizeNewLines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
