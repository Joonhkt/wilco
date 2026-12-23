using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the lock of a VM busy with a task (backup, migration, snapshot, disk move, clone, restore): every write is refused until
///     it ends, by the API (409) as well as by the interface (VM page greyed out, inventory that excludes it from actions). Only the console
///     and reads remain open. A hibernated VM ("suspended" lock) is not busy: it is resumed by starting it.
/// </summary>
public static partial class GuestLockRules
{
    /// <summary>
    ///     Proxmox refusal of a write on a VM locked between the reading of its lock and the write (two actions at the same instant):
    ///     "VM is locked (migrate)", "VM 103 is locked (backup)", "CT 103 is locked (snapshot)". Returns the lock, null for another refusal.
    /// </summary>
    public static string? LockedByProxmox(string? message) =>
        message is not null && ProxmoxLocked().Match(message) is { Success: true } match && IsBusyLock(match.Groups["lock"].Value) ? match.Groups["lock"].Value : null;

    [GeneratedRegex(@"\b(?:VM|CT)(?: \d+)? is locked \((?<lock>[a-z-]+)\)")]
    private static partial Regex ProxmoxLocked();

    /// <summary>Configuration locks that do not signal a running task.</summary>
    private static readonly HashSet<string> _Idle = new(StringComparer.Ordinal) { "suspended" };

    /// <summary>Proxmox lock that keeps the VM busy (everything except "suspended").</summary>
    public static bool IsBusyLock(string? lockName) => !string.IsNullOrEmpty(lockName) && !_Idle.Contains(lockName);

    /// <summary>The VM is busy: lock in its configuration, or a running task that keeps it busy (a disk move does not set a lock).</summary>
    public static bool IsLocked(string? lockName, IEnumerable<TaskDto> tasks) => IsBusyLock(lockName) || GuestSheetRules.LockingTask(tasks) is not null;

