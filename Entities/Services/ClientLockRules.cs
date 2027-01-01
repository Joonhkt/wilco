using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Client lock (pure core): an operation in progress (Semaphore task launched for the client, sequence on its VMs, Proxmox task on one
///     of its VMs) blocks all its actions until it ends. The sequence wins (it knows where it stands), then the Semaphore task, then the
///     most recent Proxmox task. Console sessions lock nothing.
/// </summary>
public static class ClientLockRules
{
    /// <summary>Proxmox tasks that go with a console or a terminal: they last as long as the window is open, without keeping the VM busy.</summary>
    private static readonly HashSet<string> _Sessions = new(StringComparer.Ordinal) { "vncproxy", "vncshell", "termproxy", "spiceproxy", "spiceshell" };

    /// <summary>Does a running Proxmox task of this type keep the VM busy (everything except console sessions)?</summary>
    public static bool IsBusyTask(string? type) => !string.IsNullOrEmpty(type) && !_Sessions.Contains(type);

    /// <summary>
    ///     Lock of the client, or null: the sequence in progress, otherwise the most recent running Semaphore task (progress estimated from the
    ///     usual duration of its template), otherwise the most recent running Proxmox task on one of its VMs.
    /// </summary>
    /// <param name="sequence">Sequence in progress (already in the form of a lock), null otherwise.</param>
    /// <param name="runs">Semaphore tasks launched for the client and not finished yet.</param>
    /// <param name="typical">Usual duration of a task, per Semaphore template (previous successful tasks).</param>
    /// <param name="tasks">Proxmox tasks of the client's VMs (all of them: only the running ones that keep a VM busy count).</param>
    /// <param name="now">Now.</param>
    public static ClientLockDto? Compute(ClientLockDto? sequence, IEnumerable<ClientRunDto> runs, IReadOnlyDictionary<int, TimeSpan> typical,
        IEnumerable<TaskDto> tasks, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(typical);
        ArgumentNullException.ThrowIfNull(tasks);
        if (sequence is not null)
            return sequence;
        if (runs.Where(r => r.EndedAt is null).MaxBy(r => r.StartedAt) is { } run)
        {
            var (fraction, remaining) = typical.TryGetValue(run.TemplateId, out var duration) ? Progress(now - run.StartedAt, duration) : (null, null);
            return new ClientLockDto
            {
                Source = ClientLockSource.Semaphore, Title = run.Label, StartedAt = run.StartedAt, Fraction = fraction, Remaining = remaining, RunId = run.Id,
                User = run.User
            };
        }

        return tasks.Where(t => t.State == TaskState.Running && IsBusyTask(t.Type)).MaxBy(t => t.StartedAt) is { } task
            ? new ClientLockDto
            {
                Source = ClientLockSource.Proxmox, Title = task.Description ?? GuestSheetRules.LockTitle(null, task.Type), StartedAt = task.StartedAt, Upid = task.Upid,
                DatacenterId = task.DatacenterId, User = task.RequestedBy ?? task.ProxmoxUser
            }
            : null;
    }

    /// <summary>
    ///     Progress estimated from the usual duration: 95% at most as long as the task is running; remaining time unknown once the usual
    ///     duration is exceeded (or without a usual duration).
    /// </summary>
    public static (double? Fraction, TimeSpan? Remaining) Progress(TimeSpan elapsed, TimeSpan typical)
    {
        if (typical <= TimeSpan.Zero)
            return (null, null);
        var spent = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        var fraction = Math.Min(0.95, spent / typical);
        return (fraction, spent < typical ? typical - spent : null);
    }

    /// <summary>Usual duration of a template: the median of the last successful tasks (null if there are none).</summary>
    public static TimeSpan? Typical(IEnumerable<TimeSpan> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        var sorted = durations.Where(d => d > TimeSpan.Zero).Order().ToList();
        return sorted.Count == 0 ? null : sorted[sorted.Count / 2];
    }

    /// <summary>Lock of a sequence: VMs processed out of the total, progress in proportion.</summary>
    public static ClientLockDto Sequence(string title, DateTimeOffset startedAt, int done, int total, string? upid, string? datacenterId, string user) => new()
    {
        Source = ClientLockSource.Sequence, Title = title, StartedAt = startedAt, Done = done, Total = total,
        Fraction = total <= 0 ? null : Math.Clamp((double)done / total, 0, 1), Upid = upid, DatacenterId = datacenterId, User = user
    };

    /// <summary>The lock as shown: seen through a few VMs of the client only, neither who launched it nor its task or the count of the other VMs.</summary>
    public static ClientLockDto? Shown(ClientLockDto? running, bool partial) =>
        partial && running is not null ? running with { User = null, RunId = null, Upid = null, Done = null, Total = null } : running;

    /// <summary>
    ///     Sequence moving forward: VMs processed and current Proxmox task, progress recomputed (never the one from the launch, stuck at 0%);
    ///     title, start, total, datacenter and author kept.
    /// </summary>
    public static ClientLockDto Step(ClientLockDto running, int done, string? upid)
    {
        ArgumentNullException.ThrowIfNull(running);
        return Sequence(running.Title, running.StartedAt, done, running.Total ?? 0, upid, running.DatacenterId, running.User ?? "");
    }
}
