using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Shutdown of a VM during maintenance: several tries, the last one forced, then a person.</summary>
internal sealed partial class MaintenanceService
{
    /// <summary>VM stopped by the maintenance (tries, or by hand at its request): started again on "Bring back".</summary>
    private static Task MarkShutDownAsync(MaintenanceRun run, int vmId, string name)
    {
        run.ShutDown[vmId] = name;
        return Task.CompletedTask;
    }

    /// <summary>VM named by the maintenance: the name seen (plan, question) is the one the identity gate expects.</summary>
    private static GuestTarget Shown(MaintenanceRun run, int vmId, string name) => new() { DatacenterId = run.Datacenter.Id, VmId = vmId, Name = name };

    /// <summary>
    ///     VMs that the maintenance will shut down, confirmed in the plan (name seen, stable markers read again in Proxmox): the gate is passed again
    ///     before each shutdown try, even hours later after the question "Retry / Leave it running". A stop without erasing ("harmless"):
    ///     a machine with no marker (container without a network card) with the same name and type goes without delay, as long as the task list
    ///     can be read and shows no deletion, creation or restore of its number since the plan.
    /// </summary>
    private async Task ConfirmStopsAsync(MaintenanceRun run, IReadOnlyList<ToolItemDto> items, CancellationToken ct)
    {
        // Known since the launch: that identity is the one that counts, never one taken again here.
        var unknown = items.Where(i => run.Kept?.VmIds.Contains(i.VmId) != true).ToList();
        if (unknown.Count == 0)
            return;
        var gate = await guests.ConfirmShownAsync([.. unknown.Select(i => Shown(run, i.VmId, i.Name))], ct, harmless: true);
        foreach (var item in unknown)
            run.StopGates[item.VmId] = gate;
    }

    /// <summary>
    ///     Number taken over by another machine since the plan: no shutdown, no restart (note closed), the step says so as a warning;
    ///     like "Leave it running", the "empty node" check finds it and the question names the machine that is there.
    /// </summary>
    private async Task<string?> NotOursAsync(MaintenanceRun run, int vmId, string name, string message, JobStepContext context, bool unproven = false)
    {
        // Identity only unproven (node unreachable): left running as with "Leave it running", the "empty node" question offers to force.
        run.LeftRunning[vmId] = name;
        if (!unproven)
        {
            run.NotOurs[vmId] = name;
            await shutdowns.MarkRestartedAsync(run.Datacenter.Id, vmId, CancellationToken.None);
        }

        await context.ReportAsync(message);
        context.Warn(message);
        return null;
    }

    /// <summary>
    ///     VM that the maintenance shuts down, recorded on its node BEFORE the shutdown: an interrupted job no longer leaves it
    ///     off, the return of the next maintenance of this node starts it again (found running: the note is closed, nothing sent).
    /// </summary>
    private Task RecordShutDownAsync(MaintenanceRun run, int vmId, string name, JobStepContext context) =>
        shutdowns.AddAsync(run.Datacenter.Id, run.Node, vmId, name, context.JobId, CancellationToken.None);

    /// <summary>
    ///     Step "Shut down … during the maintenance": clean shutdowns (task failed or VM not seen stopped within the "Clean shutdown
    ///     of a VM" timeout: next try), the last one forced (under HA, the request also goes through the HA manager); each try is written in
    ///     the step message. Still running: a question: retry, force stop if it has not been
    ///     tried, or leave it running: the step ends with a warning and the other VMs of the node keep leaving; the "empty
    ///     node" check before the update or the restart finds it again (<see cref="EmptyNodeStep" />).
    /// </summary>
    private async Task<string?> ShutdownGuestAsync(MaintenanceRun run, int vmId, string name, JobStepContext context, CancellationToken ct)
    {
        var dc = run.Datacenter.Id;
        // Gate of the launch (kept with the job) or of the plan; without either, confirmed now on the name seen at the plan.
        if (GateOf(run, vmId) is not { } gate)
            run.StopGates[vmId] = gate = await guests.ConfirmShownAsync([Shown(run, vmId, name)], ct, harmless: true);
        await RecordShutDownAsync(run, vmId, name, context);
        var attempts = (int)Math.Clamp(settings.GetInteger(MaintenanceSettings.ShutdownAttempts), 2, 10);
        var forcedTried = false;
        for (var attempt = 1;; attempt++)
        {
            var move = GuestStopRules.Next(attempt, attempts);
            if (move == GuestStopMove.AskPerson)
            {
                var answer = await context.AskAsync(new JobManualAction(F(Messages.Maintenance_Shutdown_Ask, name, attempts), $"qm stop {vmId}")
                {
                    Choices = GuestStopRules.StopChoices(forcedTried)
                });
                if (answer == GuestStopRules.LeaveRunning)
                {
                    run.LeftRunning[vmId] = name;
                    var left = F(Messages.Maintenance_Shutdown_LeftRunning, name);
                    await context.ReportAsync(left);
                    context.Warn(left);
                    return null;
                }

                // "Retry": all the tries start over; "Force stop": a single try, forced.
                attempt = answer == GuestStopRules.ForceStop ? attempts - 1 : 0;
                continue;
            }

            // Stopped in the meantime (by hand, by HA): nothing more to do.
            if (await StoppedAsync(dc, vmId, ct))
                return null;
            var forced = move == GuestStopMove.Forced;
            // Windows VM: possibly installing its updates; waited for before forcing.
            if (forced && await WindowsStoppedAsync(dc, vmId, name, context, ct))
                return null;
            forcedTried |= forced;
            if (attempt > 1)
                await context.ReportAsync(F(forced ? Messages.Maintenance_Shutdown_TryForced : Messages.Maintenance_Shutdown_Try, attempt, attempts));

            string? failure;
            try
            {
                failure = await TryStopAsync(run, vmId, name, forced, gate, context, ct);
            }
            catch (MaintenanceGuestReplacedException ex)
            {
                return await NotOursAsync(run, vmId, name, ex.Message, context, ex.Unproven);
            }

            if (failure is null)
            {
                if (forced)
                    context.Warn(F(Messages.Maintenance_Shutdown_Forced, name, attempt, attempts));
                return null;
            }

            await context.ReportAsync(F(Messages.Maintenance_Shutdown_TryFailed, attempt, attempts, failure));
        }
    }

