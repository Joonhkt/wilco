using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Pops" rule: an action that is part of a global action (a maintenance, for example) raises only one signal, not one
///     per machine migration. A task that is a step of a job (maintenance, evacuation, move, bulk action, backup
///     plan…) raises no signal by itself (line of My tasks that appears or ends, reload of the bell): only the job raises
///     one, at its end; the failure of a step stays visible in the job. A task on its own keeps its behaviour.
/// </summary>
public static class PopRules
{
    /// <summary>
    ///     True for a task on its own; false for the step of a job or a part of a bulk action (the job or the action raises the signal, only
    ///     once, at its end).
    /// </summary>
    public static bool RaisesPop(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.JobId is null && task.BulkId is null;
    }

    /// <summary>
    ///     True for a line of a task on its own, of the bulk action (its end) and for a known job (its end). False for the steps of a job not yet
    ///     known to the page (or
    ///     unreadable for the person): its end is not known, each step that ended would make a line.
    /// </summary>
    public static bool RaisesPop(TaskTrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.IsJob ? entry.Job is not null : entry.IsBulk || entry.Tasks.All(RaisesPop);
    }
}
