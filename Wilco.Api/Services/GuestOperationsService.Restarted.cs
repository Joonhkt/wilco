using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     After a "Restart": its task awaited (<paramref name="upid" />; null: already done), then the VM read again until it runs. Proxmox ends that
    ///     task at the stop and starts the VM in another one, which may fail (CPU refused, not enough RAM). False: the task itself failed, it says
    ///     why. Throws if the VM stays off (noted for Health) or cannot be read again.
    /// </summary>
    Task<bool> EnsureRestartedAsync(string datacenterId, int vmId, string? upid, CancellationToken ct);

    /// <summary>After a stop whose task is done: the VM read again until it is off (under HA, that task only forwards the request); throws if it still runs.</summary>
    Task EnsureStoppedAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Starts a VM that wilco stopped for an operation (its identity is the business of the caller) and reads it again: never throws for a refused or
    ///     failed start, <see cref="StoppedGuestStart.Said" /> says what became of it. Still off: noted for Health.
    /// </summary>
    Task<StoppedGuestStart> StartStoppedGuestAsync(string datacenterId, int vmId, string name, AppUser user, CancellationToken ct);
}

/// <summary>What became of a VM that wilco stopped then wanted to start again.</summary>
/// <param name="Running">True: seen running; false: seen off; null: it could not be read.</param>
/// <param name="Said">Whole sentence, to add to the message of the operation.</param>
/// <param name="Upid">Its start task, if Proxmox gave one.</param>
public sealed record StoppedGuestStart(bool? Running, string Said, string? Upid = null);

/// <summary>What Proxmox says of a VM once wilco has restarted or started it: read again, never assumed.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<bool> EnsureRestartedAsync(string datacenterId, int vmId, string? upid, CancellationToken ct)
    {
        if (upid is not null && (await tracker.WaitAsync(upid, ct)).State is not (TaskState.Ok or TaskState.Warning))
            return false;
        var (running, seen) = await ReadRunningAsync(datacenterId, vmId, ct);
        if (running == true)
            return true;
        if (running is null || seen is null)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restart_Unread,
                seen?.DisplayName ?? vmId.ToString(CultureInfo.InvariantCulture)));
        await NoteLeftOffAsync(seen);
        throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restart_LeftOff, seen.DisplayName));
    }

    public async Task EnsureStoppedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        if (!await SeenStoppedAsync(context, ct))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Stuck_ShutdownFailed, context.DisplayName));
        // The list kept in memory may still say that it runs.
        inventory.Invalidate(datacenterId);
    }

    public async Task<StoppedGuestStart> StartStoppedGuestAsync(string datacenterId, int vmId, string name, AppUser user, CancellationToken ct)
    {
        string? upid = null, refused = null;
        try
        {
            upid = await StartStoppedAsync(datacenterId, vmId, user, ct);
            if (upid is not null && await tracker.WaitAsync(upid, ct) is var task && task.State is not (TaskState.Ok or TaskState.Warning))
                refused = task.ExitStatus ?? task.State.ToString();
        }
        catch (UnknownOutcomeException ex)
        {
            // Answer lost: the start may be under way, its state tells.
            logger.LogWarning("VM {VmId} : réponse perdue à son démarrage ({Message})", vmId, ex.Message);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("VM {VmId} arrêtée pour une opération : démarrage refusé ({Message})", vmId, ex.Message);
            refused = ex.Message;
        }

        // Under HA, the end of the request is not the start; refused: read once, someone may have started it.
        var (running, seen) = await ReadRunningAsync(datacenterId, vmId, ct, once: refused is not null);
        if (running == true)
        {
            await StopSettledAsync(datacenterId, vmId);
            return new StoppedGuestStart(true, string.Format(CultureInfo.CurrentCulture, Messages.Error_CloudInit_Restarted, name), upid);
        }

        if (running == false && seen is not null)
            await NoteLeftOffAsync(seen);
        return new StoppedGuestStart(running, refused is null && running is null
            ? string.Format(CultureInfo.CurrentCulture, Messages.Error_StoppedGuest_Unread, name)
            : string.Format(CultureInfo.CurrentCulture, Messages.Error_CloudInit_RestartFailed, name, refused ?? Messages.Error_StoppedGuest_StillOff), upid);
    }

    /// <summary>
    ///     VM read again until it runs, at most for the "Clean shutdown of a VM" delay (<paramref name="once" />: a single reading). True: running;
    ///     false: off at the last reading; null: that reading failed, nothing is known.
    /// </summary>
    private async Task<(bool? Running, GuestContext? Seen)> ReadRunningAsync(string datacenterId, int vmId, CancellationToken ct, bool once = false)
    {
        var deadline = time.GetUtcNow().AddSeconds(settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds));
        GuestContext? seen = null;
        while (true)
        {
            bool? running;
            try
            {
                // Its node each time: HA may start it elsewhere.
                seen = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
                var status = await clients.CreateReader(seen.Datacenter).GetAsync<PveGuestStatus>($"{seen.Path}/status/current", ct: ct);
                running = status.Status is "running" or "paused";
            }
            catch (ApiException ex)
            {
                logger.LogWarning("VM {VmId} : état illisible après son démarrage ({Message})", vmId, ex.Message);
                running = null;
            }

            if (running == true || once || time.GetUtcNow() >= deadline)
                return (running, seen);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds))), time, ct);
        }
    }

    /// <summary>
    ///     A running VM that Proxmox stops by itself for a task (rollback, backup in stop mode), once that task is over: left off, it is noted for
    ///     Health. Never noted before: during the task, being off is expected.
    /// </summary>
    /// <param name="datacenterId">Its datacenter.</param>
    /// <param name="vmId">Its number.</param>
    /// <param name="upid">Task that stops it.</param>
    /// <param name="startsAtItsEnd">The start is the last thing the task does, sometimes through another one: also checked when it succeeds.</param>
    private async Task NoteOffAfterAsync(string datacenterId, int vmId, string upid, bool startsAtItsEnd)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromHours(24));
            if ((await tracker.WaitAsync(upid, limit.Token)).State is TaskState.Ok or TaskState.Warning)
            {
                if (startsAtItsEnd)
                    await EnsureRestartedAsync(datacenterId, vmId, null, limit.Token);
                return;
            }

            // Failed or stopped: the shutdown it had asked for may still be under way.
            var seen = await inventory.FindFreshGuestAsync(datacenterId, vmId, limit.Token);
            if (!await SeenStoppedAsync(seen, limit.Token))
                return;
            await NoteLeftOffAsync(seen);
            health?.Request(datacenterId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("VM {VmId} : pas revue en marche après la tâche qui l'arrêtait ({Message})", vmId, ex.Message);
            health?.Request(datacenterId);
        }
    }

    /// <summary>VM off because of wilco: Health shows it with "Start"; a database error does not hide the failure itself.</summary>
    private async Task NoteLeftOffAsync(GuestContext context)
    {
        if (stops is null)
            return;
        try
        {
            await stops.AddAsync(new Data.GuestStopRecord(context.Datacenter.Id, context.Guest.VmId, context.Guest.Name, context.Guest.Node, ArmingService.CurrentJobId,
                time.GetUtcNow()), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "VM {VmId} restée éteinte : note non écrite", context.Guest.VmId);
        }
    }
}
