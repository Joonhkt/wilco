using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Rules of a VM page (pure core, tested): color of the CPU and RAM according to the thresholds in Settings (the maximum of the last
///     24 hours is in UsagePeak), badge of the last backup (age and color), tasks that lock the VM and kind of lock shown by the banner.
/// </summary>
public static class GuestSheetRules
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Proxmox task types that keep the VM busy (backup, migration, snapshot, disk move, clone, restore).</summary>
    private static readonly HashSet<string> _LockingTypes = new(StringComparer.Ordinal)
    {
        "vzdump", "qmigrate", "vzmigrate", "hamigrate", "harelocate", "qmsnapshot", "vzsnapshot", "qmdelsnapshot", "vzdelsnapshot", "qmrollback", "vzrollback",
        "qmmove", "move_volume", "qmclone", "vzclone", "qmrestore", "vzrestore"
    };

    /// <summary>
    ///     Severity of a usage (CPU, RAM) from the two thresholds in Settings, in percent: none below the first, warning (orange) from the
    ///     first, critical (red) from the second.
    /// </summary>
    public static HealthSeverity? Usage(double fraction, double warningPercent, double criticalPercent)
    {
        var percent = fraction * 100;
        if (percent >= criticalPercent)
            return HealthSeverity.Critical;
        return percent >= warningPercent ? HealthSeverity.Warning : null;
    }

    /// <summary>Integer percentage of the tiles and of the maximum ("23 %", "100 %" at most).</summary>
    public static string WholePercent(double fraction) => DisplayFormat.WholePercent(fraction);

    /// <summary>
    ///     Color of the badge of the last successful backup: no severity (green) before the first threshold, warning (orange) from the first,
    ///     critical (red) from the second or without any backup.
    /// </summary>
    public static HealthSeverity? BackupAge(DateTimeOffset? lastBackup, DateTimeOffset now, double warningHours, double criticalHours)
    {
        if (lastBackup is not { } last)
            return HealthSeverity.Critical;
        var hours = (now - last).TotalHours;
        if (hours >= criticalHours)
            return HealthSeverity.Critical;
        return hours >= warningHours ? HealthSeverity.Warning : null;
    }

    /// <summary>Age of a badge: "35 min", "6h00", "3j 2h10" (one minute at least).</summary>
    public static string AgeLabel(TimeSpan age) => Durations.Format(age < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : age);

    /// <summary>Task that keeps the VM busy until it ends (backup, migration, snapshot, disk move…)?</summary>
    public static bool IsLockingTask(string? type) => type is not null && _LockingTypes.Contains(type);

    /// <summary>
    ///     Migration request to HA (hamigrate, harelocate): finished as soon as HA has taken it, the real migration (qmigrate) starts a few
    ///     seconds later; the banner waits for it instead of disappearing.
    /// </summary>
    public static bool IsHaRequest(string? taskType) => taskType is "hamigrate" or "harelocate";

    /// <summary>Banner task: the most recent running one among those keeping the VM busy, null if there is none.</summary>
    public static TaskDto? LockingTask(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return tasks.Where(t => t.State == TaskState.Running && IsLockingTask(t.Type)).MaxBy(t => t.StartedAt);
    }

    /// <summary>
    ///     Kind of lock at the head of the banner ("Backup running"): from the Proxmox lock, otherwise from the running task (disk move, which
    ///     does not set a lock in the configuration).
    /// </summary>
    public static string LockTitle(string? lockName, string? taskType)
    {
        var label = !string.IsNullOrEmpty(lockName)
            ? GuestFacts.LockLabel(lockName)!
            : taskType switch
            {
                "vzdump" => Messages.Ui_GuestLock_Backup,
                "qmigrate" or "vzmigrate" or "hamigrate" or "harelocate" => Messages.Ui_GuestLock_Migrate,
                "qmsnapshot" or "vzsnapshot" or "qmdelsnapshot" or "vzdelsnapshot" or "qmrollback" or "vzrollback" => Messages.Ui_GuestLock_Snapshot,
                "qmmove" or "move_volume" => Messages.Ui_GuestLock_DiskMove,
                "qmclone" or "vzclone" => Messages.Ui_GuestLock_Clone,
                "qmrestore" or "vzrestore" => Messages.Ui_GuestLock_Restore,
                "qmshutdown" or "vzshutdown" => Messages.Ui_GuestLock_Shutdown,
                "qmreboot" or "vzreboot" => Messages.Ui_GuestLock_Reboot,
                _ => Messages.Ui_GuestLock_Task
            };
        return char.ToUpper(label[0], _Culture) + label[1..];
    }

    /// <summary>Readable rate ("345,4 Mo/s", binary units like the rest of the application); null if unknown.</summary>
    public static string? RateLabel(double? bytesPerSecond) =>
        bytesPerSecond is > 0 and var rate ? DisplayFormat.Bytes((long)Math.Round(rate)) + "/s" : null;

    /// <summary>Phase of a migration ("copying disks", "copying memory"); null outside a migration or without a phase.</summary>
    public static string? PhaseLabel(TaskProgressPhase phase, string? taskType) =>
        taskType is "qmigrate" or "vzmigrate" or "hamigrate"
            ? phase switch
            {
                TaskProgressPhase.Disks => Messages.Ui_TaskPhase_Disks,
                TaskProgressPhase.Memory => Messages.Ui_TaskPhase_Memory,
                _ => null
            }
            : null;

    /// <summary>
    ///     Readable progress of a task (banner of the VM page, log window, task banner): phase of a migration, percentage, rate and time
    ///     remaining, separated by "·"; null without anything known. A migration or a move with nothing readable shows the last useful line of
    ///     its log (<see cref="TaskProgress.LastLine" />).
    /// </summary>
    public static string? ProgressText(TaskProgress? progress, string? taskType)
    {
        if (progress is null)
            return null;
        // Migration not at the copy yet (startup, tunnel): the bar moves by one point, the text says the stage rather than a "1 %".
        var beforeCopy = progress is { Phase: TaskProgressPhase.None, Restore: null, BytesPerSecond: null } && IsCopyTask(taskType) && !string.IsNullOrEmpty(progress.LastLine);
        var parts = new[]
        {
            PhaseLabel(progress.Phase, taskType), progress.Fraction is { } fraction && !beforeCopy ? WholePercent(fraction) : null, RateLabel(progress.BytesPerSecond),
            DisksLeftLabel(progress.Restore), RemainingLabel(progress.Remaining)
        }.Where(p => p is not null).ToList();
        if (parts.Count == 0 && IsCopyTask(taskType) && !string.IsNullOrEmpty(progress.LastLine))
            return progress.LastLine;
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Migration or move task: its bar is always shown while it runs, as an animated track when nothing is readable.</summary>
    public static bool IsCopyTask(string? taskType) => taskType is "qmigrate" or "vzmigrate" or "hamigrate" or "qmmove" or "move_volume";

    /// <summary>Remaining steps of a restore: "2 disks left"; null without a known disk or when all are done.</summary>
    public static string? DisksLeftLabel(RestoreProgress? restore) =>
        restore is { DisksLeft: > 0 and var left, Disks.Count: > 0 } ? Words.Format(left, Messages.Ui_TaskProgress_DisksLeft_One, Messages.Ui_TaskProgress_DisksLeft_Many) : null;

    /// <summary>Label of a disk of a restore: "scsi0 · 32,0 Go" (the size only once the disk has started: before, it is only estimated).</summary>
    public static string RestoreDiskText(RestoreDisk disk, int rank)
    {
        ArgumentNullException.ThrowIfNull(disk);
        var label = RestoreDiskLabel(disk, rank);
        return disk is { State: not RestoreDiskState.Waiting, TotalBytes: > 0 and var size } ? $"{label} · {DisplayFormat.Bytes((long)Math.Round(size))}" : label;
    }

    /// <summary>Name of a disk of a restore ("scsi0"), or "disk 2" (rank, from 1) as long as the log has not named it yet.</summary>
    public static string RestoreDiskLabel(RestoreDisk disk, int rank)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk.Name.Length > 0 ? disk.Name : string.Format(_Culture, Messages.Ui_TaskRestore_DiskN, rank);
    }

    /// <summary>Is the displayed page that of this VM: same datacenter and same VMID (a VMID repeats from one datacenter to another)?</summary>
    public static bool IsSameGuest(GuestDetailDto? shown, string datacenterId, int vmId) =>
        shown is not null && string.Equals(shown.Datacenter.Id, datacenterId, StringComparison.Ordinal) && shown.Summary.VmId == vmId;

    /// <summary>
    ///     Does a window of the address of a chained Health point ("?action=rename&amp;taken=…") open now? Only once the page of the VM of the
    ///     address is displayed (otherwise, during the reload, the page of the previous VM would carry the window) and only once.
    /// </summary>
    public static bool ShouldOpenChainedDialog(GuestDetailDto? shown, string datacenterId, int vmId, bool alreadyDone) =>
        !alreadyDone && IsSameGuest(shown, datacenterId, vmId);

    /// <summary>
    ///     "Autostart" alert: the running VM will not restart with its node, or the stopped one will start with it. Never for a template (it
    ///     does not start) nor under HA other than "ignored" (Proxmox ignores onboot there: HA starts the VM or leaves it stopped).
    /// </summary>
    public static bool OnbootMismatch(GuestDetailDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.Onboot != guest.Summary.IsRunning && !guest.Summary.IsTemplate && !(guest.HaManaged && guest.HaState != "ignored");
    }

    /// <summary>
    ///     "Move disks…" (square of the Disks tile, ?tab=disks link of the right-click): the function on the VM and at least one movable disk.
    /// </summary>
    public static bool CanMoveDisks(GuestDetailDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.Allows(Capabilities.VmDisks) && guest.Disks.Any(d => d.Movable);
    }

    /// <summary>
    ///     Readable remaining time: "less than a minute", "about 3 minutes", "about 1 h 10 min"; null when unknown.
    /// </summary>
    public static string? RemainingLabel(TimeSpan? remaining)
    {
        if (remaining is not { } r || r < TimeSpan.Zero)
            return null;
        if (r.TotalMinutes < 1)
            return Messages.Ui_TaskProgress_UnderAMinute;
        if (r.TotalHours < 1)
        {
            var minutes = (int)Math.Round(r.TotalMinutes);
            return Words.Format(minutes, Messages.Ui_TaskProgress_AboutOneMinute, Messages.Ui_TaskProgress_AboutMinutes);
        }

        return string.Format(_Culture, Messages.Ui_TaskProgress_AboutHours, (int)r.TotalHours, r.Minutes);
    }

    /// <summary>Power tasks tracked on the page (start, clean shutdown, restart), wherever they come from.</summary>
    private static readonly HashSet<string> _PowerTypes = new(StringComparer.Ordinal)
    {
        "qmstart", "vzstart", "qmshutdown", "vzshutdown", "qmreboot", "vzreboot"
    };

    /// <summary>
    ///     Start, stop or restart in progress (launched here or in Proxmox): the most recent one, null if there is none. The page shows it and
    ///     greys out Start, Shut down and Restart; only "Force stop" remains (<see cref="AllowedDuringPowerTask" />).
    /// </summary>
    public static TaskDto? PowerTask(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return tasks.Where(t => t.State == TaskState.Running && _PowerTypes.Contains(t.Type)).MaxBy(t => t.StartedAt);
    }

    /// <summary>Power task tracked by the page (start, clean shutdown, restart)?</summary>
    public static bool IsPowerTask(string? taskType) => taskType is not null && _PowerTypes.Contains(taskType);

    /// <summary>During a start, a stop or a restart in progress, only the forced stop remains possible.</summary>
    public static bool AllowedDuringPowerTask(PowerAction action) => action == PowerAction.Stop;

    /// <summary>
    ///     Like <see cref="Settling(string, string?, TimeSpan)" />, for the displayed page: only a task of this VM (the page switched to another
    ///     VM just after a start does not show "starting" on the new one). A task finished in failure (Shut down refused, timeout exceeded) is
    ///     not kept: the state will not follow, "stopping" and the greyed buttons are lifted at once.
    /// </summary>
    public static bool Settling(TaskDto task, GuestDetailDto guest, TimeSpan sinceEnd)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(guest);
        return task.State != TaskState.Error
               && string.Equals(task.DatacenterId, guest.Datacenter.Id, StringComparison.Ordinal)
               && task.TargetId == guest.Summary.VmId.ToString(CultureInfo.InvariantCulture)
               && Settling(task.Type, GuestFacts.EffectiveStatus(guest.Summary.Status, guest.QmpStatus), sinceEnd);
    }

    /// <summary>
    ///     Power task just finished whose state has not followed yet (Proxmox list one second late): the page keeps it for at most 10 s,
    ///     without going backwards ("stopped" with Start enabled at the end of a start).
    /// </summary>
    public static bool Settling(string taskType, string? status, TimeSpan sinceEnd)
    {
        if (sinceEnd > TimeSpan.FromSeconds(10))
            return false;
        var expected = taskType is "qmstart" or "vzstart" or "qmreboot" or "vzreboot" or "qmresume" or "vzresume" ? GuestStatuses.Running : GuestStatuses.Stopped;
        return status != expected;
    }

    /// <summary>
    ///     Reason for a power button greyed out by the VM state (tooltip): "Already running", "Already stopped", "Paused"…;
    ///     <paramref name="status" />: effective state (running, stopped, paused…).
    /// </summary>
    public static string PowerBlocker(PowerAction action, string? status, bool template = false) => (action, status) switch
    {
        _ when template => Messages.Ui_PowerBlocker_Template,
        (PowerAction.Start, GuestStatuses.Running) => Messages.Ui_PowerBlocker_Running,
        (PowerAction.Start or PowerAction.Suspend, GuestStatuses.Paused or GuestStatuses.Suspended) => Messages.Ui_PowerBlocker_Paused,
        (PowerAction.Resume, _) => Messages.Ui_PowerBlocker_NotPaused,
        (_, GuestStatuses.Stopped) => Messages.Ui_PowerBlocker_Stopped,
        _ => string.Format(_Culture, Messages.Ui_PowerBlocker_State, GuestFacts.StatusLabel(status))
    };

    /// <summary>Kind of the power task in progress ("stopping").</summary>
    public static string PowerTaskLabel(string taskType) => taskType switch
    {
        "qmstart" or "vzstart" => Messages.Ui_GuestLock_Start,
        "qmreboot" or "vzreboot" => Messages.Ui_GuestLock_Reboot,
        _ => Messages.Ui_GuestLock_Shutdown
    };

    /// <summary>"for 1 min 20 · launched in Proxmox" (or "launched by PO" for a wilco task).</summary>
    public static string PowerTaskDetail(TaskDto task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        var since = string.Format(_Culture, Messages.Ui_PowerTask_Since, ElapsedLabel(now - task.StartedAt));
        var origin = string.IsNullOrEmpty(task.RequestedBy) ? Messages.Ui_PowerTask_FromProxmox : string.Format(_Culture, Messages.Ui_PowerTask_By, task.RequestedBy);
        return $"{since} · {origin}";
    }

    /// <summary>Elapsed time: "40 s", "1 min", "1h05" (<see cref="Durations.Format(TimeSpan)" />).</summary>
    public static string ElapsedLabel(TimeSpan elapsed) => Durations.Format(elapsed);
}
