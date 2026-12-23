using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "Fix the OS type" tool (pure core, tested): whether or not to reboot running VMs after the fix (wizard choice, "Do not
///     restart" by default). The type only applies at the next boot; a stopped VM is never started.
/// </summary>
public static class OsTypeRebootRules
{
    /// <summary>VM of the preview rebooted after its fix: reboot chosen and VM running.</summary>
    public static bool Planned(bool reboot, string status) => reboot && status == GuestStatuses.Running;

    /// <summary>At reboot time, on the VM read again: only if its fix succeeded and it is still running.</summary>
    public static bool ShouldReboot(bool corrected, GuestSummary? now) => corrected && now is { IsRunning: true, IsTemplate: false };

    /// <summary>Remark for a VM in the preview: why it is recognized as Linux, then what happens to a running VM.</summary>
    public static string? Reason(string? hint, bool reboot, string status)
    {
        var running = status == GuestStatuses.Running ? reboot ? Messages.Tool_OsType_RebootReason : Messages.Tool_OsType_NextBootReason : null;
        var parts = new[] { hint, running }.Where(p => !string.IsNullOrEmpty(p)).ToList();
        return parts.Count == 0 ? null : string.Join(Words.Semicolon, parts);
    }

    /// <summary>Note of the preview according to the choice.</summary>
    public static string Note(bool reboot) => reboot ? Messages.Tool_OsType_RebootNote : Messages.Tool_OsType_NoRebootNote;
}
