using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     "Free host RAM": VM balloon set right away to <paramref name="targetMb" /> (QEMU monitor, catalog action),
    ///     without touching the config; audited. <paramref name="restore" />: balloon given back (assigned RAM), attempted even on a VM
    ///     locked in the meantime. Refused for a container, a stopped VM, with the balloon disabled or a target out of bounds.
    /// </summary>
    Task<OperationResult> RamReclaimBalloonAsync(string datacenterId, int vmId, long targetMb, bool restore, AppUser user, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> RamReclaimBalloonAsync(string datacenterId, int vmId, long targetMb, bool restore, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (reading, memoryMb, _) = await ReadBalloonAsync(context, ct);
        // Given back without a target (Health "Give the balloons back"), or RAM of the VM lowered since: the assigned RAM read again now.
        if (restore && (targetMb <= 0 || targetMb > memoryMb))
            targetMb = memoryMb;
        if (!context.Guest.IsRunning)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.RamReclaim_NotRunning, context.Guest.Name));
        if (reading.BalloonMb == 0)
            throw ApiException.Validation(Messages.RamReclaim_Skip_BalloonDisabled);
        if (targetMb < Math.Min(RamReclaimRules.FloorMb, memoryMb) || targetMb > memoryMb)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Balloon_NowRefused, RamReclaimRules.FloorMb, memoryMb));
        return await ExecuteAsync(context, user, AuditActions.BalloonNow,
            string.Format(CultureInfo.CurrentCulture, restore ? Messages.RamReclaim_RestoreTask : Messages.Task_BalloonNow, context.Guest.Name, targetMb),
            $"balloon {targetMb}{(restore ? " (rendu)" : "")}",
            _ => SendBalloonAsync(context, user, targetMb, ct), checkLock: !restore, ct: ct);
    }
}