    /// <summary>
    ///     One try: identity gate passed again just before (another machine under the number: <see cref="MaintenanceGuestReplacedException" />,
    ///     nothing sent; gone: nothing to stop), clean or forced shutdown, its task followed, then the VM expected stopped; null: stopped, otherwise
    ///     the reason for the failure.
    /// </summary>
    private async Task<string?> TryStopAsync(MaintenanceRun run, int vmId, string name, bool forced, IGuestGate gate, JobStepContext context, CancellationToken ct)
    {
        try
        {
            await gate.PassAsync(Shown(run, vmId, name), ct);
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            return null;
        }
        catch (GuestIdentityUnprovenException ex)
        {
            throw new MaintenanceGuestReplacedException(F(Messages.Maintenance_Shutdown_Unproven, name, ex.Message)) { Unproven = true };
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.InvalidState)
        {
            throw new MaintenanceGuestReplacedException(F(Messages.Maintenance_Shutdown_NotOurs, name, vmId, ex.Message));
        }

        try
        {
            var result = await guests.PowerAsync(run.Datacenter.Id, vmId, forced ? PowerAction.Stop : PowerAction.Shutdown, run.User, ct);
            if (result.Upid is { } upid)
            {
                var task = await tracker.WaitAsync(upid, ct);
                // Shutdown task log in the step "Output", for each try.
                await context.KeepTaskLogAsync(upid);
                if (!TaskExitRules.ShutdownMayFollow(task))
                    return string.IsNullOrWhiteSpace(task.ExitStatus) ? F(Messages.ClusterPower_GuestStopFailed, name) : task.ExitStatus;
            }
        }
        catch (UnknownOutcomeException ex)
        {
            // Answer lost: the shutdown may be under way, its state is waited for below before any other try.
            logger.LogWarning("Maintenance : réponse perdue à l'arrêt de {VmId} ({Message}), attente de son arrêt", vmId, ex.Message);
        }
        catch (ApiException ex) when (ex.StatusCode is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status423Locked))
        {
            // Refusal from Proxmox or from the current state (paused VM…): the next try; an arming or rights refusal goes up as is.
            logger.LogDebug("Maintenance : arrêt de {VmId} refusé ({Message})", vmId, ex.Message);
            return ex.Message;
        }

        return await WaitStoppedAsync(run.Datacenter.Id, vmId, ct) ? null : F(Messages.ClusterPower_GuestStopFailed, name);
    }

    /// <summary>Windows VM before the forced stop: expected stopped within "maintenance.arret-vm.attente-windows" at most, said in one line; true: stopped by itself.</summary>
    private async Task<bool> WindowsStoppedAsync(string datacenterId, int vmId, string name, JobStepContext context, CancellationToken ct)
    {
        var limit = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.WindowsStopWaitMinutes));
        var guest = (await inventory.FindFreshGuestAsync(datacenterId, vmId, ct)).Guest;
        if (!MaintenanceFrictionRules.WaitBeforeForcing(guest.OsType, limit))
            return false;
        await context.ReportAsync(F(Messages.Maintenance_Shutdown_WindowsWait, name, (int)limit.TotalMinutes));
        var pause = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.PollSeconds)));
        var started = time.GetUtcNow();
        while (time.GetUtcNow() - started < limit)
        {
            if (await StoppedAsync(datacenterId, vmId, ct))
            {
                await context.ReportAsync(F(Messages.Maintenance_Shutdown_WindowsStopped, name, Durations.Format(time.GetUtcNow() - started)));
                return true;
            }

            await Task.Delay(pause, time, ct);
        }

        return false;
    }

    private async Task<bool> StoppedAsync(string datacenterId, int vmId, CancellationToken ct) =>
        (await inventory.FindFreshGuestAsync(datacenterId, vmId, ct)).Guest.IsStopped;
}
