using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>A run of a schedule, as it leaves at the set time.</summary>
public sealed record ActionPlanRun(
    int ScheduleId,
    string Name,
    string DatacenterId,
    IReadOnlyList<int> VmIds,
    IReadOnlyList<ActionStepDto> Steps,
    DateTimeOffset DueAt,
    DatacenterProtection Protection,
    AppUser User,
    AccessInputs Inputs,
    bool DatedSnapshot = false,
    PlanTargetKind TargetKind = PlanTargetKind.Vm,
    IReadOnlyList<string>? NodeNames = null,
    string? TargetId = null,
    bool PbsArmed = false,
    DateTimeOffset? TargetsSetAt = null);

/// <summary>Outcome of a run: the launched job, or the reason for the refusal (nothing launched).</summary>
public sealed record ActionPlanLaunch(JobDto? Job, string? Refusal);

/// <summary>
///     Launches a run of the action scheduler: the person's rights computed again, datacenter armed at the set time (otherwise refusal noted and
///     audited, like scheduled maintenances), then ONE job: one step per VM, each chaining its actions one after the other through
///     the existing VM operations (audit, tracking, invalidation); a failed action stops the rest for THAT VM, the others continue.
/// </summary>
public interface IActionPlanRunner
{
    Task<ActionPlanLaunch> LaunchAsync(ActionPlanRun run, CancellationToken ct);
}