    /// <summary>
    ///     Running task that holds the VM configuration: those that keep it busy (<see cref="GuestSheetRules.IsLockingTask" />), plus a restart or
    ///     a clean shutdown (Proxmox refuses any other write while they last: "can't lock file … got timeout"); a clean shutdown no longer counts
    ///     once the VM is stopped (cluster task list lagging). Seen by the API only: the page leaves its buttons active, a request then waits in
    ///     yellow.
    /// </summary>
    public static bool HoldsConfig(TaskDto task, string? guestStatus)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.State == TaskState.Running
               && (GuestSheetRules.IsLockingTask(task.Type) || task.Type is "qmreboot" or "vzreboot"
                   || (task.Type is "qmshutdown" or "vzshutdown" && guestStatus != GuestStatuses.Stopped));
    }

    /// <summary>
    ///     "Force stop" during a clean shutdown (overrule-shutdown): only a power-off holds the VM, with no other lock; the forced stop
    ///     interrupts it at once, without waiting nor "VM busy".
    /// </summary>
    public static bool OnlyShutdownRunning(string? lockName, IEnumerable<TaskDto> tasks, string? guestStatus = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var held = tasks.Where(t => HoldsConfig(t, guestStatus)).ToList();
        return !IsBusyLock(lockName) && held.Count > 0 && held.All(t => GuestPowerRules.IsShutdownTask(t.Type));
    }

    /// <summary>
    ///     Reason for a refusal ("VM locked by the running task (migration running): …"), null if the VM is free;
    ///     <paramref name="guestStatus" />: VM state read again (<see cref="HoldsConfig" />).
    /// </summary>
    public static string? Reason(string? lockName, IEnumerable<TaskDto> tasks, string? guestStatus = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var task = tasks.Where(t => HoldsConfig(t, guestStatus)).MaxBy(t => t.StartedAt);
        if (!IsBusyLock(lockName) && task is null)
            return null;
        var what = GuestSheetRules.LockTitle(IsBusyLock(lockName) ? lockName : null, task?.Type);
        return string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_LockedByTask, what.ToLower(CultureInfo.CurrentCulture));
    }

    /// <summary>
    ///     Running task that holds the VM: its own (same number), a backup job of its node (vzdump without a number) for a "backup" lock,
    ///     any clone for a "clone" lock (it carries the number of the source), a shutdown or a restart (<see cref="HoldsConfig" />);
    ///     null if none.
    /// </summary>
    public static TaskDto? HoldingTask(int vmId, string node, string? lockName, IEnumerable<TaskDto> tasks, string? guestStatus = null)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var running = tasks.Where(t => HoldsConfig(t, guestStatus)).ToList();
        return running.Where(t => Concerns(t, vmId, node, lockName)).MaxBy(t => t.StartedAt);
    }

    /// <summary>Leftover lock: set, other than "suspended", while no task holds the VM (crashed backup or migration).</summary>
    public static bool IsStale(int vmId, string node, string? lockName, IEnumerable<TaskDto> tasks) =>
        IsBusyLock(lockName) && HoldingTask(vmId, node, lockName, tasks) is null;

    /// <summary>Finished task at the origin of a leftover lock: the most recent of the same kind on the VM (or backup job of its node).</summary>
    public static TaskDto? OriginTask(int vmId, string node, string? lockName, IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var types = LockTaskTypes(lockName);
        return tasks.Where(t => t.State != TaskState.Running && (types?.Contains(t.Type) ?? GuestSheetRules.IsLockingTask(t.Type)) && Concerns(t, vmId, node, lockName))
            .MaxBy(t => t.EndedAt ?? t.StartedAt);
    }

    /// <summary>
    ///     Error lines of the log of the original task (at most <paramref name="max" />): those of Proxmox ("ERROR", "failed"), first those
    ///     that name the VM (a backup job handles several).
    /// </summary>
    public static IReadOnlyList<string> OriginErrors(IEnumerable<string?> lines, int vmId, int max = 3)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var errors = lines.OfType<string>().Select(l => l.Trim())
            .Where(l => l.Contains("ERROR", StringComparison.Ordinal) || l.Contains("failed", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).ToList();
        var name = string.Create(CultureInfo.InvariantCulture, $"VM {vmId}");
        var mine = errors.Where(l => l.Contains(name + " ", StringComparison.Ordinal) || l.EndsWith(name, StringComparison.Ordinal)).ToList();
        return (mine.Count > 0 ? mine : errors).Take(max).ToList();
    }

    /// <summary>Task types that set this lock; null: any type that keeps a VM busy.</summary>
    private static string[]? LockTaskTypes(string? lockName) => lockName switch
    {
        "backup" => ["vzdump"],
        "migrate" => ["qmigrate", "vzmigrate", "hamigrate", "harelocate"],
        "clone" => ["qmclone", "vzclone"],
        "snapshot" => ["qmsnapshot", "vzsnapshot"],
        "snapshot-delete" => ["qmdelsnapshot", "vzdelsnapshot"],
        "rollback" => ["qmrollback", "vzrollback"],
        "create" => ["qmcreate", "vzcreate", "qmrestore", "vzrestore"],
        _ => null
    };

    private static bool Concerns(TaskDto task, int vmId, string node, string? lockName) =>
        task.TargetId == vmId.ToString(CultureInfo.InvariantCulture)
        || (lockName == "backup" && task.Type == "vzdump" && string.IsNullOrEmpty(task.TargetId) && string.Equals(task.Node, node, StringComparison.Ordinal))
        || (lockName == "clone" && task.Type is "qmclone" or "vzclone");

    /// <summary>Hover text of a button greyed out by the lock.</summary>
    public static string Tooltip => Messages.Ui_Guest_LockedTooltip;

    /// <summary>
    ///     Hibernated VM ("suspended" lock, RAM on disk): Proxmox refuses any modification ("VM is locked (suspended)") until it is started,
    ///     which resumes it; the reason for the greyed actions, null otherwise. Starting remains allowed.
    /// </summary>
    public static string? HibernatedReason(string? lockName) => lockName == "suspended" ? Messages.Ui_Guest_HibernatedTooltip : null;

    /// <summary>
    ///     Operation already waiting for this VM to be released (job "pending" not finished, launched from its page): only one at a time;
    ///     null if there is none.
    /// </summary>
    public static JobDto? PendingWait(IEnumerable<JobDto> jobs, string origin)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.FirstOrDefault(j => j.Tool == ToolIds.LockWait && !j.IsFinished && string.Equals(j.Origin, origin, StringComparison.Ordinal));
    }
}
