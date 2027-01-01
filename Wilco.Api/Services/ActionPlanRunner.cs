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
    DateTimeOffset? TargetsSetAt = null)
{
    /// <summary>
    ///     Snapshots of each VM, read when the run starts ("back to the last snapshot"): a step acts on the latest of then, never on the one that
    ///     became the latest since. VM missing: unreadable; null: not read (no such step).
    /// </summary>
    internal IReadOnlyDictionary<int, SnapshotsAtStart>? LastSnapshots { get; init; }

    /// <summary>How its author approved it, exactly as it is (<see cref="ScheduleSeals" />); null: not approved, it opens nothing on production.</summary>
    internal ScheduleArmedBy? ApprovedBy { get; init; }

    /// <summary>Started by its set time under its own approval: neither "Run now" by a person, nor a schedule made by a key.</summary>
    internal bool IsOnItsOwn => User.Automated && Inputs.KeyId is null;
}

/// <summary>Snapshots of a VM when the run starts: the latest (null: it had none), and when the oldest was taken.</summary>
internal sealed record SnapshotsAtStart(SnapshotDto? Last, DateTimeOffset? Oldest);

/// <summary>
///     Outcome of a run: the launched job, or the reason for the refusal (nothing launched); <paramref name="MustBeSaved" />: refused until somebody saves the
///     schedule again.
/// </summary>
public sealed record ActionPlanLaunch(JobDto? Job, string? Refusal, bool MustBeSaved = false);

/// <summary>
///     Launches a run of the action scheduler: the person's rights computed again, and on production the approval given when it was saved, which opens this
///     run only and never arms the person (otherwise refusal noted and audited, like scheduled maintenances), then ONE job: one step per VM, each chaining its actions one after the other through
///     the existing VM operations (audit, tracking, invalidation); a failed action stops the rest for THAT VM, the others continue.
/// </summary>
public interface IActionPlanRunner
{
    Task<ActionPlanLaunch> LaunchAsync(ActionPlanRun run, CancellationToken ct);

    /// <summary>Was the VM that holds this number today born after it was chosen (<paramref name="setAt" />)? Unknown or not found: no.</summary>
    Task<bool> IsReplacedAsync(string datacenterId, int vmId, DateTimeOffset setAt, CancellationToken ct);
}

