using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Texts of the Copy button for the connectors of the Clients area: log of a Semaphore task.</summary>
public static partial class ClipboardText
{
    /// <summary>
    ///     Log of a Semaphore task to copy: the header line (task, template, project, status, start, duration, person or account that
    ///     launched it), the variables passed at launch if there are any, an empty line, then the log as displayed (time and text).
    /// </summary>
    /// <param name="task">Displayed task.</param>
    /// <param name="output">Log read (empty if it has not been read yet).</param>
    /// <param name="projectName">Name of the project, if known.</param>
    /// <param name="now">Time of the copy: duration of a task still in progress.</param>
    public static string SemaphoreTask(SemaphoreTaskDto task, IReadOnlyList<SemaphoreOutputLine> output, string? projectName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(output);

        var header = Join(
            string.Format(CultureInfo.CurrentCulture, Messages.Clipboard_SemaphoreTask, task.Id),
            Field(Messages.Clipboard_Template, task.TemplateName ?? task.TemplateId.ToString(CultureInfo.InvariantCulture)),
            Field(Messages.Clipboard_Project, projectName),
            Field(Messages.Clipboard_Status, ConnectorText.TaskStatus(task.Status)),
            Field(Messages.Clipboard_Started, task.Start is { } start ? DisplayFormat.DateTime(start) : null),
            Field(Messages.Clipboard_Ended, task.End is { } end ? DisplayFormat.DateTime(end) : null),
            Field(Messages.Clipboard_Duration, task.Start is null ? null : ConnectorText.Duration(task, now)),
            Field(Messages.Clipboard_LaunchedBy, task.User));
        if (ConnectorText.HasVars(task.ExtraVarsJson))
            header += "\n" + Field(Messages.Clipboard_Variables, task.ExtraVarsJson);
        var body = SemaphoreOutput(output);
        return body.Length == 0 ? header : $"{header}\n\n{body}";
    }

    /// <summary>Log of a Semaphore task as displayed: one line per output, preceded by its local time (HH:mm:ss).</summary>
    public static string SemaphoreOutput(IReadOnlyList<SemaphoreOutputLine> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return Lines(output.Select(l => $"{l.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {l.Output}"));
    }
}
