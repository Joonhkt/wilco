using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Operation on a locked VM: instead of a refusal, it waits for the VM to be free, in yellow, with the estimated time
///     of its release, then starts on its own. A two-step job: wait (lock re-read, requester's arming kept, at most
///     "Waiting operation: maximum duration"), then the operation as requested, replayed with its checks, its audit and the
///     follow-up of its task. Lock left without a task (crashed backup): removed through the maintenance SSH key (qm or pct unlock).
/// </summary>
public interface IGuestLockWaiter
{
    /// <summary>
    ///     Starts the operation if the VM is free. Busy: <see cref="ApiErrorCodes.GuestBusy" /> refusal (what it is running), unless
    ///     <paramref name="queue" /> ("Queue" accepted): queued in a job, only one at a time per VM.
    /// </summary>
    Task<OperationResult> RunAsync(string datacenterId, int vmId, AppUser user, string auditAction,
        Func<CancellationToken, Task<OperationResult>> operation, bool queue, CancellationToken ct);

    /// <summary>Removes a lock left without a task; refused if a task still holds the VM (to be stopped first), no effect if it is free.</summary>
    Task<OperationResult> UnlockAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);
}

/// <summary>"VM locked" refusal of a request that can wait (<see cref="GuestLockWaiter.Waitable" />): not audited, queued.</summary>
internal sealed class GuestLockedException(string message) : ApiException(ApiErrorCodes.InvalidState, message, StatusCodes.Status409Conflict);

internal sealed class GuestLockWaiter(IGuestOperationsService guests, IJobRunner jobs, NodeSshService ssh, IInventoryService inventory, TimeProvider time,
    HealthAfterChange health)
    : IGuestLockWaiter, IDisposable
{
    /// <summary>
    ///     True during a request that can wait: the "VM locked" refusal then becomes <see cref="GuestLockedException" />, thrown
    ///     after all the other checks of the operation (an invalid request is still refused right away).
    /// </summary>
    internal static readonly AsyncLocal<bool> Waitable = new();

    /// <summary>
    ///     Job step in progress (set by the JobRunner): on a locked VM, the operation waits in yellow for its release on this
    ///     step, then resumes, instead of failing (maintenance, rebalancing, bulk migration…).
    /// </summary>
    internal static readonly AsyncLocal<JobStepContext?> Step = new();

    /// <summary>Queue of a single action per VM: checking that none is waiting then starting one's own, one call at a time.</summary>
    private readonly SemaphoreSlim _QueueGate = new(1, 1);

    public void Dispose() => _QueueGate.Dispose();

    public async Task<OperationResult> RunAsync(string datacenterId, int vmId, AppUser user, string auditAction,
        Func<CancellationToken, Task<OperationResult>> operation, bool queue, CancellationToken ct)
    {
        GuestLockInfo? locked = null;
        Waitable.Value = true;
        try
        {
            return await operation(ct);
        }
        catch (GuestLockedException)
        {
            // Released in the meantime: the operation starts again at once, with the ordinary refusal if it was taken again.
            locked = await guests.GetLockAsync(datacenterId, vmId, ct);
        }
        finally
        {
            Waitable.Value = false;
        }

        if (locked is null)
            return await operation(ct);

        // Offered, not imposed: without the person's agreement, it says what the VM is running and waits for their answer.
        var now = time.GetUtcNow();
        // An action is already waiting on this VM: refused outright, without offering to add another.
        var origin = $"/datacenters/{Uri.EscapeDataString(datacenterId)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}";
        JobDto job;
        // Only one waiting action per VM, even requested from two stations at the same instant: the check and the job launch happen
        // under a lock (otherwise both see the queue empty and both get through).
        await _QueueGate.WaitAsync(ct);
        try
        {
            if (GuestLockRules.PendingWait(jobs.GetRecent(), origin) is { } pending)
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Lock_AlreadyQueued, locked.GuestName, pending.Title));
            if (!queue)
                throw new ApiException(ApiErrorCodes.GuestBusy, string.Format(CultureInfo.CurrentCulture, Messages.Lock_Busy, locked.GuestName,
                    locked.Waiting(now, time.LocalTimeZone)), StatusCodes.Status409Conflict);

            var label = AuditDisplay.ActionLabel(auditAction);
            // VM carrying the number when queued: re-read before the action (retry included), never another VM recreated under this number.
            var identity = await guests.CaptureIdentityAsync(datacenterId, vmId, ct);
            var steps = new List<JobStep>
            {
                new(string.Format(CultureInfo.CurrentCulture, Messages.Lock_WaitStep, locked.GuestName), (context, token) => WaitAsync(datacenterId, vmId, context, token)),
                new(label, async (context, token) =>
                {
                    if (await guests.EnsureSameGuestAsync(identity, token) == GuestIdentityMatch.Gone)
                        throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Lock_GuestGone, vmId, locked.GuestName));
                    // The operation's warning (e.g. old volumes kept) must not get lost in the job.
                    var result = await operation(token);
                    if (result.Warning is { } warning)
                        context.Warn(warning);
                    return result.Upid;
                })
            };
            job = await jobs.StartAsync(ToolIds.LockWait, string.Format(CultureInfo.CurrentCulture, Messages.Lock_JobTitle, locked.GuestName, label),
                locked.Datacenter, user, steps, 1, origin);
        }
        finally
        {
            _QueueGate.Release();
        }

        return new OperationResult
        {
            Job = job, Waiting = string.Format(CultureInfo.CurrentCulture, Messages.Lock_Queued, locked.Waiting(now, time.LocalTimeZone))
        };
    }

    public async Task<OperationResult> UnlockAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        if (await guests.GetLockAsync(datacenterId, vmId, ct) is not { } locked)
            return new OperationResult();
        if (!locked.Stale)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockBusy, locked.What));
        var run = await ssh.RunAsync(locked.Datacenter, locked.Node, NodeSshCommand.Unlock, user, static _ => Task.CompletedTask, ct,
            NodeSshRules.UnlockArgument(vmId));
        inventory.Invalidate(datacenterId);
        if (!run.Success)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockFailed, locked.GuestName, run.Error));
        // The "locked" item of Health disappears without waiting for the next scheduled check.
        health.Request(datacenterId);
        return new OperationResult();
    }

    /// <summary>First step of the job: VM free, the operation starts.</summary>
    private async Task<string?> WaitAsync(string datacenterId, int vmId, JobStepContext context, CancellationToken ct)
    {
        await guests.WaitUnlockedAsync(datacenterId, vmId, context, ct);
        await context.ReportAsync(Messages.Lock_Freed);
        return null;
    }
}
