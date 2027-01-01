using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Tasks of a VM (pure core, tested): a VMID is reused after a deletion; the tasks of the old VM (up to and including its successful
///     "Deletion") are not those of the VM bearing this number today.
/// </summary>
public static class GuestTaskHistory
{
    /// <summary>Tasks after the last successful deletion of this VMID; all of them if there is none.</summary>
    public static IEnumerable<TaskDto> CurrentGuestOnly(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var list = tasks.ToList();
        var destroyed = list.Where(t => IsSuccessfulDestroy(t)).MaxBy(t => t.StartedAt);
        return destroyed is null ? list : list.Where(t => t.StartedAt > destroyed.StartedAt && t.Upid != destroyed.Upid);
    }

    /// <summary>VMID targeted by a task (target written in digits only); null for a node task, a storage task…</summary>
    public static int? VmId(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    /// <summary>Current name of the VM targeted by a task, read from the VMID → name table; null if the target is not a VMID or is not in it.</summary>
    public static string? NameIn(TaskDto task, IReadOnlyDictionary<int, string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return VmId(task) is { } id && names.TryGetValue(id, out var name) ? name : null;
    }

    /// <summary>
    ///     Name of the current VM given only to the tasks that are its own (list of all tasks): those of an old VM with the same VMID, up to
    ///     and including its deletion, keep their number only.
    /// </summary>
    public static IReadOnlyList<TaskDto> NameCurrentGuests(IEnumerable<TaskDto> tasks, Func<TaskDto, string?> currentName)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(currentName);
        var list = tasks.ToList();
        var destroyed = list.Where(t => IsSuccessfulDestroy(t) && t.TargetId is not null)
            .GroupBy(t => (t.DatacenterId, t.TargetId!))
            .ToDictionary(g => g.Key, g => g.Max(t => t.StartedAt));
        return list.Select(t => t.TargetId is { } id && destroyed.TryGetValue((t.DatacenterId, id), out var at) && t.StartedAt <= at
                ? t
                : currentName(t) is { } name ? t with { TargetName = name } : t)
            .ToList();
    }

    /// <summary>
    ///     Current name given back to the tasks made AFTER the last successful deletion of their VMID (read from the same list): they are
    ///     without any possible doubt those of the current VM, a name kept by the archive or the journal at the time of the task (inventory
    ///     then late, VMID reused) must not remain. Without a deletion in the list, or before it: the task is left as is.
    /// </summary>
    public static IReadOnlyList<TaskDto> RenameCurrentLife(IEnumerable<TaskDto> tasks, Func<TaskDto, string?> currentName)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(currentName);
        var list = tasks.ToList();
        var destroyed = list.Where(t => IsSuccessfulDestroy(t) && t.TargetId is not null)
            .GroupBy(t => (t.DatacenterId, t.TargetId!))
            .ToDictionary(g => g.Key, g => g.Max(t => t.StartedAt));
        return list.Select(t => t.TargetId is { } id && destroyed.TryGetValue((t.DatacenterId, id), out var at) && t.StartedAt > at && currentName(t) is { } name
                ? t with { TargetName = name }
                : t)
            .ToList();
    }

    /// <summary>
    ///     Last life of a deleted VM, from its successful "Deletion" tasks (the other tasks are ignored): after the previous deletion
    ///     (excluded), up to and including the last one. Null bounds: without a known deletion, all its tasks.
    /// </summary>
    public static (DateTimeOffset? After, DateTimeOffset? UpTo) LastLife(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var destroys = tasks.Where(IsSuccessfulDestroy).Select(t => t.StartedAt).Distinct().OrderByDescending(at => at).Take(2).ToList();
        return destroys.Count switch
        {
            0 => (null, null),
            1 => (null, destroys[0]),
            _ => (destroys[1], destroys[0])
        };
    }

    /// <summary>Task of the life bounded by <see cref="LastLife" /> (same one-second rule as <see cref="CurrentGuestOnly" />).</summary>
    public static bool InLife(TaskDto task, (DateTimeOffset? After, DateTimeOffset? UpTo) life)
    {
        ArgumentNullException.ThrowIfNull(task);
        return (life.After is not { } after || task.StartedAt > after) && (life.UpTo is not { } upTo || task.StartedAt <= upTo);
    }

    /// <summary>
    ///     End of the previous life of this VMID: the most recent of the known successful deletions, tasks (archive, live cluster list) and
    ///     {app} journal ("Delete"). The archive keeps the deletion with a 1 to 2 min delay: without the live list or the journal, a VM
    ///     recreated under the same number showed the clone task of the old one.
    /// </summary>
    public static DateTimeOffset? LastDestroyAt(IEnumerable<TaskDto> tasks, IEnumerable<AuditEntryDto> journal, int vmId)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(journal);
        var id = vmId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return tasks.Where(IsSuccessfulDestroy).Select(t => (DateTimeOffset?)t.StartedAt)
            .Concat(journal.Where(r => r.Action == AuditActions.Destroy && r.EntityId == id && r.Success).Select(r => (DateTimeOffset?)r.Timestamp))
            .Max();
    }

    /// <summary>
    ///     The last rollback to a snapshot did not finish and nothing has replaced or used the disks since (rollback, restore, start, stop): they may be
    ///     from two different dates. Read from the tasks of ONE VM; its lock no longer says it once removed.
    /// </summary>
    public static bool RollbackHalfway(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var last = tasks.Where(t => t.IsFinished && (IsRollback(t.Type) || (_SettlesDisks.Contains(t.Type) && TaskExitRules.Succeeded(t.State, t.ExitStatus))))
            .MaxBy(t => t.StartedAt);
        return last is not null && IsRollback(last.Type) && !TaskExitRules.Succeeded(last.State, last.ExitStatus);
    }

    private static bool IsRollback(string type) => type is "qmrollback" or "vzrollback";

    /// <summary>Done after a failed rollback, these tasks leave nothing to warn about: the disks were replaced, or the VM has already run on them.</summary>
    private static readonly HashSet<string> _SettlesDisks = new(
        ["qmrestore", "vzrestore", "qmstart", "vzstart", "qmstop", "vzstop", "qmshutdown", "vzshutdown", "qmreboot", "vzreboot"], StringComparer.Ordinal);

    /// <summary>Successful "Deletion" of a VM: it bounds the life of this VMID.</summary>
    public static bool IsSuccessfulDestroy(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return TaskExitRules.Succeeded(task.State, task.ExitStatus) && IsDestroy(task.Type);
    }

    /// <summary>Proxmox types of a VM or container deletion.</summary>
    public static readonly IReadOnlyList<string> DestroyTypes = ["qmdestroy", "vzdestroy"];

    private static bool IsDestroy(string type) => type is "qmdestroy" or "vzdestroy";
}
