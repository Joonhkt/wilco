using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Tasks started outside wilco (Proxmox interface, HA, scheduled backup), read back from a datacenter's "cluster/tasks": what is
///     sent live to the banner and the Tasks page. A running task appears once, its end once; a task followed by the application
///     stays with its tracking (never two sources for the same row). A short task, appeared and finished between two readings
///     (starting a VM in the Proxmox interface), is sent once, finished (otherwise it would never reach the task menu); at the first
///     reading of a datacenter, the already finished tasks are history: not pushed.
/// </summary>
public static class OutsideTaskRules
{
    /// <summary>
    ///     Next round: <paramref name="shown" /> the running tasks already pushed (by UPID), <paramref name="listed" /> the list read,
    ///     <paramref name="tracked" /> true for a task followed by the application, <paramref name="previous" /> the UPIDs of the reading
    ///     before (null: first reading of the datacenter).
    /// </summary>
    public static OutsideTaskStep Next(
        IReadOnlyDictionary<string, TaskDto> shown, IEnumerable<TaskDto> listed, Func<string, bool> tracked, IReadOnlySet<string>? previous = null)
    {
        var push = new List<TaskDto>();
        var running = new Dictionary<string, TaskDto>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in listed)
        {
            if (!seen.Add(task.Upid) || tracked(task.Upid))
                continue;
            var known = shown.ContainsKey(task.Upid);
            if (!task.IsFinished)
            {
                running[task.Upid] = task;
                if (!known)
                    push.Add(task);
            }
            else if (known || previous is not null && !previous.Contains(task.Upid))
                push.Add(task);
        }

        // Pushed as running, absent from the list (truncated list, silent node): its status is read separately; followed meanwhile: left to its tracking.
        var missing = shown.Values.Where(t => !seen.Contains(t.Upid) && !tracked(t.Upid)).ToList();
        return new OutsideTaskStep(push, running, missing, seen);
    }

    /// <summary>
    ///     Task gone from the list whose status stays unreadable (node off, rebooted): kept as running for
    ///     <paramref name="maxTries" /> rounds, then ended "unknown outcome" (like the application's tracking), never left running on the
    ///     banner.
    /// </summary>
    public static TaskDto? EndUnknown(TaskDto task, int tries, long maxTries, DateTimeOffset now, string reason) =>
        tries < maxTries ? null : task with { State = TaskState.Error, ExitStatus = reason, EndedAt = now };

    /// <summary>Rounds in a row without change (task appeared or finished); a change resets to zero.</summary>
    public static int Idle(int idle, bool changed) => changed ? 0 : idle + 1;

    /// <summary>
    ///     Wait before the next round: the normal interval, "calm" after <paramref name="calmAfter" /> rounds without change (never
    ///     shorter than the normal one).
    /// </summary>
    public static TimeSpan Delay(int idle, long calmAfter, TimeSpan normal, TimeSpan calm) => idle >= calmAfter && calm > normal ? calm : normal;
}

/// <summary>
///     <see cref="Push" />: appearances and ends to send; <see cref="Running" />: the running tasks pushed after this round;
///     <see cref="Missing" />: running in the previous round, absent from the list, to read one by one; <see cref="Listed" />: the
///     UPIDs of this reading (the <c>previous</c> of the next round).
/// </summary>
public sealed record OutsideTaskStep(IReadOnlyList<TaskDto> Push, IReadOnlyDictionary<string, TaskDto> Running, IReadOnlyList<TaskDto> Missing, IReadOnlySet<string> Listed);
