using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Possible lifecycle actions according to the type and state of a VM/CT.
///     Shared by the API (409 refusal) and the front end (active buttons): the two cannot diverge.
/// </summary>
public static class GuestPowerRules
{
    /// <summary>Possible actions.</summary>
    /// <param name="type">QEMU or LXC.</param>
    /// <param name="status">Proxmox status (running, stopped, paused, suspended...).</param>
    /// <param name="qmpStatus">QMP status of a running QEMU VM (running, paused...), if known.</param>
    /// <param name="isTemplate">A template cannot be started.</param>
    public static IReadOnlyList<PowerAction> Allowed(GuestType type, string status, string? qmpStatus = null, bool isTemplate = false)
    {
        if (isTemplate)
            return [];

        // A VM that waits for the rest of its copy has no system to shut down or restart: only the stop, to delete it.
        if (status == GuestStatuses.Running && qmpStatus == GuestStatuses.InMigrate)
            return [PowerAction.Stop];

        var paused = status is GuestStatuses.Paused or GuestStatuses.Suspended || qmpStatus is GuestStatuses.Paused or GuestStatuses.Suspended or "prelaunch";

        if (status == GuestStatuses.Running && !paused)
        {
            return type == GuestType.Qemu
                ? [PowerAction.Shutdown, PowerAction.Stop, PowerAction.Reboot, PowerAction.Reset, PowerAction.Suspend]
                : [PowerAction.Shutdown, PowerAction.Stop, PowerAction.Reboot, PowerAction.Suspend];
        }

        if (paused)
            return [PowerAction.Resume, PowerAction.Stop];

        return status == GuestStatuses.Stopped ? [PowerAction.Start] : [];
    }

    public static bool IsAllowed(PowerAction action, GuestType type, string status, string? qmpStatus = null, bool isTemplate = false) =>
        Allowed(type, status, qmpStatus, isTemplate).Contains(action);

    /// <summary>Actions that cut the service without the guest OS having a say.</summary>
    public static bool IsDestructive(PowerAction action) => action is PowerAction.Stop or PowerAction.Reset;

    /// <summary>Clean shutdown (qmshutdown or vzshutdown task): on failure, the toast offers "Force stop".</summary>
    public static bool IsShutdownTask(string? taskType) => taskType is "qmshutdown" or "vzshutdown";

    /// <summary>
    ///     "Force stop" on the line of a Shut down left unanswered: only as long as nothing has followed on the VM (forced stop, start,
    ///     restart, new Shut down); afterwards, the VM is no longer "stopping" and a click would force a VM that may have started again.
    /// </summary>
    public static bool ForceStopStillUseful(TaskDto shutdown, IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(tasks);
        return shutdown.State == TaskState.Error && IsShutdownTask(shutdown.Type)
               && !tasks.Any(t => t.Upid != shutdown.Upid && t.DatacenterId == shutdown.DatacenterId && t.TargetId == shutdown.TargetId
                                  && t.StartedAt >= shutdown.StartedAt && _PowerTasks.Contains(t.Type));
    }

    /// <summary>Shut down cut by a forced stop launched while it was waiting for the OS: interrupted, not "the OS did not answer".</summary>
    public static bool InterruptedByForceStop(TaskDto shutdown, IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(shutdown);
        ArgumentNullException.ThrowIfNull(tasks);
        return IsShutdownTask(shutdown.Type) && shutdown.State == TaskState.Error
               && tasks.Any(t => t.DatacenterId == shutdown.DatacenterId && t.TargetId == shutdown.TargetId && t.Type is "qmstop" or "vzstop"
                                 && t.StartedAt >= shutdown.StartedAt && (shutdown.EndedAt is not { } end || t.StartedAt <= end));
    }

    private static readonly HashSet<string> _PowerTasks =
        new(["qmstop", "qmstart", "qmreboot", "qmshutdown", "qmreset", "qmresume", "vzstop", "vzstart", "vzreboot", "vzshutdown"], StringComparer.Ordinal);

    /// <summary>
    ///     Test datacenter: Start goes in one click, without a window (toast and banner only); in production, the window (target and arming)
    ///     remains. An action that comes from the address (<paramref name="fromAddress" />) is always asked: following a link starts nothing.
    /// </summary>
    public static bool StartsInOneClick(PowerAction action, DatacenterProtection protection, bool fromAddress = false) =>
        action == PowerAction.Start && protection == DatacenterProtection.Test && !fromAddress;

    /// <summary>"Autostart" of a test VM: in one click, without a window, like Start.</summary>
    public static bool OnbootInOneClick(DatacenterProtection protection) => protection == DatacenterProtection.Test;
}
