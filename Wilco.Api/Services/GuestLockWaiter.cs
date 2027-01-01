using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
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
    HealthAfterChange health, IAuditService audit, IRelocationStore relocations, QueuedRight right)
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
            var judge = right.Capture();
            var steps = new List<JobStep>
            {
                new(string.Format(CultureInfo.CurrentCulture, Messages.Lock_WaitStep, locked.GuestName), (context, token) => WaitAsync(datacenterId, vmId, context, token)) { Guard = true },
                new(label, async (context, token) =>
                {
                    if (await guests.EnsureSameGuestAsync(identity, token) == GuestIdentityMatch.Gone)
                        throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Lock_GuestGone, vmId, locked.GuestName));
                    // Asked before the wait: the right is that of now, once for every action.
                    if (judge is not null)
                        await judge(token);
                    // The operation's warning (e.g. old volumes kept) must not get lost in the job.
                    var result = await operation(token);
                    if (result.Warning is { } warning)
                        context.Warn(warning);
                    return result.Upid;
                })
            };
            job = await jobs.StartAsync(ToolIds.LockWait, string.Format(CultureInfo.CurrentCulture, Messages.Lock_JobTitle, locked.GuestName, label),
                locked.Datacenter, user, steps, 1, origin, OperationCodes.ForAudit(auditAction, AuditEntityTypes.FromGuest(locked.Type)));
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
        var locked = await guests.GetLockAsync(datacenterId, vmId, ct);
        if (locked is { Stale: false })
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockBusy, locked.What));
        var copyAt = await StartsBesideItsCopyAsync(datacenterId, vmId, ct);
        if (locked is null)
        {
            if (copyAt is null)
                return new OperationResult();
            await guests.RelocationNetworkAsync(datacenterId, vmId, _NotWithTheNode, user, ct);
            return Unlocked((await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.Name, copyAt);
        }

        // Two orders, a single action: they share its number.
        if (copyAt is not null && OperationScope.Current is null && OperationCodes.ForAudit(AuditActions.GuestUnlock, AuditEntityTypes.FromGuest(locked.Type)) is { } code)
            OperationScope.Current = await audit.ReserveNumberAsync(code, locked.Datacenter, ct);
        var run = await ssh.RunAsync(locked.Datacenter, locked.Node, NodeSshCommand.Unlock, user, static _ => Task.CompletedTask, ct,
            NodeSshRules.UnlockArgument(vmId));
        inventory.Invalidate(datacenterId);
        if (!run.Success)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockFailed, locked.GuestName, run.Error));
        if (copyAt is not null)
            try
            {
                await guests.RelocationNetworkAsync(datacenterId, vmId, _NotWithTheNode, user, ct);
            }
            catch (ApiException ex)
            {
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockedStillStarts, locked.GuestName, ex.Message));
            }

        // The "locked" item of Health disappears without waiting for the next scheduled check.
        health.Request(datacenterId);
        return copyAt is null ? new OperationResult() : Unlocked(locked.GuestName, copyAt);
    }

    private static OperationResult Unlocked(string name, string copyAt) =>
        new() { Done = string.Format(CultureInfo.CurrentCulture, Messages.Lock_UnlockedBesideCopy, name, copyAt) };

    private static readonly Dictionary<string, string?> _NotWithTheNode = new() { ["onboot"] = "0" };

    /// <summary>
    ///     Datacenter of its copy, for the stopped original of a move that only its lock keeps from starting with its node, beside this copy; null
    ///     otherwise. A copy that cannot be read counts as there.
    /// </summary>
    private async Task<string?> StartsBesideItsCopyAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var moves = (await relocations.KeptAsync(ct)).Concat(await relocations.UnfinishedAsync(datacenterId, [vmId], ct))
            .Where(r => r.KeptOnSource && r.SourceId == datacenterId && r.VmId == vmId).DistinctBy(r => r.Id).ToList();
        if (moves.Count == 0 || (await inventory.FindGuestAsync(datacenterId, vmId, ct)).Guest.IsRunning)
            return null;
        var original = await guests.GetRawConfigAsync(datacenterId, vmId, ct);
        if (!RelocationService.StartsWithNode(original))
            return null;
        // An unfinished copy never runs: the original is the only one that can start with its node.
        var cut = await guests.CutCopyAsync(datacenterId, vmId, ct) is { Silent: false } half ? half.DestinationName : null;
        foreach (var move in moves.Where(m => cut is null || m.DestinationName != cut))
            try
            {
                if (RelocationService.SameMachine(move.Type, original, await guests.GetRawConfigAsync(move.DestinationId, move.ArrivalVmId, ct)))
                    return move.DestinationName;
            }
            catch (ApiException ex)
            {
                if (ex.Code != ApiErrorCodes.NotFound)
                    return move.DestinationName;
            }

        return null;
    }

    /// <summary>First step of the job: VM free, the operation starts.</summary>
    private async Task<string?> WaitAsync(string datacenterId, int vmId, JobStepContext context, CancellationToken ct)
    {
        await guests.WaitUnlockedAsync(datacenterId, vmId, context, ct);
        await context.ReportAsync(Messages.Lock_Freed);
        return null;
    }
}
