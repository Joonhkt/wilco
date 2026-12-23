using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Power of a lab environment: what makes sense according to the state of its VMs.</summary>
public static class LaboReturnPoints
{
    /// <summary>"Start" makes sense as long as a VM is not running.</summary>
    public static bool CanStart(IReadOnlyList<LaboVmDto> vms) => vms.Any(v => v.Status != GuestStatuses.Running);

    /// <summary>"Stop" and "Reboot" make sense as long as a VM is running.</summary>
    public static bool CanStop(IReadOnlyList<LaboVmDto> vms) => vms.Any(v => v.Status == GuestStatuses.Running);
}