internal sealed class ActionPlanRunner(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IGuestPackagesService packages,
    IMaintenanceService maintenance,
    INodeHardwareService hardware,
    IToolsService tools,
    INodeSshService nodeSsh,
    INodeTuningService tuning,
    IHostBackupService hostBackups,
    IClusterPowerService clusterPower,
    IClusterNodeOpsService nodeOps,
    ICephSetupService ceph,
    IPbsService pbs,
    IDockerService docker,
    IDatacenterActionsService datacenterActions,
    IPbsHostService pbsHost,
    ITaskTracker tracker,
    IJobRunner jobs,
    IArmingService arming,
    IPbsServerRepository pbsServers,
    IAccessResolver resolver,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ActionPlanRunner> logger,
    IPasskeyService? passkeys = null,
    Proxmox.GuestCreationCache? creations = null) : IActionPlanRunner
{
    public async Task<ActionPlanLaunch> LaunchAsync(ActionPlanRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var user = run.User;
        DatacenterRecord? datacenter = null;
        var vmCount = run.VmIds.Count;
        try
        {
            datacenter = await inventory.GetDatacenterAsync(run.DatacenterId, ct);
            if (run.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
                throw ApiException.Locked(F(Messages.ActionPlanner_Refused_BecameProduction, datacenter.Name), datacenter.Name);
            var rights = await resolver.ResolveScheduledAsync(run.Inputs, ct);
            if (rights.Blocked || (ActionPlannerScope.IsPartial(AccessScope.Of(rights.Grants, Capabilities.Infrastructure), run.DatacenterId)
                    ? !await OnPartAsync(run, rights.Grants, datacenter, ct)
                    : run.Steps.Select(s => ActionScheduleRules.Capability(s.Kind)).Distinct(StringComparer.Ordinal)
                        .Any(capability => run.TargetKind == PlanTargetKind.Pbs
                            ? !AccessScope.Of(rights.Grants, capability).IsEverything
                            : !AccessScope.Of(rights.Grants, capability).CoversDatacenter(run.DatacenterId))))
                throw ApiException.Forbidden(F(Messages.ActionPlanner_Refused_Rights, user.Email));
            // Roles read again at the set time: a role removed since scheduling no longer applies.
            user = user with { Roles = run.Inputs.RolesWith(rights.Roles, rights.Blocked) };
            // Production under passkey: the scope signed while scheduling, checked again and counted by the connector, arms this single run
            // (own flow, child jobs limited to the signed actions); otherwise a clear refusal, nothing is written.
            string? flow = null;
            if (passkeys is not null && PasskeyScheduling.Required(datacenter, settings))
            {
                flow = "plan-run:" + Guid.NewGuid().ToString("N");
                var until = time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));
                await PasskeyScheduling.RearmAsync(passkeys, arming, PasskeyScheduling.Owner("plan", run.ScheduleId), user, datacenter, flow, until, ct);
            }
            // Arming checked at the set time, never given by the scheduler.
            else if (!arming.IsArmed(user.ArmingId, datacenter))
                throw ApiException.Locked(F(Messages.ActionPlanner_Refused_NotArmed, datacenter.Name), datacenter.Name);
            // PBS server armed at scheduling together with the datacenter: its arming holds for the set time, without arming again.
            // Schedules from before (PbsArmed false) keep the previous behaviour.
            var pbsServer = run is { TargetKind: PlanTargetKind.Pbs, PbsArmed: true }
                ? await pbsServers.GetAsync(run.TargetId ?? "", ct) ?? throw ApiException.Validation(F(Messages.Error_Pbs_NotFound, run.TargetId ?? ""))
                : null;

            var guestList = await inventory.GetGuestsAsync(datacenter, ct);
            // Target read again at the set time: ticked nodes and their current VMs, or the whole datacenter; ticked VMs as is.
            var target = run.TargetKind == PlanTargetKind.Vm
                ? new PlanTargetResolution([], [.. run.VmIds.Distinct()])
                : PlanTargetRules.Resolve(run.TargetKind, run.VmIds, run.NodeNames ?? [], await inventory.GetNodesAsync(datacenter, ct), guestList);
            // "Back up the ones without a backup": only the VMs that no job covers, read again at the set time.
            if (run.TargetKind == PlanTargetKind.Datacenter && run.Steps.Any(s => s.Kind == ActionStepKind.BackupUncovered))
                target = target with { VmIds = [.. target.VmIds.Intersect(await datacenterActions.UncoveredAsync(datacenter, guestList, ct))] };
            var asObject = run.TargetKind is PlanTargetKind.Cluster or PlanTargetKind.Pbs or PlanTargetKind.Docker
                           || (run.TargetKind == PlanTargetKind.Datacenter && run.Steps.Any(s => PlanTargetRules.IsDatacenterGesture(s.Kind)));
            vmCount = target.VmIds.Count;
            var title = F(Messages.ActionPlanner_Job_Title, run.Name, vmCount);
            var names = guestList.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
            var steps = run.TargetKind == PlanTargetKind.Node
                ? NodeSteps(run, user, title, datacenter, target, guestList)
                : asObject
                ? [new JobStep(run.TargetKind is PlanTargetKind.Cluster or PlanTargetKind.Datacenter ? datacenter.Name : run.TargetId ?? datacenter.Name, (context, token) => RunObjectAsync(run, user, datacenter, pbsServer, target, context, token))]
                : [.. target.VmIds.Select(vmId => new JobStep(
                    names.TryGetValue(vmId, out var name) ? $"{name} ({vmId})" : vmId.ToString(CultureInfo.InvariantCulture),
                    (context, token) => RunChainAsync(run, user, vmId, title, context, token)))];
            // Nodes one by one; VMs in parallel according to the setting.
            var parallelism = ActionScheduleRules.RunsVmChains(run.TargetKind, run.Steps.Select(s => s.Kind)) ? (int)Math.Max(1, settings.GetInteger(ActionPlannerSettings.Parallelism)) : 1;
            // The job keeps the person's arming for its writes, even if the personal arming expires during the run: set by
            // each step before writing (JobRunner), and that of the PBS server at the start of the step, never after the launch.
            JobDto job;
            using (flow is null ? null : arming.EnterJob(flow))
                job = await jobs.StartAsync(ToolIds.ActionPlanner, title, datacenter, user, steps, parallelism, "/tools/action-planner");
            await audit.LogAsync(user, AuditActions.ActionScheduleRun, AuditEntityTypes.Datacenter, run.DatacenterId, new AuditContext
            {
                EntityName = run.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.ActionPlanner_Audit_Started), run.Name, vmCount)
            });
            return new ActionPlanLaunch(job, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ex = ScheduledKeyRefusal.Of(ex, run.Inputs.KeyId);
            var reason = ex is ApiException ? ex.Message : Messages.ActionPlanner_Refused_Unexpected;
            logger.LogWarning(ex, "Programmation {Id} ({Name}) non lancée", run.ScheduleId, run.Name);
            await audit.LogAsync(user, AuditActions.ActionScheduleRun, AuditEntityTypes.Datacenter, run.DatacenterId, new AuditContext
            {
                EntityName = run.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(ScheduledKeyRefusal.AuditKey(ex, nameof(Messages.ActionPlanner_Audit_Refused)), run.Name, reason)
            });
            return new ActionPlanLaunch(null, reason);
        }
    }

    /// <summary>
    ///     Author limited to pools or VMs of the datacenter, rights read again at the set time: "VM" target, each VM still there still
    ///     within their scope for each action (a VM deleted since is ignored by its step), node and storage of the actions in their groups.
    /// </summary>
    private async Task<bool> OnPartAsync(ActionPlanRun run, IEnumerable<AccessGrant> grants, DatacenterRecord datacenter, CancellationToken ct)
    {
        if (run.TargetKind != PlanTargetKind.Vm)
            return false;
        var pools = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Pool);
        var present = run.VmIds.Where(pools.ContainsKey).Distinct().ToList();
        AccessScope ScopeOf(string function) => AccessScope.Of(grants, function);
        return ActionPlannerScope.TargetsWithin(ScopeOf, run.DatacenterId, run.Steps)
               && (present.Count == 0 || ActionPlannerScope.MissingFunction(ScopeOf, run.DatacenterId, present, run.Steps, pools) is null);
    }

    /// <summary>
    ///     One step per node, in the chosen order: its current VMs one after the other; a failed node stops the following ones
    ///     (nodes one by one, stop at the first error).
    /// </summary>
    private List<JobStep> NodeSteps(ActionPlanRun run, AppUser user, string title, DatacenterRecord datacenter, PlanTargetResolution target,
        IReadOnlyList<GuestSummary> guestList)
    {
        var failed = false;
        return [.. target.Nodes.Select(node => new JobStep(node, async (context, token) =>
        {
            if (Volatile.Read(ref failed))
            {
                await context.ReportAsync(Messages.ActionPlanner_Node_Skipped);
                return null;
            }

            try
            {
                // In the order of the sequence: an action of the node, then the following actions on its VMs (each VM chains them), etc.
                var vmSteps = new List<ActionStepDto>();
                for (var i = 0; i <= run.Steps.Count; i++)
                {
                    var step = i < run.Steps.Count ? run.Steps[i] : null;
                    if (step is not null && !PlanTargetRules.IsNodeGesture(step.Kind))
                    {
                        vmSteps.Add(step);
                        continue;
                    }

                    if (vmSteps.Count > 0)
                    {
                        var chain = run with { Steps = [.. vmSteps] };
                        foreach (var vmId in guestList.Where(g => !g.IsTemplate && g.Node == node && target.VmIds.Contains(g.VmId)).Select(g => g.VmId).Order())
                            await RunChainAsync(chain, user, vmId, title, context, token);
                        vmSteps.Clear();
                    }

                    if (step is null)
                        break;
                    var label = ActionScheduleRules.Label(step.Kind);
                    await context.ReportAsync(F(Messages.ActionPlanner_Step_Running, i + 1, run.Steps.Count, label));
                    try
                    {
                        if (!await RunNodeStepAsync(run, user, datacenter, node, step, title, context, token))
                            await context.ReportAsync(F(Messages.ActionPlanner_Step_Skipped, label));
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        throw new InvalidOperationException(F(Messages.ActionPlanner_Step_Failed, label, ex.Message), ex);
                    }
                }
            }
            catch
            {
                Volatile.Write(ref failed, true);
                throw;
            }

            return null;
        }))];
    }

    /// <summary>
    ///     Sequence of a VM: each action waits for the actual end of its task before the next one; a failed action throws (failed step, sequence
    ///     stopped for this VM only). VM not found (deleted): noted, ignored.
    /// </summary>
    internal async Task<string?> RunChainAsync(ActionPlanRun run, AppUser user, int vmId, string title, JobStepContext context, CancellationToken ct)
    {
        try
        {
            await inventory.FindGuestAsync(run.DatacenterId, vmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            await context.ReportAsync(Messages.ActionPlanner_Vm_Missing);
            return null;
        }

        // Ticked VM (fixed list): the one chosen by the person, never the new VM that took its number; the VMs of a node are the current ones.
        if (run.TargetKind == PlanTargetKind.Vm && await ReplacedAsync(run, vmId, ct))
        {
            await context.ReportAsync(Messages.ActionPlanner_Vm_Replaced);
            return null;
        }

        string? snapshot = null;
        var done = 0;
        for (var i = 0; i < run.Steps.Count; i++)
        {
            var step = run.Steps[i];
            var label = ActionScheduleRules.Label(step.Kind);
            await context.ReportAsync(F(Messages.ActionPlanner_Step_Running, i + 1, run.Steps.Count, label));
            try
            {
                if (await RunStepAsync(run, user, vmId, step, snapshot, title, context, ct))
                    done++;
                else
                    await context.ReportAsync(F(Messages.ActionPlanner_Step_Skipped, label));
                if (step.Kind == ActionStepKind.Snapshot)
                    snapshot = ActionScheduleRules.SnapshotName(step.SnapshotName, run.DueAt, time.LocalTimeZone, run.DatedSnapshot);
                else if (step.Kind is ActionStepKind.DeleteSnapshot or ActionStepKind.RollbackLastDelete)
                    snapshot = null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException(F(Messages.ActionPlanner_Step_Failed, label, ex.Message), ex);
            }
        }

        // Only actions actually done count: a step with nothing to do (VM already in the wanted state) is not "done".
        await context.ReportAsync(F(Messages.ActionPlanner_Step_Done, done));
        return null;
    }

    /// <summary>
    ///     Execution guard (reused number): was the VM that holds the number today born after the choice of the schedule's targets
    ///     (<see cref="GuestLifeRules.Replaced" />, margin from the Settings)? Its creation is read again at each run (never the one kept in
    ///     memory); unknown or VM not found: no. Deleted VMs are already removed from schedules (<see cref="ActionScheduleGuests" />).
    /// </summary>
    internal async Task<bool> ReplacedAsync(ActionPlanRun run, int vmId, CancellationToken ct)
    {
        if (run.TargetsSetAt is not { } setAt)
            return false;
        try
        {
            creations?.Forget(run.DatacenterId, vmId);
            var born = (await guests.GetCreationAsync(run.DatacenterId, vmId, ct))?.Latest;
            return GuestLifeRules.Replaced(setAt, born, TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds)));
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return false;
        }
    }

    /// <summary>One action; false if there was nothing to do (VM already started, already on the target node…).</summary>
    private async Task<bool> RunStepAsync(ActionPlanRun run, AppUser user, int vmId, ActionStepDto step, string? snapshot, string title,
        JobStepContext context, CancellationToken ct)
    {
        var dc = run.DatacenterId;
        var guest = (await inventory.FindGuestAsync(dc, vmId, ct)).Guest;
        OperationResult result;
        switch (step.Kind)
        {
            case ActionStepKind.Snapshot:
                result = await guests.CreateSnapshotAsync(dc, vmId, new SnapshotCreateRequest
                {
                    Name = ActionScheduleRules.SnapshotName(step.SnapshotName, run.DueAt, time.LocalTimeZone, run.DatedSnapshot), IncludeRam = step.IncludeRam,
                    Description = F(Messages.ActionPlanner_Snapshot_Description, run.Name)
                }, user, ct);
                break;
            case ActionStepKind.DeleteSnapshot:
                // Validation: a "Snapshot" always precedes it; if it had failed, the sequence would already be stopped.
                result = await guests.DeleteSnapshotAsync(dc, vmId, snapshot ?? throw ApiException.Validation(Messages.ActionPlanner_Validation_DeleteWithoutSnapshot),
                    vmId.ToString(CultureInfo.InvariantCulture), user, ct);
                break;
            case ActionStepKind.Backup or ActionStepKind.BackupUncovered:
                result = await guests.BackupAsync(dc, vmId, new BackupRequest { Storage = step.Storage ?? "", Mode = step.BackupMode }, user, ct);
                break;
            case ActionStepKind.Migrate:
                if (string.Equals(guest.Node, step.TargetNode, StringComparison.Ordinal))
                    return false;
                result = await guests.MigrateAsync(dc, vmId, new MigrateRequest
                {
                    // Destination storage chosen at scheduling: revalidated by the migration; gone or full, audited refusal, never a fallback.
                    TargetNode = step.TargetNode ?? "", Online = step.Online, TargetStorage = string.IsNullOrWhiteSpace(step.Storage) ? null : step.Storage
                }, user, ct);
                break;
            case ActionStepKind.PackagesUpdate:
                var job = await StartAndWaitAsync(() => packages.StartAsync(new GuestPackagesRequest
                {
                    Targets = [new GuestTarget { DatacenterId = dc, VmId = vmId }], Snapshot = false, Reboot = step.Reboot
                }, user, ct, run.Inputs), ct);
                return Done(job);
            case ActionStepKind.Protect or ActionStepKind.Unprotect:
                result = await guests.SetProtectionAsync(dc, vmId, step.Kind == ActionStepKind.Protect, user, ct);
                break;
            case ActionStepKind.RollbackLast or ActionStepKind.RollbackLastDelete:
                // The snapshot of the sequence if there is one, otherwise the most recent of the VM; none: nothing to do.
                var last = snapshot ?? SnapshotLastRules.Last(await guests.GetSnapshotsAsync(dc, vmId, ct))?.Name;
                if (last is null)
                    return false;
                await WaitAsync(await guests.RollbackSnapshotAsync(dc, vmId, last,
                    new SnapshotRollbackRequest { ConfirmName = guest.Name, StartAfter = guest.IsRunning }, user, ct), context, title, ct);
                if (step.Kind == ActionStepKind.RollbackLast)
                    return true;
                result = await guests.DeleteSnapshotAsync(dc, vmId, last, guest.Name, user, ct);
                break;
            case ActionStepKind.MoveDisks:
                var storage = step.Storage ?? "";
                List<DiskMoveItem> moves = [.. (await guests.GetDetailAsync(dc, vmId, false, ct)).Disks
                    .Where(d => d.Movable && !string.Equals(d.Storage, storage, StringComparison.Ordinal))
                    .Select(d => new DiskMoveItem { Disk = d.Key, TargetStorage = storage })];
                if (moves.Count == 0)
                    return false;
                var moved = await StartAndWaitAsync(() => guests.MoveDisksAsync(dc, vmId, new MoveDisksRequest
                {
                    // The step does not carry the choice: the old volumes are always kept (never a deletion without explicit consent).
                    Moves = moves, DeleteSource = false, StopAndRestart = guest.IsRunning && guest.Type == GuestType.Lxc
                }, user, ct), ct);
                return Succeeded(moved) ? true : throw new InvalidOperationException(moved.Title + " : " + moved.State);
            case ActionStepKind.HaAdd when guest.HaState is not null:
            case ActionStepKind.HaRemove when guest.HaState is null:
                return false;
            case ActionStepKind.HaAdd:
                // In its current state: a stopped VM is not started by HA.
                result = await guests.SetHaAsync(dc, vmId, new HaRequest { State = guest.IsRunning ? HaRequestedState.Started : HaRequestedState.Stopped }, user, ct);
                break;
            case ActionStepKind.HaRemove:
                result = await guests.RemoveHaAsync(dc, vmId, user, ct);
                break;
            case ActionStepKind.NicUnplug or ActionStepKind.NicPlug:
                var connect = step.Kind == ActionStepKind.NicPlug;
                var nics = (await guests.GetDetailAsync(dc, vmId, false, ct)).Networks.Where(n => n.LinkDown == connect).Select(n => n.Key).ToList();
                if (nics.Count == 0)
                    return false;
                foreach (var nic in nics)
                    await WaitAsync(await guests.SetNicLinkAsync(dc, vmId, nic, connect, user, ct), context, title, ct);
                return true;
            case ActionStepKind.EjectCds:
                try
                {
                    result = await guests.SetCdromAsync(dc, vmId, new GuestCdromRequest(), user, ct);
                }
                catch (ApiException ex) when (ex.Message == Messages.Iso_NothingToEject)
                {
                    return false;
                }

                break;
            case ActionStepKind.Start when guest.IsRunning:
                await context.ReportAsync(F(Messages.ClusterPower_GuestAlreadyRunning, guest.Name));
                return false;
            case ActionStepKind.Shutdown or ActionStepKind.Reboot or ActionStepKind.ForceStop or ActionStepKind.Reset or ActionStepKind.Suspend
                when !guest.IsRunning:
                await context.ReportAsync(F(Messages.ClusterPower_GuestAlreadyStopped, guest.Name));
                return false;
            case ActionStepKind.Resume when !guest.IsPaused && guest.Status != GuestStatuses.Suspended:
                return false;
            default:
                var action = step.Kind switch
                {
                    ActionStepKind.Start => PowerAction.Start,
                    ActionStepKind.Reboot => PowerAction.Reboot,
                    ActionStepKind.ForceStop => PowerAction.Stop,
                    ActionStepKind.Reset => PowerAction.Reset,
                    ActionStepKind.Suspend => PowerAction.Suspend,
                    ActionStepKind.Resume => PowerAction.Resume,
                    ActionStepKind.Shutdown => PowerAction.Shutdown,
                    _ => throw new InvalidOperationException(step.Kind.ToString())
                };
                result = await guests.PowerAsync(dc, vmId, action, user, ct);
                break;
        }

        await WaitAsync(result, context, title, ct);
        return true;
    }

    /// <summary>
    ///     An action of the node through the service that already does it (maintenance wizard, management card, Tools, SSH key, CPU profile, host
    ///     backup), with its arming and audit; false if there was nothing to do (node already powered on).
    /// </summary>
    internal async Task<bool> RunNodeStepAsync(ActionPlanRun run, AppUser user, DatacenterRecord datacenter, string node, ActionStepDto step, string title,
        JobStepContext context, CancellationToken ct)
    {
        var dc = run.DatacenterId;
        switch (step.Kind)
        {
            case ActionStepKind.NodeStart:
                if ((await inventory.GetNodesAsync(datacenter, ct)).Any(n => n.Name == node && n.Online))
                    return false;
                await hardware.PowerOnAsync(dc, node, user, ct);
                // The next action only starts on a node that is back online: otherwise VMs or maintenance would fail on a node that is booting.
                await WaitNodeOnlineAsync(datacenter, node, ct);
                return true;
            case ActionStepKind.NodeRefreshPackages:
                await WaitAsync(await tools.RefreshUpdatesAsync(dc, node, user, ct), context, title, ct);
                return true;
            case ActionStepKind.NodeSshScript:
                var script = await nodeSsh.UpdateScriptAsync(dc, node, user, ct);
                return script.Success ? true : throw new InvalidOperationException(script.Message);
            case ActionStepKind.NodeGovernor:
                await tuning.SetGovernorAsync(dc, node, step.Governor ?? "", user, false, ct);
                return true;
            case ActionStepKind.NodeCertificate:
                return Done(await StartAndWaitAsync(() => nodeOps.StartCertificatesAsync(dc, user, ct, node), ct));
            case ActionStepKind.NodeFirmware:
                // The firmwares already proposed by the management card (more recent catalogue files), the node emptied first.
                try
                {
                    return Done(await StartAndWaitAsync(() => hardware.UpdateFirmwareAsync(dc, node, new FirmwareUpdateRequest { Drain = true }, user, ct), ct));
                }
                catch (ApiException ex) when (ex.Message == F(Messages.Hardware_NothingToUpdate, node))
                {
                    return false;
                }
            case ActionStepKind.NodeHostBackup:
                var backup = await hostBackups.BackupAsync(dc, node, user, ct);
                return backup.Problem is null ? true : throw new InvalidOperationException(backup.Problem);
        }

        // Actions of the maintenance wizard, launched like a scheduled maintenance (without a manual step to wait for).
        var request = PlanTargetRules.Maintenance(step.Kind) ?? throw new InvalidOperationException(step.Kind.ToString());
        if (step.Kind == ActionStepKind.NodeShutdown)
        {
            // Shut down: maintenance ends at power-on (by hand); the run does not wait for it.
            await maintenance.StartAsync(dc, node, request, user, ct, scheduled: true);
            return true;
        }

        var job = await StartAndWaitAsync(() => maintenance.StartAsync(dc, node, request, user, ct, scheduled: true), ct);
        return Done(job);
    }

    /// <summary>
    ///     Actions of an object (cluster, PBS, Docker), in the order of the sequence, each through the service that already does it (arming and
    ///     audit included); the first failure stops the sequence.
    /// </summary>
    private async Task<string?> RunObjectAsync(ActionPlanRun run, AppUser user, DatacenterRecord datacenter, DatacenterRecord? pbsServer,
        PlanTargetResolution target, JobStepContext context, CancellationToken ct)
    {
        // Arming of the PBS server given at scheduling: kept for this job before its first write.
        if (pbsServer is not null)
            arming.HoldForScheduledJob(context.JobId, user.ArmingId, pbsServer);
        // Docker host: the number of a VM, chosen by the person; a new VM under this number is never targeted.
        if (run.TargetKind == PlanTargetKind.Docker && int.TryParse(run.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var host)
            && await ReplacedAsync(run, host, ct))
        {
            await context.ReportAsync(Messages.ActionPlanner_Vm_Replaced);
            return null;
        }

        for (var i = 0; i < run.Steps.Count; i++)
        {
            var step = run.Steps[i];
            var label = ActionScheduleRules.Label(step.Kind);
            await context.ReportAsync(F(Messages.ActionPlanner_Step_Running, i + 1, run.Steps.Count, label));
            try
            {
                if (!await RunObjectStepAsync(run, user, datacenter, target, step, ct))
                    await context.ReportAsync(F(Messages.ActionPlanner_Step_Skipped, label));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                throw new InvalidOperationException(F(Messages.ActionPlanner_Step_Failed, label, ex.Message), ex);
            }
        }

        return null;
    }

    /// <summary>An object action; false if there was nothing to do (no migration proposed, no alert to clean).</summary>
    internal async Task<bool> RunObjectStepAsync(ActionPlanRun run, AppUser user, DatacenterRecord datacenter, PlanTargetResolution target, ActionStepDto step,
        CancellationToken ct)
    {
        var dc = run.DatacenterId;
        if (PlanTargetRules.ClusterMaintenance(step.Kind) is { } request)
            return Done(await StartAndWaitAsync(() => maintenance.StartClusterAsync(dc, request, user, ct), ct));
        switch (step.Kind)
        {
            case ActionStepKind.ClusterShutdown:
                // The full shutdown also shuts down the entry node: the run does not wait for it.
                await clusterPower.ShutdownAsync(dc, user, ct);
                return true;
            case ActionStepKind.ClusterStart:
                // Powered-off nodes started through their management card, then the restart (quorum awaited, VMs restarted).
                foreach (var node in (await inventory.GetNodesAsync(datacenter, ct)).Where(n => !n.Online).Select(n => n.Name).Order(StringComparer.Ordinal))
                    await hardware.PowerOnAsync(dc, node, user, ct);
                return Done(await StartAndWaitAsync(() => clusterPower.StartAsync(dc, user, ct), ct));
            case ActionStepKind.ClusterRebalance:
                var preview = await tools.PreviewAsync(dc, ToolIds.Rebalance, null, false, false, ct);
                List<ToolTarget> moves = [.. preview.Items.Where(item => item is { Applicable: true, Preselected: true } && !string.IsNullOrEmpty(item.Argument ?? item.Proposed))
                    .Select(item => new ToolTarget { VmId = item.VmId, Argument = item.Argument ?? item.Proposed })];
                if (moves.Count == 0)
                    return false;
                return Done(await StartAndWaitAsync(() => tools.ApplyAsync(dc, ToolIds.Rebalance, new ToolApplyRequest { Items = moves }, user, ct), ct));
            case ActionStepKind.ClusterSshScript:
                var scripts = new NodeScriptsRequest { Nodes = target.Nodes, UpdateScript = true, RemoveNag = false };
                return Done(await StartAndWaitAsync(() => nodeOps.StartScriptsAsync(dc, scripts, user, ct), ct));
            case ActionStepKind.ClusterCertificates:
                return Done(await StartAndWaitAsync(() => nodeOps.StartCertificatesAsync(dc, user, ct), ct));
            case ActionStepKind.CephCleanAlerts or ActionStepKind.CephPastEvents:
                var alerts = await ceph.AlertsAsync(dc, ct);
                var clean = step.Kind == ActionStepKind.CephCleanAlerts
                    ? new CephAlertsCleanRequest { Ids = [.. alerts.Crashes.Select(c => c.Id)] }
                    : new CephAlertsCleanRequest { Codes = [.. alerts.SlowOps.Select(c => c.Code).Distinct(StringComparer.Ordinal)] };
                if (clean.Ids.Count == 0 && clean.Codes.Count == 0)
                    return false;
                if (alerts.Blocked is { } blocked)
                    throw new InvalidOperationException(blocked);
                await ceph.CleanAlertsAsync(dc, clean, user, ct);
                return true;
            case ActionStepKind.CephAlign:
                // Each node that is late, read again at the set time, one after the other (the service checks Ceph is healthy again before each one).
                var behind = await ceph.BehindNodesAsync(dc, ct);
                foreach (var node in behind)
                    Done(await StartAndWaitAsync(() => ceph.AlignAsync(dc, new CephAlignRequest { Node = node }, user, ct), ct));
                return behind.Count > 0;
            case var gesture when PlanTargetRules.IsDatacenterGesture(gesture):
                return await datacenterActions.RunAsync(datacenter, step, user, ct);
            case ActionStepKind.PbsSshScript:
                var pbsScript = new NodeScriptsRequest { UpdateScript = true, RemoveNag = false };
                return Done(await StartAndWaitAsync(() => nodeOps.StartPbsScriptsAsync(run.TargetId ?? "", pbsScript, user, ct), ct));
            case ActionStepKind.PbsVerify or ActionStepKind.PbsPrune or ActionStepKind.PbsGarbageCollect:
                // Each datastore of the server, read again at the set time; the PBS queues the tasks, the run does not wait for them.
                var server = run.TargetId ?? "";
                var stores = (await pbs.GetOverviewAsync(server, user, true, ct)).Datastores;
                foreach (var store in stores)
                    _ = step.Kind switch
                    {
                        ActionStepKind.PbsVerify => await pbs.VerifyAsync(server, store.Name, new PbsDatastoreActionRequest(), user, ct),
                        ActionStepKind.PbsPrune => await pbs.PruneAsync(server, store.Name, user, ct),
                        _ => await pbs.GarbageCollectAsync(server, store.Name, user, ct)
                    };
                return stores.Count > 0;
            case ActionStepKind.PbsReboot or ActionStepKind.PbsShutdown:
                // The server reboots or shuts down: the run does not wait for it.
                await pbsHost.PowerAsync(run.TargetId ?? "", step.Kind == ActionStepKind.PbsReboot ? PbsPowerCommand.Reboot : PbsPowerCommand.Shutdown, user, ct);
                return true;
            case ActionStepKind.PbsUpdate:
                return Done(await StartAndWaitAsync(() => pbsHost.UpgradeAsync(run.TargetId ?? "", user, ct), ct));
            case ActionStepKind.PbsTestConnection:
                await pbsHost.TestAsync(run.TargetId ?? "", user, ct);
                return true;
            case ActionStepKind.PbsVerifyGroups:
                var groups = new PbsGroupsRequest { Action = PbsGroupAction.Verify, Groups = step.Groups ?? [] };
                return Done(await StartAndWaitAsync(() => pbs.RunGroupsAsync(run.TargetId ?? "", step.Storage ?? "", groups, user, ct), ct));
            case var kind when PlanTargetRules.DockerAction(kind) is { } action:
                // Each stack of the host, read again at the set time, one after the other.
                var vmId = int.Parse(run.TargetId ?? "", NumberStyles.None, CultureInfo.InvariantCulture);
                var read = await docker.ReadAsync(dc, vmId, true, ct);
                if (read.Error is { } error)
                    throw new InvalidOperationException(error);
                foreach (var stack in read.Stacks)
                {
                    var dockerRequest = new DockerActionRequest { Kind = DockerTargetKind.Stack, Name = stack.Name, Action = action };
                    Done(await StartAndWaitAsync(() => docker.RunAsync(dc, vmId, dockerRequest, action != DockerAction.Update, false, user, ct), ct));
                }

                return read.Stacks.Count > 0;
            default:
                throw new InvalidOperationException(step.Kind.ToString());
        }
    }

    /// <summary>True if the internal job succeeded, otherwise throws with its title and state (the sequence stops).</summary>
    private static bool Done(JobDto job) => Succeeded(job) ? true : throw new InvalidOperationException(job.Title + " : " + job.State);

    /// <summary>Waits for the actual end of the operation: its Proxmox task, or the job where it waits for a locked VM.</summary>
    private async Task WaitAsync(OperationResult result, JobStepContext context, string title, CancellationToken ct)
    {
        if (result.Job is { } waiting)
        {
            var done = await StartAndWaitAsync(() => Task.FromResult(waiting), ct);
            if (!Succeeded(done))
                throw new InvalidOperationException(done.Title + " : " + done.State);
            return;
        }

        if (result.Upid is not { } upid)
            return;
        await tracker.AttachJobAsync(upid, context.JobId, title);
        var task = await tracker.WaitAsync(upid, ct);
        if (task.State is not (TaskState.Ok or TaskState.Warning))
            throw new InvalidOperationException(task.ExitStatus);
    }

    /// <summary>Internal job succeeded: Ok, or Warning (reboot required, a remark); only failure and cancellation stop the sequence.</summary>
    private static bool Succeeded(JobDto job) => job.State is JobState.Ok or JobState.Warning;

    /// <summary>
    ///     Waits for the started node to be seen online (inventory read again at the scheduler's polling interval), at most the delay from the
    ///     Settings; beyond it, the step fails and the sequence stops.
    /// </summary>
    private async Task WaitNodeOnlineAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var minutes = settings.GetInteger(ActionPlannerSettings.NodeStartMinutes);
        var deadline = time.GetUtcNow() + TimeSpan.FromMinutes(minutes);
        var interval = TimeSpan.FromSeconds(Math.Max(10, settings.GetInteger(ActionPlannerSettings.CheckSeconds)));
        while (true)
        {
            inventory.Invalidate(datacenter.Id);
            if ((await inventory.GetNodesAsync(datacenter, ct)).Any(n => n.Name == node && n.Online))
                return;
            if (time.GetUtcNow() >= deadline)
                throw new InvalidOperationException(F(Messages.ActionPlanner_NodeStartTimeout, node, minutes));
            await Task.Delay(interval, time, ct);
        }
    }

    /// <summary>
    ///     Starts (or resumes) a job and waits for its end: <see cref="IJobRunner.Finished" /> event (subscribed before starting, read under a lock
    ///     with the expected number), and state read again at the scheduler's polling interval (setting): a missed event never blocks.
    /// </summary>
    private async Task<JobDto> StartAndWaitAsync(Func<Task<JobDto>> start, CancellationToken ct)
    {
        var gate = new Lock();
        string? wanted = null;
        var done = new TaskCompletionSource<JobDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var early = new Dictionary<string, JobDto>(StringComparer.Ordinal);

        void OnFinished(JobDto finished)
        {
            lock (gate)
            {
                if (wanted is null)
                    early[finished.Id] = finished;
                else if (string.Equals(finished.Id, wanted, StringComparison.Ordinal))
                    done.TrySetResult(finished);
            }
        }

        jobs.Finished += OnFinished;
        try
        {
            var job = await start();
            lock (gate)
            {
                wanted = job.Id;
                if (early.TryGetValue(job.Id, out var finished))
                    done.TrySetResult(finished);
            }

            if (job.IsFinished)
                done.TrySetResult(job);
            var interval = TimeSpan.FromSeconds(Math.Max(10, settings.GetInteger(ActionPlannerSettings.CheckSeconds)));
            while (!done.Task.IsCompleted)
            {
                if (jobs.Get(job.Id) is { IsFinished: true } current)
                    done.TrySetResult(current);
                else
                    await Task.WhenAny(done.Task, Task.Delay(interval, time, ct));
                ct.ThrowIfCancellationRequested();
            }

            return await done.Task;
        }
        finally
        {
            jobs.Finished -= OnFinished;
        }
    }
}