internal sealed class ActionPlanRunner(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IGuestPackagesService packages,
    IMaintenanceService maintenance,
    INodeHardwareService hardware,
    IToolsService tools,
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
    Proxmox.GuestCreationCache? creations = null,
    LinkedModules.RecordKeepers? keepers = null,
    IPasskeyJobScopeStore? people = null,
    MaintenanceRegistry? maintenances = null,
    IGuestStopStore? guestStops = null) : IActionPlanRunner
{
    /// <summary>VM that a run has shut down: which one it was, and whether the sequence was to start it again.</summary>
    private sealed record ChainStop(string Name, GuestIdentity? Identity, bool StartPlanned);

    /// <summary>Last job of each schedule, empty while it is being launched: a schedule never runs twice at once.</summary>
    private readonly Dictionary<int, string> _LastJobs = [];

    private bool Reserve(int scheduleId)
    {
        lock (_LastJobs)
        {
            if (_LastJobs.TryGetValue(scheduleId, out var last) && (last.Length == 0 || jobs.Get(last) is { IsFinished: false }))
                return false;
            _LastJobs[scheduleId] = "";
            return true;
        }
    }

    /// <summary>Job launched (null: nothing was).</summary>
    private void Release(int scheduleId, string? jobId)
    {
        lock (_LastJobs)
        {
            if (jobId is null)
                _LastJobs.Remove(scheduleId);
            else
                _LastJobs[scheduleId] = jobId;
        }
    }

    public async Task<ActionPlanLaunch> LaunchAsync(ActionPlanRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var reserved = Reserve(run.ScheduleId);
        string? jobId = null;
        try
        {
            var launch = await LaunchOnceAsync(run, reserved, ct);
            jobId = launch.Job?.Id;
            return launch;
        }
        finally
        {
            if (reserved)
                Release(run.ScheduleId, jobId);
        }
    }

    private async Task<ActionPlanLaunch> LaunchOnceAsync(ActionPlanRun run, bool reserved, CancellationToken ct)
    {
        // Made by a key: its job carries the key (arming, revocation, audit), never the person alone.
        var user = run.User with { TokenId = run.Inputs.KeyId ?? run.User.TokenId };
        DatacenterRecord? datacenter = null;
        var vmCount = run.VmIds.Count;
        var mustBeSaved = false;
        try
        {
            datacenter = await inventory.GetDatacenterAsync(run.DatacenterId, ct);
            // Its steps read the VMs as they go ("the last snapshot"): two runs at once would act twice on the same one.
            if (!reserved)
                throw ApiException.Conflict(Messages.ActionPlanner_Refused_StillRunning);
            if (run.Protection == DatacenterProtection.Test && datacenter.Protection == DatacenterProtection.Production)
            {
                mustBeSaved = run.User.Automated;
                throw ApiException.Locked(F(Messages.ActionPlanner_Refused_BecameProduction, datacenter.Name), datacenter.Name);
            }

            var pbsTarget = run.TargetKind == PlanTargetKind.Pbs && (run.PbsArmed || run.IsOnItsOwn)
                ? await pbsServers.GetAsync(run.TargetId ?? "", ct) ?? throw ApiException.Validation(F(Messages.Error_Pbs_NotFound, run.TargetId ?? ""))
                : null;
            // Nor without its author, whatever the server: an account that is gone has no rights left, it would be refused at each time without anybody being told.
            if ((run is { IsOnItsOwn: true, ApprovedBy: null } && (datacenter.Protection == DatacenterProtection.Production
                    || pbsTarget?.Protection == DatacenterProtection.Production))
                || (run.User.Automated && people is not null && await people.PersonGoneAsync(user.Id, ct)))
            {
                mustBeSaved = true;
                throw ApiException.Locked(Messages.ActionPlanner_Refused_ToSave, datacenter.Name);
            }

            // Approved while the PBS was a test one: like the datacenter.
            if (run is { IsOnItsOwn: true, PbsArmed: false } && pbsTarget is { Protection: DatacenterProtection.Production })
            {
                mustBeSaved = true;
                throw ApiException.Locked(F(Messages.ActionPlanner_Refused_BecameProduction, pbsTarget.Name), pbsTarget.Name);
            }

            if (run.IsOnItsOwn && keepers is not null)
                await keepers.EnsureSchedulableAsync(user, run.DatacenterId, run.TargetKind, run.TargetId, ct);
            var rights = await resolver.ResolveScheduledAsync(run.Inputs, ct);
            if (rights.Blocked || (ActionPlannerScope.IsPartial(AccessScope.Of(rights.Grants, Capabilities.Infrastructure), run.DatacenterId)
                    ? !await OnPartAsync(run, rights.Grants, datacenter, ct)
                    : run.Steps.SelectMany(s => ActionScheduleRules.Functions(s.Kind)).Distinct(StringComparer.Ordinal)
                        .Any(capability => run.TargetKind == PlanTargetKind.Pbs
                            ? !AccessScope.Of(rights.Grants, capability).IsEverything
                            : !AccessScope.Of(rights.Grants, capability).CoversDatacenter(run.DatacenterId))))
                throw ApiException.Forbidden(F(Messages.ActionPlanner_Refused_Rights, user.Email));
            // Roles read again at the set time: a role removed since scheduling no longer applies.
            user = user with { Roles = run.Inputs.RolesWith(rights.Roles, rights.Blocked) };
            // Production under passkey: the scope signed while scheduling, checked again and counted by the connector, arms this single run
            // (own flow, child jobs limited to the signed actions); otherwise a clear refusal, nothing is written.
            // Schedule made by a key: its PBS keeps the rule of the key.
            string? flow = null;
            var owner = PasskeyScheduling.Owner("plan", run.ScheduleId);
            var signedPbs = run.Inputs.KeyId is null && pbsTarget is not null && PasskeyScheduling.Required(pbsTarget, settings) ? pbsTarget : null;
            if (passkeys is not null && (signedPbs is not null || PasskeyScheduling.Required(datacenter, settings)))
            {
                flow = "plan-run:" + Guid.NewGuid().ToString("N");
                if (run is not { IsOnItsOwn: true, ApprovedBy: { } approvedBy })
                    await PasskeyScheduling.RearmAsync(passkeys, arming, owner, user, datacenter, flow, ArmedUntil(), ct);
                else if (!await PasskeyScheduling.OpenAsync(passkeys, arming, owner, approvedBy, user, [datacenter, .. signedPbs is null ? [] : new[] { signedPbs }],
                             PasskeyPlan.ForActionPlanRuns(run.Steps.Select(s => s.Kind)).Gestures, flow, ArmedUntil(), ct))
                {
                    mustBeSaved = true;
                    throw ApiException.Locked(Messages.ActionPlanner_Refused_ToSave, datacenter.Name);
                }
            }
            // Signed with a passkey removed since: it stops, even where nothing is signed any more.
            else if (run is { IsOnItsOwn: true, ApprovedBy: ScheduleArmedBy.Passkey } && passkeys is not null && await passkeys.IsJobRevokedAsync(owner, ct))
            {
                mustBeSaved = true;
                throw ApiException.Locked(Messages.ActionPlanner_Refused_ToSave, datacenter.Name);
            }
            // Its own approval: this run alone is open. The person is not armed by it, and their disarm does not stop it.
            else if (run.IsOnItsOwn)
            {
                flow = "plan-run:" + Guid.NewGuid().ToString("N");
                arming.HoldForScheduledJob(flow, user.ArmingId, datacenter);
            }
            // Run now: arming of the person; schedule made by a key: that of the key at the set time, never that of its person.
            else if (!arming.IsArmed(user.ArmingId, datacenter))
                throw ApiException.Locked(F(run.Inputs.KeyId is null ? Messages.ActionPlanner_Refused_NotArmed : Messages.ActionPlanner_Refused_KeyNotArmed, datacenter.Name),
                    datacenter.Name);
            // PBS server armed at scheduling together with the datacenter: its arming holds for the set time, without arming again.
            // Schedules from before (PbsArmed false) keep the previous behaviour.
            var pbsServer = run.PbsArmed ? pbsTarget : null;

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
            if (run.Steps.Any(s => s.Kind is ActionStepKind.RollbackLast or ActionStepKind.RollbackLastDelete))
                run = run with { LastSnapshots = await LastSnapshotsAsync(run.DatacenterId, target.VmIds, ct) };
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
            // One that waits to be saved has its own line in the bell, not that of the keys as well.
            ex = mustBeSaved ? ex : ScheduledKeyRefusal.Of(ex, run.Inputs.KeyId);
            var reason = ex is ApiException ? ex.Message : Messages.ActionPlanner_Refused_Unexpected;
            logger.LogWarning(ex, "Programmation {Id} ({Name}) non lancée", run.ScheduleId, run.Name);
            await audit.LogAsync(user, AuditActions.ActionScheduleRun, AuditEntityTypes.Datacenter, run.DatacenterId, new AuditContext
            {
                EntityName = run.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(ScheduledKeyRefusal.AuditKey(ex, nameof(Messages.ActionPlanner_Audit_Refused)), run.Name, reason)
            });
            return new ActionPlanLaunch(null, reason, mustBeSaved);
        }
    }

    /// <summary>End of what a run launched now may write.</summary>
    private DateTimeOffset ArmedUntil() => time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, settings.GetInteger(SecuritySettings.JobArmingMaxHours)));

    /// <summary>Snapshots of each VM right now; one that cannot be read is left out (its step then fails, without acting).</summary>
    private async Task<IReadOnlyDictionary<int, SnapshotsAtStart>> LastSnapshotsAsync(string datacenterId, IReadOnlyList<int> vmIds, CancellationToken ct)
    {
        var last = new System.Collections.Concurrent.ConcurrentDictionary<int, SnapshotsAtStart>();
        await Parallel.ForEachAsync(vmIds, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (vmId, token) =>
        {
            try
            {
                var snapshots = await guests.GetSnapshotsAsync(datacenterId, vmId, token);
                last[vmId] = new SnapshotsAtStart(SnapshotLastRules.Last(snapshots), snapshots.Min(s => s.Created));
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Snapshots de la VM {VmId} illisibles au lancement : {Message}", vmId, ex.Message);
            }
        });
        return last;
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

            var done = 0;
            var stopped = new Dictionary<int, ChainStop>();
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
                        var startsLater = run.Steps.Skip(i).Any(s => s.Kind == ActionStepKind.Start);
                        var guestIds = guestList.Where(g => !g.IsTemplate && g.Node == node && target.VmIds.Contains(g.VmId)).Select(g => g.VmId).Order().ToList();
                        foreach (var vmId in guestIds)
                        {
                            try
                            {
                                done += await CountChainAsync(chain, user, vmId, title, context, token, stopped, startsLater) ?? 0;
                            }
                            catch (Exception ex) when (!token.IsCancellationRequested)
                            {
                                // The first failure stops the node: the VMs left as they were are named.
                                var rest = guestIds.Where(id => id > vmId).Select(Named).ToList();
                                throw new InvalidOperationException(rest.Count == 0 ? F(Messages.ActionPlanner_Node_GuestFailed, Named(vmId), ex.Message)
                                    : F(Messages.ActionPlanner_Node_GuestFailedRest, Named(vmId), ex.Message.TrimEnd('.'), ObjectList.Block(rest)), ex);
                            }
                        }

                        vmSteps.Clear();
                    }

                    if (step is null)
                        break;
                    var label = ActionScheduleRules.Label(step.Kind);
                    await context.ReportAsync(F(Messages.ActionPlanner_Step_Running, i + 1, run.Steps.Count, label));
                    try
                    {
                        if (await RunNodeStepAsync(run, user, datacenter, node, step, title, context, token))
                            done++;
                        else
                            await context.ReportAsync(F(Messages.ActionPlanner_Step_Skipped, label));
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        throw new InvalidOperationException(F(Messages.ActionPlanner_Step_Failed, label, ex.Message), ex);
                    }
                }
            }
            catch (Exception ex)
            {
                Volatile.Write(ref failed, true);
                if (token.IsCancellationRequested)
                    throw;
                // The rest of the node is dropped, "Start" included: the VMs that it was to start again are named (Health keeps them too).
                var left = new List<string>();
                foreach (var (vmId, stop) in stopped.Where(s => s.Value.StartPlanned).OrderBy(s => s.Key))
                {
                    if (await RunningAsync(run.DatacenterId, vmId, token) != true)
                        left.Add($"{stop.Name} ({vmId})");
                }

                if (left.Count == 0)
                    throw;
                throw new InvalidOperationException(F(Messages.ActionPlanner_Node_LeftOff, ex.Message.TrimEnd('.'), ObjectList.Block(left)), ex);
            }

            await SayDoneAsync(context, done);
            return null;

            string Named(int vmId) => guestList.FirstOrDefault(g => g.VmId == vmId) is { } g ? $"{g.Name} ({vmId})" : vmId.ToString(CultureInfo.InvariantCulture);
        }))];
    }

    /// <summary>
    ///     Sequence of a VM: each action waits for the actual end of its task before the next one; a failed action throws (failed step, sequence
    ///     stopped for this VM only). VM not found (deleted): noted, ignored.
    /// </summary>
    internal async Task<string?> RunChainAsync(ActionPlanRun run, AppUser user, int vmId, string title, JobStepContext context, CancellationToken ct)
    {
        if (await CountChainAsync(run, user, vmId, title, context, ct) is { } done)
            await SayDoneAsync(context, done);
        return null;
    }

    private static Task SayDoneAsync(JobStepContext context, int done) =>
        context.ReportAsync(F(Messages.ActionPlanner_Step_Done, Words.N(done, Messages.ActionPlanner_Done_Action, Messages.ActionPlanner_Done_Actions)));

    /// <summary>
    ///     Actions actually done on this VM; null if it is no longer the one chosen (said in the step). <paramref name="stopped" />: the VMs shut down by the
    ///     run and not started again yet; <paramref name="startsLater" />: a "Start" comes after these steps (sequence of a node, cut into parts).
    /// </summary>
    private async Task<int?> CountChainAsync(ActionPlanRun run, AppUser user, int vmId, string title, JobStepContext context, CancellationToken ct,
        Dictionary<int, ChainStop>? stopped = null, bool startsLater = false)
    {
        stopped ??= [];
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
        var replaced = run.TargetKind == PlanTargetKind.Vm && run.TargetsSetAt is { } setAt ? await BornAfterAsync(run.DatacenterId, vmId, setAt, ct) : false;
        if (replaced == true)
        {
            await context.ReportAsync(Messages.ActionPlanner_Vm_Replaced);
            return null;
        }

        // No trace of its creation: a snapshot from before the choice of the targets proves that it is the same VM, otherwise nothing does.
        if (replaced is null && GoesBackBeforeTheRun(run.Steps))
        {
            if (run.LastSnapshots?.GetValueOrDefault(vmId) is not { } known)
                throw ApiException.InvalidState(Messages.ActionPlanner_Snapshots_Unread);
            if (!(known.Oldest < run.TargetsSetAt))
                throw ApiException.InvalidState(Messages.ActionPlanner_Vm_Unproved);
        }

        string? snapshot = null;
        var done = 0;
        for (var i = 0; i < run.Steps.Count; i++)
        {
            var step = run.Steps[i];
            var label = ActionScheduleRules.Label(step.Kind);
            await context.ReportAsync(F(Messages.ActionPlanner_Step_Running, i + 1, run.Steps.Count, label));
            var stops = step.Kind is ActionStepKind.Shutdown or ActionStepKind.ForceStop;
            try
            {
                if (stops)
                    await NoteStopAsync(run, vmId, startsLater || run.Steps.Skip(i + 1).Any(s => s.Kind == ActionStepKind.Start), stopped, context, ct);
                if (await RunStepAsync(run, user, vmId, step, snapshot, title, context, ct))
                    done++;
                else
                    await context.ReportAsync(F(Messages.ActionPlanner_Step_Skipped, label));
                if (step.Kind == ActionStepKind.Start && stopped.Remove(vmId, out var back) && back.StartPlanned)
                    await ForgetStopAsync(run.DatacenterId, vmId);
                if (step.Kind == ActionStepKind.Snapshot)
                    snapshot = ActionScheduleRules.SnapshotName(step.SnapshotName, run.DueAt, time.LocalTimeZone, run.DatedSnapshot);
                else if (step.Kind is ActionStepKind.DeleteSnapshot or ActionStepKind.RollbackLastDelete)
                    snapshot = null;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The rest is dropped, "Start" included: a VM that this run shut down does not stay off without a word.
                var said = stopped.Remove(vmId, out var stop) ? await AfterFailureAsync(run.DatacenterId, vmId, stop, step.Kind, user, ct) : null;
                throw new InvalidOperationException(F(Messages.ActionPlanner_Step_Failed, label, said is null ? ex.Message : $"{ex.Message.TrimEnd('.')}. {said}"), ex);
            }
        }

        // Only actions actually done count: a step with nothing to do (VM already in the wanted state) is not "done".
        return done;
    }

    /// <summary>
    ///     Before the stop of a running VM: which one it is, and, if the sequence is to start it again, a note that Health reads (a restart of wilco in the
    ///     middle no longer forgets it).
    /// </summary>
    private async Task NoteStopAsync(ActionPlanRun run, int vmId, bool startPlanned, Dictionary<int, ChainStop> stopped, JobStepContext context, CancellationToken ct)
    {
        var guest = (await inventory.FindGuestAsync(run.DatacenterId, vmId, ct)).Guest;
        if (!guest.IsRunning)
            return;
        var identity = startPlanned ? await guests.CaptureIdentityAsync(run.DatacenterId, vmId, ct) : null;
        if (startPlanned && guestStops is not null)
            await guestStops.AddAsync(new GuestStopRecord(run.DatacenterId, vmId, guest.Name, guest.Node, context.JobId, time.GetUtcNow()), ct);
        stopped[vmId] = new ChainStop(guest.Name, identity, startPlanned);
    }

    /// <summary>VM running again, or its number taken by another one: its note goes away; a database error does not undo what is done.</summary>
    private async Task ForgetStopAsync(string datacenterId, int vmId)
    {
        if (guestStops is null)
            return;
        try
        {
            await guestStops.CloseAsync(datacenterId, vmId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "VM {VmId} éteinte par une programmation : note non effacée", vmId);
        }
    }

    /// <summary>State read at the source; null: unreadable, nothing is known.</summary>
    private async Task<bool?> RunningAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            return (await guests.LiveStateAsync(datacenterId, vmId, ct))?.Running;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("VM {VmId} : état illisible après un échec ({Message})", vmId, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Sequence stopped after it shut this VM down: started again if a "Start" was to follow and it is still the same VM, otherwise said off. Returns what
    ///     to add to the failure; null: nothing to say (running, or not read).
    /// </summary>
    private async Task<string?> AfterFailureAsync(string datacenterId, int vmId, ChainStop stop, ActionStepKind failed, AppUser user, CancellationToken ct)
    {
        var running = await RunningAsync(datacenterId, vmId, ct);
        // The stop itself failed: only a VM seen off was stopped by it.
        if (running == true || (running is null && failed is ActionStepKind.Shutdown or ActionStepKind.ForceStop))
            return null;
        if (!stop.StartPlanned || failed == ActionStepKind.Start)
            return running == false ? F(Messages.ActionPlanner_LeftOff, stop.Name) : null;
        try
        {
            if (await guests.EnsureSameGuestAsync(stop.Identity, ct, stopped: true) == GuestIdentityMatch.Gone)
                return null;
            return (await guests.StartStoppedGuestAsync(datacenterId, vmId, stop.Name, user, ct)).Said;
        }
        catch (GuestReplacedException ex)
        {
            await ForgetStopAsync(datacenterId, vmId);
            return F(Messages.ActionPlanner_NotStartedAgain, stop.Name, ex.Message);
        }
        catch (ApiException ex)
        {
            return F(Messages.ActionPlanner_NotStartedAgain, stop.Name, ex.Message);
        }
    }

    /// <summary>
    ///     Execution guard (reused number): was the VM that holds the number today born after the choice of the schedule's targets
    ///     (<see cref="GuestLifeRules.Replaced" />, margin from the Settings)? Its creation is read again at each run (never the one kept in
    ///     memory); unknown or VM not found: no. Deleted VMs are already removed from schedules (<see cref="ActionScheduleGuests" />).
    /// </summary>
    internal async Task<bool> ReplacedAsync(ActionPlanRun run, int vmId, CancellationToken ct) =>
        run.TargetsSetAt is { } setAt && await IsReplacedAsync(run.DatacenterId, vmId, setAt, ct);

    public async Task<bool> IsReplacedAsync(string datacenterId, int vmId, DateTimeOffset setAt, CancellationToken ct) =>
        await BornAfterAsync(datacenterId, vmId, setAt, ct) == true;

    /// <summary><see cref="IsReplacedAsync" />, null when there is no trace of the creation of the VM: a step that loses data does not take it for a no.</summary>
    private async Task<bool?> BornAfterAsync(string datacenterId, int vmId, DateTimeOffset setAt, CancellationToken ct)
    {
        try
        {
            creations?.Forget(datacenterId, vmId);
            var born = (await guests.GetCreationAsync(datacenterId, vmId, ct))?.Latest;
            return born is null ? null : GuestLifeRules.Replaced(setAt, born, TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds)));
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return false;
        }
    }

    /// <summary>Goes back to a snapshot that the sequence has not taken itself.</summary>
    private static bool GoesBackBeforeTheRun(IReadOnlyList<ActionStepDto> steps)
    {
        var own = false;
        foreach (var step in steps)
        {
            if (step.Kind is ActionStepKind.RollbackLast or ActionStepKind.RollbackLastDelete && !own)
                return true;
            own = step.Kind == ActionStepKind.Snapshot || (own && step.Kind is not (ActionStepKind.DeleteSnapshot or ActionStepKind.RollbackLastDelete));
        }

        return false;
    }

    /// <summary>One action; false if there was nothing to do (VM already started, already on the target node…).</summary>
    private async Task<bool> RunStepAsync(ActionPlanRun run, AppUser user, int vmId, ActionStepDto step, string? snapshot, string title,
        JobStepContext context, CancellationToken ct)
    {
        var dc = run.DatacenterId;
        var guest = (await inventory.FindGuestAsync(dc, vmId, ct)).Guest;
        // The list of Proxmox is late by some seconds: a VM just shut down still "runs" there, and its "Start" would be skipped.
        var alreadyOn = step.Kind == ActionStepKind.Start && guest.IsRunning && await guests.LiveStateAsync(dc, vmId, ct) is not { Running: false };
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
                // The snapshot of the sequence if there is one, otherwise the most recent of the VM when the run started; none: nothing to do.
                var (last, taken) = (snapshot, (DateTimeOffset?)null);
                if (last is null)
                {
                    if (run.LastSnapshots?.GetValueOrDefault(vmId) is not { } atStart)
                        throw ApiException.InvalidState(Messages.ActionPlanner_Snapshots_Unread);
                    (last, taken) = (atStart.Last?.Name, atStart.Last?.Created);
                }

                if (last is null)
                    return false;
                await WaitAsync(await guests.RollbackSnapshotAsync(dc, vmId, last,
                    new SnapshotRollbackRequest { ConfirmName = guest.Name, StartAfter = guest.IsRunning, Created = taken }, user, ct), context, title, ct);
                if (step.Kind == ActionStepKind.RollbackLast)
                    return true;
                result = await guests.DeleteSnapshotAsync(dc, vmId, last, guest.Name, user, ct, taken);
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
            case ActionStepKind.Start when alreadyOn:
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
        // The restart task ends at the stop: the next action needs a VM that is really back.
        if (step.Kind == ActionStepKind.Reboot)
            await guests.EnsureRestartedAsync(dc, vmId, null, ct);
        // Under HA, the task only forwards the request: the next action needs a VM that is really off.
        else if (step.Kind is ActionStepKind.Shutdown or ActionStepKind.ForceStop)
            await guests.EnsureStoppedAsync(dc, vmId, ct);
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
                // A job of its own, that the approval covers: the scheduler replaces no script under its own number.
                try
                {
                    var one = new NodeScriptsRequest { Nodes = [node], UpdateScript = true, RemoveNag = false };
                    return Done(await StartAndWaitAsync(() => nodeOps.StartScriptsAsync(dc, one, user, ct), ct));
                }
                catch (ApiException ex) when (ex.Message == Messages.ClusterOps_NothingToDo)
                {
                    return false;
                }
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
            // Shut down: maintenance ends at power-on (by hand, or by another schedule); the run does not wait for it.
            var stop = await maintenance.StartAsync(dc, node, request, user, ct, scheduled: true);
            maintenances?.NoteScheduledStop(stop.Id);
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
        if (pbsServer is not null && run.IsOnItsOwn)
            arming.HoldForScheduledJob(context.JobId, user.ArmingId, pbsServer);
        else if (pbsServer is not null)
            arming.HoldForResumedJob(context.JobId, user.ArmingId, pbsServer, ArmedUntil());
        // Armed by passkey: this job writes there under what the schedule signed for that server.
        if (pbsServer is not null && run.Inputs.KeyId is null
            && arming.BindJobScope(context.JobId, user.Id, pbsServer, OperationScope.Current, ArmedUntil()) is { Length: > 0 } refusal)
            throw ApiException.Locked(F(Messages.Error_Passkey_JobRefused, pbsServer.Name, PasskeyRefusalTexts.Of(refusal)), pbsServer.Name);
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
                var read = await docker.ReadAsync(dc, vmId, true, ct, user);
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
