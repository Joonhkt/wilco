using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Update of the whole cluster (rolling update): a single job, each server is in it a group of subtasks, the actions of its
///     full maintenance (check, prepare, empty, update, restart if needed, verify, bring the VMs back), one after the other;
///     a server already up to date is skipped, a blocking action that does not succeed suspends the rest ("continue anyway", interrupt, then
///     "Resume" where it was, or start again, the up-to-date servers being skipped). Proposed order: by name, HA master last; refused
///     if quorum does not hold without one server or if Ceph is not healthy.
/// </summary>
internal sealed partial class MaintenanceService
{
    public async Task<ClusterUpdatePreviewDto> PreviewClusterAsync(string datacenterId, MaintenanceUpdateMode? mode, ClusterMaintenanceAction action, CancellationToken ct,
        bool byZone = false)
    {
        // "Zone by zone" requested: the groups with their verdict (together, or the reason for the fallback); otherwise the previous preview.
        var request = byZone ? new ClusterUpdateRequest { UpdateMode = mode, Action = action, ByZone = true } : null;
        if (request is not null && ClusterZoneRefusal(request, null) is { } refused)
            throw ApiException.Validation(refused);
        // "Zone by zone" preview: the Ceph answer (three SSH commands per group) is kept for the duration of the "readings kept between
        // two previews", as for the wizard plan; the start always re-reads.
        return await ClusterPreviewAsync(await inventory.GetDatacenterAsync(datacenterId, ct), mode, action, ct, request, reuseCeph: request is not null);
    }

    public async Task<ClusterPlanDto> PlanClusterAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ClusterZoneRefusal(request, null) is { } refused)
            throw ApiException.Validation(refused);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Order or choices changed in the wizard: the migration constraints read by the preview are kept for a while.
        var preview = await ClusterPreviewAsync(datacenter, request.UpdateMode, request.Action, ct, request, reuseReads: true);
        if (ClusterUpdatePlanner.Arrange(preview.Nodes, request.Order).Error is { } invalid)
            throw ApiException.Validation(invalid);
        return preview.Plan ?? throw ApiException.InvalidState(preview.Blocked ?? Messages.ClusterPlan_Unreadable);
    }

    /// <summary>
    ///     "Zone by zone" refused: with "Move only" (nothing restarts: no gain) or "Pin and restart" (one
    ///     node at a time is its rule); null: allowed, or not requested.
    /// </summary>
    private static string? ClusterZoneRefusal(ClusterUpdateRequest request, IReadOnlyList<NicPinNode>? nicPins) =>
        !request.ByZone ? null
        : request.Action == ClusterMaintenanceAction.MoveOnly ? Messages.Zone_Refused_MoveOnly
        : nicPins is not null ? Messages.Zone_Refused_NicPins
        : null;

    /// <summary>Job title: update, rolling restart, or moving the VMs ("Move only").</summary>
    private static string ClusterTitle(DatacenterRecord datacenter, ClusterMaintenanceAction action) => ClusterMaintenanceActions.Title(action, datacenter.Name);

    public async Task<JobDto> StartClusterAsync(string datacenterId, ClusterUpdateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        try
        {
            return await StartClusterReservedAsync(datacenter, request, user, ct);
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status400BadRequest or StatusCodes.Status409Conflict)
        {
            // Refusal traced: invalid order, quorum or Ceph, server offline, maintenance in progress.
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_Refused), ToolIds.Maintenance, ClusterTitle(datacenter, request.Action), ex.Message)
            });
            throw;
        }
    }

    public async Task<JobDto> StartNicPinningAsync(DatacenterRecord datacenter, IReadOnlyList<NicPinNode> plan, IReadOnlyDictionary<string, string> arrivals,
        AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Count == 0)
            throw ApiException.Validation(Messages.NetworkAlign_NothingChosen);
        return await StartClusterReservedAsync(datacenter, new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, ArrivalStorages = arrivals }, user, ct, plan);
    }

    public async Task<IReadOnlyList<ArrivalChoiceDto>> NicPinArrivalsAsync(DatacenterRecord datacenter, IReadOnlyList<string> nodes, CancellationToken ct) =>
        nodes.Count == 0 ? []
            : (await ClusterPreviewAsync(datacenter, null, ClusterMaintenanceAction.Reboot, ct, new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot },
                reuseReads: true, only: nodes)).Plan?.ArrivalChoices ?? [];

    private async Task<JobDto> StartClusterReservedAsync(DatacenterRecord datacenter, ClusterUpdateRequest request, AppUser user, CancellationToken ct,
        IReadOnlyList<NicPinNode>? nicPins = null)
    {
        // Revalidated by the API: an unknown choice for the VMs on local disk is refused.
        if (request.LocalDisks.Values.Any(c => !MaintenanceLocalDiskRules.IsValid(c)))
            throw ApiException.Validation(Messages.Maintenance_LocalDisks_Invalid);
        if (!MaintenanceStoppedRules.IsValid(request.StoppedStayVmIds, MaintenanceValidator.MaxShutdownVms)
            || !MaintenanceStoppedRules.IsValid(request.DeleteSnapshotVmIds, MaintenanceValidator.MaxShutdownVms))
            throw ApiException.Validation(Messages.Maintenance_Validation_Unknown);
        if (request.LocalDiskStorages.Values.Concat(request.ArrivalStorages.Values).Select(ProxmoxValidator.StorageId).OfType<string>().FirstOrDefault() is { } storageError)
            throw ApiException.Validation(storageError);
        if (ClusterZoneRefusal(request, nicPins) is { } zoneRefusal)
            throw ApiException.Validation(zoneRefusal);
        if (!maintenances.TryReserve(datacenter.Id))
            throw ApiException.Conflict(F(Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
        (ClusterRun Run, string Id)? launched = null;
        try
        {
            // Rolling restart started again after a failure: start of the first attempt, read before this job becomes the last one.
            var since = request.Action == ClusterMaintenanceAction.Reboot && nicPins is null ? RebootSince(datacenter) : null;
            // Pin and restart: migration plan computed on the pinned nodes only, the others are only targets.
            var preview = await ClusterPreviewAsync(datacenter, request.UpdateMode, request.Action, ct, request,
                only: nicPins?.Select(p => p.Node).ToList());
            if (preview.Blocked is { } blocked)
                throw ApiException.InvalidState(blocked);
            var (ordered, invalid) = ClusterUpdatePlanner.Arrange(preview.Nodes, request.Order);
            if (invalid is not null)
                throw ApiException.Validation(invalid);
            // "Zone by zone": the verdict redone right now must be the one the person saw (a zone seen "node by node" never goes
            // "together" without having been shown, nor the reverse); otherwise nothing is started and the refusal says the current verdict.
            if (request is { ByZone: true, ZonesSeen: { } seen } && ClusterZoneRules.Changed(seen, preview.Zones) is { } changed)
                throw ApiException.InvalidState(changed);
            // Same for the VMs on local disk: shut down, or disk moved, only if the plan the person read said so.
            if (MaintenanceLocalDiskRules.Unseen(request.LocalDisksSeen, preview.Plan?.LocalDiskGuests ?? []) is { Count: > 0 } unseen)
                throw ApiException.InvalidState(F(Messages.Maintenance_LocalDisks_Unseen, ObjectList.Block(unseen)));
            // Migration plan redone on today's RAM: the plan shown is the one that will be carried out, refused if impossible.
            if (preview.Plan is { Verdict: ClusterPlanVerdict.Impossible } plan)
                throw ApiException.InvalidState(plan.Steps.FirstOrDefault(s => s.Number == plan.BlockedStep) is { } stuck && ClusterPlanQuestionRules.Question(stuck) is { } question
                    ? F(Messages.ClusterPlan_RefusedAsk, plan.Reason, question)
                    : F(Messages.ClusterPlan_Refused, plan.Reason));
            // Local disks: the destination storage of each target node is chosen by the person, among its own.
            if (preview.Plan is { } planned && MigrationStorageRules.MissingArrival(planned.ArrivalChoices, request.ArrivalStorages) is { } arrivalNode)
                throw ApiException.Validation(F(Messages.ClusterUpdate_ArrivalMissing, arrivalNode));

            var maintenance = ClusterMaintenanceRequest(request, preview);
            // Local disks moved: markers of each VM taken now (wizard validation), kept with the job and its resume.
            if (maintenance.LocalDiskMoves.Count > 0)
                maintenance = maintenance with
                {
                    LocalDiskMoveIdentities = [.. await Task.WhenAll(maintenance.LocalDiskMoves.Keys.Select(vmId => guests.CaptureIdentityAsync(datacenter.Id, vmId, ct)))]
                };
            var known = await LaunchedGuestsAsync(datacenter, null, ct);
            var localDisks = preview.Plan?.LocalDiskGuests ?? [];
            IReadOnlyList<int> ignored = preview.Plan is null ? [] : MaintenanceLocalDiskRules.Ignored(request.LocalDisks, localDisks.Select(g => g.VmId));
            // "Zone by zone": the groups the preview has just retained as "together"; the others go one server at a time.
            IReadOnlyList<ClusterZoneGroup> zones = preview.ByZone ? [.. preview.Zones.Where(z => z.Together).Select(z => new ClusterZoneGroup(z.Name, z.Nodes))] : [];
            var cluster = new ClusterRun(datacenter, user, maintenance, request.Action, since, ClusterParallelism(maintenance))
            {
                NicPins = nicPins ?? [],
                Zones = zones,
                Kept = Keep(known),
                LocalDisksLine = MaintenanceLocalDiskRules.Line(
                    [.. localDisks.Where(g => g.Choice == MaintenanceLocalDisks.Migrate).Select(g => $"{g.Name} ({g.VmId})")],
                    [.. localDisks.Where(g => g.Choice == MaintenanceLocalDisks.Shutdown).Select(g => $"{g.Name} ({g.VmId})")], ignored,
                    [.. localDisks.Where(g => g.Choice == MaintenanceLocalDisks.MoveDisk).Select(g => $"{g.Name} ({g.VmId}) → {g.MoveStorage}")],
                    [.. localDisks.Where(g => g.ReplacedStorage is not null)
                        .Select(g => MaintenanceLocalDiskRules.Replaced($"{g.Name} ({g.VmId})", g.ReplacedStorage!, g.MoveStorage))])
                    + (request.StoppedStayVmIds.Count > 0 ? F(Messages.Maintenance_Stopped_Audit, ObjectList.Block(request.StoppedStayVmIds.Order())) : "")
            };
            // Pin and restart: only the nodes with cards to pin, in the requested order (one at a time).
            var servers = nicPins is null ? ClusterServers(ordered, preview) : nicPins.Select(p => p.Node).ToList();
            if (servers.FirstOrDefault(n => preview.Nodes.All(p => p.Node != n || !p.Online)) is { } offline)
                throw ApiException.InvalidState(F(Messages.ClusterUpdate_NodeFailed, offline));
            // Resume data: what is needed to resume where it was from its page (even after an API restart).
            var resume = MaintenanceResume.Serialize(new MaintenanceResumeData
            {
                Node = servers[0], Request = maintenance, Operations = maintenance.Operations, UpdateMode = maintenance.UpdateMode ?? MaintenanceUpdateMode.Manual,
                Parallelism = cluster.Parallelism, Cluster = servers, Action = request.Action, Since = since, NicPins = nicPins,
                Zones = zones.Count > 0 ? zones : null, Guests = known
            });
            var job = await jobs.StartPhasesAsync(ToolIds.Maintenance, nicPins is null ? ClusterTitle(datacenter, request.Action) : F(Messages.NicPin_Title, datacenter.Name),
                datacenter, user, ClusterPhases(cluster, servers),
                nicPins is not null ? AppLinks.Datacenter(datacenter.Id) : MaintenancePlanner.WizardPath(datacenter.Id, MaintenancePlanner.ClusterChoice, request.Action switch
                {
                    ClusterMaintenanceAction.Reboot => MaintenancePlanner.PresetReboot,
                    ClusterMaintenanceAction.MoveOnly => MaintenancePlanner.PresetMove,
                    _ => null
                }),
                resume, nicPins is null ? OperationCodes.MaintenanceNow : OperationCodes.NicPinning);
            launched = (cluster, job.Id);
            maintenances.RegisterCluster(datacenter.Id, job.Id);
            // "VMs on local disk" choice traced in the audit (and in the job log, at the first server).
            await audit.LogAsync(user, AuditActions.NodeUpgrade, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.Maintenance_LocalDisks_Audit), cluster.LocalDisksLine)
            });
            logger.LogInformation("Maintenance du cluster {Datacenter} ({Action}) lancée par {User} : {Nodes} ({Reboot}, disques locaux éteints : {LocalDisks}, ensemble : {Zones})",
                datacenter.Name, request.Action, user.Email, string.Join(", ", servers), request.Reboot,
                string.Join(", ", maintenance.LocalDiskShutdownVmIds), string.Join(" | ", zones.Select(z => string.Join("+", z.Nodes))));
            return job;
        }
        finally
        {
            maintenances.Release(datacenter.Id);
            // The job only learns its identifier once the reservation is released: otherwise the checks of the first server, which take it
            // again, still found it held by this start ("mass action in progress").
            launched?.Run.JobId.TrySetResult(launched.Value.Id);
        }
    }

    /// <summary>
    ///     Servers of the job, in the order followed: the chosen order; "Zone by zone", that of the preview groups (the servers of a
    ///     location follow one another, it is also the order of the migration plan shown), then the servers without a group (up to date: skipped at
    ///     their turn).
    /// </summary>
    private static List<string> ClusterServers(IReadOnlyList<ClusterUpdateNodeDto> ordered, ClusterUpdatePreviewDto preview)
    {
        var all = ordered.Select(n => n.Node).ToList();
        if (!preview.ByZone)
            return all;
        var zoned = preview.Zones.SelectMany(z => z.Nodes).Where(all.Contains).Distinct(StringComparer.Ordinal).ToList();
        return [.. zoned, .. all.Except(zoned, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Maintenance of each server according to the action: the maintenance offered by default (noout set then removed, evacuate, update,
    ///     restart if needed or always, check, bring the VMs back), in the chosen mode, blocking snapshots deleted if requested;
    ///     "Restart": without the update, restart always; "Move only": empty then bring back. Plan choices: non-migratable
    ///     VMs (refusal or shutdown), VMs shut down during their step, variant without returning the VMs, VMs on local disk (choice per VM resolved
    ///     on the computed list: VM absent, threshold default). The same at start and at simulation.
    /// </summary>
    private static MaintenanceRequest ClusterMaintenanceRequest(ClusterUpdateRequest request, ClusterUpdatePreviewDto preview)
    {
        var localDisks = preview.Plan?.LocalDiskGuests ?? [];
        return new MaintenanceRequest
        {
            Operations = ClusterMaintenanceActions.Operations(request.Action, request.KeepMoved), UpdateMode = preview.UpdateMode,
            DeleteSnapshots = request.DeleteSnapshots, DeleteSnapshotVmIds = request.DeleteSnapshotVmIds, ArrivalStorages = request.ArrivalStorages,
            SnapshotsSeen = !MaintenanceSnapshotRules.AnyAsked(request.DeleteSnapshots, request.DeleteSnapshotVmIds) ? null
                : request.SnapshotsSeen ?? MaintenanceSnapshotRules.Seen(preview.Plan?.Steps.SelectMany(s => s.Guests).Select(g => (g.VmId, g.Snapshots)) ?? []),
            Reboot = request.Action == ClusterMaintenanceAction.Reboot ? MaintenanceRebootMode.Always : request.Reboot,
            NonMigratable = request.NonMigratable, ShutdownVmIds = request.ShutdownVmIds, StoppedStayVmIds = request.StoppedStayVmIds,
            LocalDiskShutdownVmIds = preview.Plan is null
                ? [.. request.LocalDisks.Where(c => c.Value == MaintenanceLocalDisks.Shutdown).Select(c => c.Key)]
                : [.. localDisks.Where(g => g.Choice == MaintenanceLocalDisks.Shutdown).Select(g => g.VmId)],
            // Disks moved to a shared storage before the first server (stopped VMs without a compatible storage): choice resolved by the plan.
            LocalDiskMoves = localDisks.Where(g => g is { Choice: MaintenanceLocalDisks.MoveDisk, MoveStorage: not null }).ToDictionary(g => g.VmId, g => g.MoveStorage!)
        };
    }

    private async Task<ClusterUpdatePreviewDto> ClusterPreviewAsync(DatacenterRecord datacenter, MaintenanceUpdateMode? requested, ClusterMaintenanceAction action,
        CancellationToken ct, ClusterUpdateRequest? planFor = null, bool reuseReads = false, IReadOnlyList<string>? only = null, bool reuseCeph = false)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var updates = (await tools.UpdatesAsync(datacenter.Id, ct)).ToDictionary(u => u.Node, StringComparer.Ordinal);
        var master = await ClusterFacts.ReadHaMasterAsync(reader, ct);
        var since = action == ClusterMaintenanceAction.Reboot ? RebootSince(datacenter) : null;
        var now = time.GetUtcNow();
        var list = ClusterUpdatePlanner.Order(nodes.Select(n => (updates.TryGetValue(n.Name, out var u)
            ? new ClusterUpdateNodeDto
            {
                Node = n.Name, Online = n.Online && u.Online, Packages = u.Packages.Count, PackageList = PackageListRules.Ordered(u.Packages),
                RebootRequired = u.RebootRequired,
                KernelUpdatePending = u.KernelUpdatePending, Error = u.Error
            }
            : new ClusterUpdateNodeDto { Node = n.Name, Online = n.Online }) with
        {
            Rebooted = n.Online && ClusterUpdatePlanner.RebootedSince(n.UptimeSeconds, now, since)
        }), master);
        var modes = await UpdateModesAsync(datacenter, list.All(n => n.Online), ct);
        var (checks, ceph) = await ClusterChecksAsync(reader, nodes, maintenances.ForQuorum(datacenter.Id, nodes), ct);
        // Network change waiting on a server that will restart: applied by the restart, refused before the first server is emptied.
        if (action != ClusterMaintenanceAction.MoveOnly
            && await PendingNetwork.RefusalAsync(reader, list.Where(n => n.Online && ClusterMaintenanceActions.ToDo(action, n) && only?.Contains(n.Node) != false)
                .Select(n => n.Node), ct) is { } pendingNetwork)
        {
            checks = [.. checks, new MaintenanceCheckDto
            {
                Code = "network", Label = Messages.Maintenance_Check_Network, Status = MaintenanceCheckStatus.Blocking, Message = pendingNetwork
            }];
        }

        var active = maintenances.ActiveCluster(datacenter.Id);
        var request = planFor ?? new ClusterUpdateRequest { Action = action };
        var (zones, plan) = await ClusterZonesAsync(datacenter, reader, nodes, list, master, request, ceph, reuseReads, only, ct, reuseReads || reuseCeph);
        return new ClusterUpdatePreviewDto
        {
            Datacenter = datacenter.ToRef(),
            Nodes = list,
            UpdateModes = modes,
            UpdateMode = MaintenancePlanner.UpdateMode(requested, modes),
            Checks = checks,
            HaMaster = master,
            Action = action,
            Blocked = active is not null
                ? F(Messages.ClusterUpdate_Running, datacenter.Name, active.Title)
                : Busy(datacenter.Id) is { } busy ? busy
                : ClusterUpdatePlanner.Blocked(list, [.. maintenances.TitlesIn(datacenter.Id).Keys], checks, ClusterMaintenanceActions.EveryNode(action)),
            ActiveJobId = active?.Id,
            Plan = plan is null ? null : plan with { Zones = zones },
            Zones = zones,
            ByZone = request.ByZone && zones.Count > 0
        };
    }

    /// <summary>
    ///     "Zone by zone": the server groups by CRUSH location (empty without Ceph, without site, or not relevant: "Move
    ///     only", "Pin and restart"), and the migration plan. Not requested: the groups only (the wizard can offer
    ///     the option) and the previous plan. Requested: each group of several servers says "together" or the reason for the node-by-node fallback,
    ///     in this order: application entry points, quorum without the group, Ceph's answer for its OSDs and monitors together (not read:
    ///     no), RAM (the plan is redone with this group one by one: the plan shown is the one that will be followed).
    /// </summary>
    private async Task<(IReadOnlyList<ClusterZoneDto> Zones, ClusterPlanDto? Plan)> ClusterZonesAsync(DatacenterRecord datacenter, ProxmoxClient reader,
        IReadOnlyList<NodeSummary> nodes, IReadOnlyList<ClusterUpdateNodeDto> list, string? master, ClusterUpdateRequest request, CephSnapshot ceph, bool reuseReads,
        IReadOnlyList<string>? only, CancellationToken ct, bool reuseCeph = false)
    {
        var groups = only is null && request.Action != ClusterMaintenanceAction.MoveOnly ? ClusterGroups(list, master, request, ceph) : [];
        if (groups.All(g => g.Nodes.Count < 2))
            return ([], await ClusterPlanAsync(datacenter, reader, nodes, list, master, request, reuseReads, ct, only));
        if (!request.ByZone)
            return ([.. groups.Select(g => new ClusterZoneDto { Name = g.Name, Nodes = g.Nodes })],
                await ClusterPlanAsync(datacenter, reader, nodes, list, master, request, reuseReads, ct, only));

        var (quorum, votes) = await ClusterFacts.ReadQuorumVotesAsync(reader, nodes, ct);
        string[] urls = [datacenter.ApiUrl, .. datacenter.FallbackUrls];
        var verdicts = new Dictionary<string, (bool Together, string? Reason)>(StringComparer.Ordinal);
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in groups.Where(g => g.Nodes.Count > 1))
        {
            var members = nodes.Where(n => group.Nodes.Contains(n.Name, StringComparer.Ordinal)).ToList();
            string[] ids = [.. members.SelectMany(n => n.Ip is { Length: > 0 } ip ? new[] { n.Name, ip } : [n.Name])];
            var others = nodes.Where(n => n.Online && !group.Nodes.Contains(n.Name, StringComparer.Ordinal)).Select(n => n.Ip).ToList();
            // All the application entry points in the group, with no other cluster member to go through: never together.
            var everyEntry = EntryDoorRules.IsOnlyDoor(urls, ids)
                             && EntryDoorRules.RerouteDoor(datacenter.ApiUrl, datacenter.FallbackUrls, ids, others, !string.IsNullOrWhiteSpace(datacenter.TlsCaCertificate),
                                 !string.IsNullOrEmpty(datacenter.TlsFingerprint), MemberDoors(datacenter)) is null;
            var breaks = QuorumRules.GroupLossBreaksQuorum(votes, group.Nodes, quorum.QDevice);
            // Ceph is only queried if the rest holds (three commands per group); for a group, not read means no.
            var stop = everyEntry || breaks != false ? null : await CephStopAsync(datacenter, group.Nodes, ct, always: true, reuse: reuseCeph);
            verdicts[group.Name] = ClusterZoneRules.Verdict(group, everyEntry, breaks, stop, cephPresent: true, planFits: true);
            if (ClusterZoneRules.CephDetail(stop) is { } detail)
                details[group.Name] = detail;
        }

        ClusterPlanDto? plan;
        while (true)
        {
            var together = groups.Where(g => verdicts.GetValueOrDefault(g.Name).Together).ToList();
            plan = await ClusterPlanAsync(datacenter, reader, nodes, list, master, request, reuseReads, ct, only, groups, together);
            // Unreadable plan: nothing proves the group can be emptied at once, it goes node by node (each server re-checks at its turn).
            if (plan is null)
            {
                foreach (var group in together)
                    verdicts[group.Name] = (false, Messages.Zone_PlanUnread);
                break;
            }

            // The RAM does not empty this group at once: it goes node by node and the plan is redone.
            if (plan is not { Verdict: ClusterPlanVerdict.Impossible, BlockedStep: { } number } || plan.Steps.FirstOrDefault(s => s.Number == number) is not { } stuck
                || together.FirstOrDefault(g => g.Nodes.Contains(stuck.Node, StringComparer.Ordinal)) is not { } tight)
                break;
            verdicts[tight.Name] = (false, F(Messages.Zone_Ram, tight.Name));
        }

        return ([.. groups.Select(g => new ClusterZoneDto
        {
            Name = g.Name, Nodes = g.Nodes, Together = verdicts.GetValueOrDefault(g.Name).Together, Reason = verdicts.GetValueOrDefault(g.Name).Reason,
            Detail = verdicts.GetValueOrDefault(g.Name).Together ? null : details.GetValueOrDefault(g.Name)
        })], plan);
    }

    /// <summary>
    ///     Groups of "Zone by zone": the servers to process (online, not skipped), in the chosen order, arranged by CRUSH location read
    ///     in the OSD tree; empty without Ceph or if the tree cannot be read.
    /// </summary>
    private IReadOnlyList<ClusterZoneGroup> ClusterGroups(IReadOnlyList<ClusterUpdateNodeDto> list, string? master, ClusterUpdateRequest request, CephSnapshot ceph)
    {
        if (!ceph.Installed || ceph.OsdTree is not { } tree)
            return [];
        var (arranged, invalid) = ClusterUpdatePlanner.Arrange(list, request.Order);
        List<string> order = [.. (invalid is null ? arranged : list).Where(n => n.Online && ClusterMaintenanceActions.ToDo(request.Action, n)).Select(n => n.Node)];
        var places = CephOsdTreeParser.Parse(tree, "").Hosts.ToDictionary(h => h.Name, h => ClusterZoneRules.Place(h.Site, h.Zone), StringComparer.Ordinal);
        return ClusterZoneRules.Groups(order, places, (int)settings.GetInteger(MaintenanceZoneSettings.MaxNodes), request.Order is { Count: > 0 } ? null : master);
    }

    /// <summary>
    ///     Simulated migration plan (<see cref="ClusterMigrationPlanner" />): the servers to process in the chosen order (invalid order:
    ///     the proposed one; server up to date or already restarted: skipped), on today's RAM, with the reserve and threshold of the datacenter's
    ///     Health. Null if the VMs cannot be read: each maintenance redoes its check at its turn. <paramref name="only" /> (pin and
    ///     restart): only these servers, in this order, are emptied; the others are only targets.
    /// </summary>
    /// <remarks>
    ///     "Zone by zone": <c>groups</c>, all the groups in processing order (the plan order is theirs; null: the previous order);
    ///     <c>together</c>, those whose servers stop together (<see cref="ClusterMigrationPlanner.Plan" />).
    /// </remarks>
    private async Task<ClusterPlanDto?> ClusterPlanAsync(DatacenterRecord datacenter, ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes,
        IReadOnlyList<ClusterUpdateNodeDto> list, string? master, ClusterUpdateRequest request, bool reuseReads, CancellationToken ct,
        IReadOnlyList<string>? only = null, IReadOnlyList<ClusterZoneGroup>? groups = null, IReadOnlyList<ClusterZoneGroup>? together = null)
    {
        var (arranged, invalid) = ClusterUpdatePlanner.Arrange(list, request.Order);
        List<string> order = only is not null
            ? [.. only.Where(node => list.Any(n => n.Node == node && n.Online))]
            : groups is not null ? [.. groups.SelectMany(g => g.Nodes)]
            : (invalid is null ? arranged : list)
                .Where(n => n.Online && ClusterMaintenanceActions.ToDo(request.Action, n)).Select(n => n.Node).ToList();
        try
        {
            var guests = await planReader.ClusterPlanGuestsAsync(datacenter, reuseReads, ct);
            var haNodes = await ClusterFacts.ReadHaMaintenanceNodesAsync(reader, ct);
            var active = maintenances.TitlesIn(datacenter.Id);
            var noKvm = await maintenances.NoKvmNodesAsync(datacenter, ct);
            var options = new ClusterPlanOptions(settings.MaintenanceReserve(datacenter), settings.RamThresholds(datacenter).Warning, request.DeleteSnapshots,
                request.NonMigratable, request.ShutdownVmIds, request.KeepMoved, LocalDisks: request.LocalDisks,
                LocalDiskMigrateMax: settings.GetInteger(MaintenanceSettings.LocalDiskMigrateMaxGb) * MaintenanceLocalDiskRules.Gib,
                MoveOnly: request.Action == ClusterMaintenanceAction.MoveOnly, LocalDiskStorages: request.LocalDiskStorages,
                StoppedStayVmIds: request.StoppedStayVmIds, SnapshotsSeen: request.SnapshotsSeen, DeleteSnapshotVmIds: request.DeleteSnapshotVmIds);
            var plan = ClusterMigrationPlanner.Plan(order, [.. nodes.Select(n => new PlacementNode(n.Name, n.Online, n.MemUsed, n.MemTotal))], guests,
                source => NodeKvmRules.Merge(MaintenancePlanner.UnavailableTargets(source, active, haNodes), noKvm, source), options, master,
                together is { Count: > 0 } ? [.. together.Select(g => g.Nodes)] : null);
            return plan with { ArrivalChoices = ClusterMigrationPlanner.ArrivalChoices(plan, guests, await inventory.GetStoragesAsync(datacenter, ct)) };
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Plan de migration du cluster {Datacenter} illisible : {Error}", datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Another cluster operation in progress (<see cref="ClusterNodeOpsRules.Conflicts" /> excluding maintenance: full shutdown, node addition or
    ///     removal, "All nodes" action): it also refuses the update, the rolling restart and the maintenance of a node, as
    ///     they refuse it. Evacuate, bring back, rebalance (tools): one mass action at a time per cluster (<see cref="MassGestureRules" />).
    ///     "Align names" (bridges removed then recreated as pending): a restart would apply the pending configuration, refused too.
    /// </summary>
    private JobDto? ClusterBusy(string datacenterId) =>
        jobs.GetRecent().FirstOrDefault(j => j.DatacenterId == datacenterId && !j.IsFinished && j.Tool != ToolIds.Maintenance
                                             && (ClusterNodeOpsRules.Conflicts(j.Tool) || MassGestureRules.MovesGuests(j.Tool) || j.Tool == ToolIds.NetworkAlign));

    /// <summary>Refusal due to <see cref="ClusterBusy" />: the named mass action, or the cluster operation in progress.</summary>
    private static string BusyMessage(JobDto other) => MassGestureRules.MovesGuests(other.Tool)
        ? MassGestureRules.Refusal(other)
        : F(Messages.ClusterPower_Busy, other.Title);

    /// <summary>
    ///     Start of the first attempt of the rolling restart started again after failures ("Cluster reboot" jobs of this datacenter); null:
    ///     the last one succeeded, or there is none.
    /// </summary>
    private DateTimeOffset? RebootSince(DatacenterRecord datacenter)
    {
        var title = ClusterTitle(datacenter, ClusterMaintenanceAction.Reboot);
        return ClusterUpdatePlanner.RebootSince(jobs.GetRecent().Where(j => j.DatacenterId == datacenter.Id && j.Tool == ToolIds.Maintenance && j.Title == title)
            .Select(j => (j.StartedAt, j.State, j.IsFinished)));
    }

    /// <summary>
    ///     Before starting: quorum must hold without one server, and Ceph (if present) must withstand the shutdown of one server (all OSDs
    ///     up, all PGs "active+clean", no HEALTH_ERR). Each maintenance redoes its own checks at its turn.
    /// </summary>
    /// <remarks>The OSD tree is read with the Ceph state: the CRUSH locations of the servers are used by "Zone by zone".</remarks>
    private static async Task<(IReadOnlyList<MaintenanceCheckDto> Checks, CephSnapshot Ceph)> ClusterChecksAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes,
        IReadOnlyList<NodeSummary> forQuorum, CancellationToken ct)
    {
        var checks = new List<MaintenanceCheckDto>();
        var (quorumStatus, quorumMessage) = ClusterUpdatePlanner.QuorumCheck(await ClusterFacts.ReadQuorumAsync(reader, forQuorum, ct));
        checks.Add(new MaintenanceCheckDto { Code = "quorum", Label = Messages.Maintenance_Check_Quorum, Status = quorumStatus, Message = quorumMessage });

        var ceph = await CephReader.ReadAsync(reader, nodes, CephParts.OsdTree, ct);
        if (ceph.Installed)
        {
            var (status, message) = MaintenancePlanner.CephPrecheck(CephStatusParser.Health(ceph.Status), CephStatusParser.Checks(ceph.Status),
                CephStatusParser.Pgs(ceph.Status), CephStatusParser.Osds(ceph.Status), nodeGoesDown: true);
            checks.Add(new MaintenanceCheckDto { Code = "ceph", Label = Messages.Maintenance_Check_Ceph, Status = status, Message = message });
        }
        else if (ceph.Error is { } error)
        {
            checks.Add(new MaintenanceCheckDto
            {
                Code = "ceph", Label = Messages.Maintenance_Check_Ceph, Status = MaintenanceCheckStatus.Warning,
                Message = F(Messages.Maintenance_Check_CephUnreadable, error)
            });
        }

        return (checks, ceph);
    }

    /// <summary>Moves run at the same time on each server (evacuate, bring back): the request choice, otherwise the setting, capped.</summary>
    private int ClusterParallelism(MaintenanceRequest request) =>
        Math.Clamp(request.Parallelism > 0 ? request.Parallelism : (int)settings.GetInteger(OperationsSettings.MigrationParallelDefault), 1, MaxParallelism);

    /// <summary>
    ///     Possible actions on a server: those requested, plus what a server preview may impose (bringing back VMs shut down by
    ///     the evacuation, leaving HA maintenance, checking); the same at start and at resume.
    /// </summary>
    private static MaintenanceOperations ClusterOperations(MaintenanceOperations requested) =>
        requested | MaintenancePlanner.Normalize(requested, nodeEmpty: false, pendingReturn: 1, shutDownByEvacuation: 1).Operations;

    /// <summary>
    ///     Subtasks of the job, grouped by server in the order followed: its checks (computed at its turn: already up to date, skipped; otherwise
    ///     the preview of its maintenance redone, refused if blocking), then each of its actions. An action is skipped at its turn if the server is
    ///     or if its maintenance does not plan it; failed checks followed by "continue anyway" lead to the server actions
    ///     (unless they could not read the server: nothing to do). VMs that cannot leave do not make the checks fail:
    ///     they ask the three-choice question.
    /// </summary>
    private List<JobPhase> ClusterPhases(ClusterRun cluster, IReadOnlyList<string> nodes)
    {
        var phases = new List<JobPhase>();
        var operations = ClusterOperations(cluster.Request.Operations);
        // Stopped VMs without a compatible storage: their disk first goes to the chosen shared storage, before the first server, so that
        // the evacuation of each server sees them as ordinary VMs (computed at its turn, on the current state).
        if (cluster.Request.LocalDiskMoves.Count > 0)
            phases.Add(new JobPhase(Messages.Maintenance_LocalDisks_Label, token => moves.LocalDiskMovesAsync(cluster.Datacenter, cluster.User, cluster.Request.LocalDiskMoves,
                cluster.Request.LocalDiskMoveIdentities, token))
            {
                GuestMoves = cluster.Request.LocalDiskMoves.Count
            });

        // "Zone by zone": a group retained as "together" (its servers follow one another in the order) has its own subtasks; any
        // other server, and any job without the option, keeps the previous ones, identically.
        for (var at = 0; at < nodes.Count; at++)
        {
            var node = nodes[at];
            if (cluster.Zones.FirstOrDefault(z => z.Nodes.Count > 1 && z.Nodes.SequenceEqual(nodes.Skip(at).Take(z.Nodes.Count), StringComparer.Ordinal)) is { } zone)
            {
                ZonePhases(cluster, zone, nodes, operations, phases);
                at += zone.Nodes.Count - 1;
                continue;
            }

            var server = new ClusterServer(node, phases.Count) { HasNext = node != nodes[^1] };
            cluster.Servers[node] = server;
            phases.Add(new JobPhase(F(Messages.ClusterUpdate_Phase, node, Messages.Maintenance_Op_Checks), token => PlanClusterServerAsync(cluster, server, token),
                Description: ClusterMaintenanceActions.PlanNode(cluster.Action, node)) { Group = node });
            foreach (var operation in MaintenancePlanner.Order.Where(o => operations.HasFlag(o)))
            {
                var moves = operation is MaintenanceOperations.Evacuate or MaintenanceOperations.Return;
                phases.Add(new JobPhase(F(Messages.ClusterUpdate_Phase, node, MaintenancePlanner.Label(operation)),
                    token => Phase(server.Run ?? throw ApiException.InvalidState(F(Messages.ClusterUpdate_NodeFailed, node)), operation, null).Plan(token),
                    moves ? cluster.Parallelism : 1, MaintenancePlanner.Blocking(operation, operations))
                {
                    Group = node,
                    GuestMoves = moves ? 0 : null,
                    // Failed checks followed by "continue anyway": the server actions are done (its state is the one they read);
                    // the "empty node" guard and the quorum / Ceph one stay in front of the update and the restart.
                    SkipIf = _ => server.Passed || server.Run is not { } run || !run.Operations.HasFlag(operation) || LeftAloneSkips(run, operation)
                });
            }

            // Pin and restart: after the server is back, its cards must carry their new name (otherwise the job stops there).
            if (cluster.NicPins.FirstOrDefault(p => p.Node == node) is { } pins)
                phases.Add(new JobPhase(F(Messages.NicPin_Phase_Verify, node), token => Task.FromResult<IReadOnlyList<JobStep>>([NicPinVerifyStep(cluster, server, pins)]))
                {
                    Group = node, SkipIf = _ => server.Passed || server.Run is null
                });
        }

        return phases;
    }

    /// <summary>
    ///     Subtasks of a "Zone by zone" group, all under the group "zone: n1, n2": the checks of each server; then,
    ///     action by action in the order of a maintenance, that of each server (the same subtasks as for a single server, interleaved);
    ///     except the restart: ONE subtask for the group (<see cref="PlanZoneRebootAsync" />). The next group only starts after
    ///     it and the following actions of each: two groups are never stopped at the same time. "Evacuate" and "Put in maintenance"
    ///     (HA) stay together for each server, as for a single server: HA brings nothing back onto an emptied node while another is being emptied.
    /// </summary>
    private void ZonePhases(ClusterRun cluster, ClusterZoneGroup zone, IReadOnlyList<string> nodes, MaintenanceOperations operations, List<JobPhase> phases)
    {
        var group = F(Messages.Zone_Group, zone.Name, ObjectList.Values(zone.Nodes));
        var servers = new List<ClusterServer>();
        foreach (var node in zone.Nodes)
        {
            var server = new ClusterServer(node, phases.Count) { HasNext = node != nodes[^1], Zone = zone };
            cluster.Servers[node] = server;
            servers.Add(server);
            phases.Add(new JobPhase(F(Messages.ClusterUpdate_Phase, node, Messages.Maintenance_Op_Checks), token => PlanClusterServerAsync(cluster, server, token),
                Description: ClusterMaintenanceActions.PlanNode(cluster.Action, node)) { Group = group });
        }

        // Rounds: one action, done by each server in turn; "Evacuate" takes "Put in maintenance" into its own.
        var rounds = new List<MaintenanceOperations[]>();
        foreach (var operation in MaintenancePlanner.Order.Where(o => operations.HasFlag(o)))
        {
            if (operation == MaintenanceOperations.HaMaintenance && rounds.Count > 0 && rounds[^1][^1] == MaintenanceOperations.Evacuate)
                rounds[^1] = [MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance];
            else
                rounds.Add([operation]);
        }

        foreach (var round in rounds)
        {
            if (round[0] == MaintenanceOperations.Reboot)
            {
                foreach (var server in servers)
                    server.Phases[MaintenanceOperations.Reboot] = phases.Count;
                phases.Add(new JobPhase(F(Messages.Zone_Phase_Reboot, zone.Name), token => PlanZoneRebootAsync(zone, servers, token), 1,
                    MaintenancePlanner.Blocking(MaintenanceOperations.Reboot, operations))
                {
                    Group = group,
                    SkipIf = _ => servers.All(s => s.Passed || s.Run is not { } run || !run.Operations.HasFlag(MaintenanceOperations.Reboot)
                                                   || LeftAloneSkips(run, MaintenanceOperations.Reboot))
                });
                continue;
            }

            foreach (var (server, operation) in servers.SelectMany(s => round.Select(o => (s, o))))
            {
                var moves = operation is MaintenanceOperations.Evacuate or MaintenanceOperations.Return;
                server.Phases[operation] = phases.Count;
                phases.Add(new JobPhase(F(Messages.ClusterUpdate_Phase, server.Node, MaintenancePlanner.Label(operation)),
                    token => Phase(server.Run ?? throw ApiException.InvalidState(F(Messages.ClusterUpdate_NodeFailed, server.Node)), operation, null).Plan(token),
                    moves ? cluster.Parallelism : 1, MaintenancePlanner.Blocking(operation, operations))
                {
                    Group = group,
                    GuestMoves = moves ? 0 : null,
                    SkipIf = _ => server.Passed || server.Run is not { } run || !run.Operations.HasFlag(operation) || LeftAloneSkips(run, operation)
                });
            }
        }
    }

    /// <summary>
    ///     Checks of a server, at its turn: already up to date (or already restarted since the first attempt), skipped; otherwise, under the reservation
    ///     of the datacenter, no other maintenance must be running there, the server is noted as in maintenance (the previous one is released), the
    ///     preview of
    ///     its maintenance is redone (refused if blocking) and its checks become the steps.
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanClusterServerAsync(ClusterRun cluster, ClusterServer server, CancellationToken ct)
    {
        var jobId = await cluster.JobId.Task.WaitAsync(ct);
        var (datacenter, node) = (cluster.Datacenter, server.Node);
        var label = F(Messages.ClusterUpdate_Step_Node, node);
        if (cluster.Action == ClusterMaintenanceAction.Reboot && cluster.Since is not null)
        {
            // Start again after a failure: a server already restarted since the first attempt is skipped (uptime re-read at its turn).
            inventory.Invalidate(datacenter.Id);
            if ((await inventory.GetNodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == node) is { Online: true } current
                && ClusterUpdatePlanner.RebootedSince(current.UptimeSeconds, time.GetUtcNow(), cluster.Since))
            {
                server.Passed = true;
                return [Info(label, F(Messages.ClusterReboot_AlreadyRebooted, node))];
            }
        }

        if (cluster.Action == ClusterMaintenanceAction.Update)
        {
            var updates = (await tools.UpdatesAsync(datacenter.Id, ct)).FirstOrDefault(u => u.Node == node);
            if (updates is { Online: true, Error: null, Packages.Count: 0, RebootRequired: false })
            {
                server.Passed = true;
                return [Info(label, F(Messages.ClusterUpdate_UpToDate, node))];
            }
        }

        if (!maintenances.TryReserve(datacenter.Id))
            throw ApiException.Conflict(F(Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
        try
        {
            if (maintenances.Active(datacenter.Id, node) is { } running && running.Id != jobId)
                throw ApiException.Conflict(F(Messages.Maintenance_AlreadyRunning, node, running.Title));
            // "Zone by zone": all the servers of the group are noted as in maintenance (none receives the VMs of another, none is the
            // entry point); none must be held by another job.
            if (server.Zone is { } zone)
            {
                if (zone.Nodes.Select(n => (Node: n, Job: maintenances.Active(datacenter.Id, n))).FirstOrDefault(p => p.Job is not null && p.Job.Id != jobId) is { Job: { } held } peer)
                    throw ApiException.Conflict(F(Messages.Maintenance_AlreadyRunning, peer.Node, held.Title));
                var ids = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
                foreach (var member in zone.Nodes)
                    ids[member] = await NodeIdsAsync(datacenter, member, CancellationToken.None);
                maintenances.MoveToGroup(datacenter.Id, zone.Nodes, jobId, ids);
            }
            else
                maintenances.MoveTo(datacenter.Id, node, jobId, await NodeIdsAsync(datacenter, node, CancellationToken.None));
            var survey = await SurveyAsync(datacenter, node, cluster.Request, ct, ownJob: true, ownGroup: server.Zone?.Nodes,
                pinning: cluster.NicPins.Any(p => p.Node == node));
            var preview = Preview(datacenter, survey);
            var run = new MaintenanceRun(datacenter, node, cluster.User, cluster.Request, survey.Operations,
                MaintenancePlanner.UpdateMode(cluster.Request.UpdateMode, survey.Modes), survey.Parallelism) 
            {
                HasNextNode = server.HasNext, SurveyCephStop = survey.CephStop, Kept = cluster.Kept
            };
            // Set before a possible refusal: "continue anyway" leads to the server actions, not to a server left at 0 / 0.
            server.Run = run;
            // Ceph as the checks read it, noted before this refusal: otherwise the maintenance believed it "missing" (initial value)
            // and "continue anyway" skipped noout, Ceph in the guard before the shutdown and "Ceph healthy".
            run.SeeCeph(survey.Ceph);
            if (survey.Ceph.Installed)
                run.CephBaseline = MaintenancePlanner.Baseline(CephStatusParser.Checks(survey.Ceph.Status));
            // Only VMs that cannot leave: the checks ask the three-choice question (move anyway, shut down,
            // stop) instead of refusing the server.
            // Backup running on the server: its checks wait for it to end.
            if (preview.Blocked is { } blocked && !MaintenancePlanner.BlockedByStuckGuests(preview.Checks, blocked)
                && !(preview.Checks.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking) is { } first && first.Message == blocked
                     && WaitsForBackup(survey, first)))
                throw ApiException.InvalidState(blocked);
            await EnsureScriptAsync(datacenter, node, run.Operations, run.UpdateMode, false, false, ct);
            logger.LogInformation("Maintenance du cluster {Datacenter} : au tour de {Node} ({Operations})", datacenter.Name, node, run.Operations);
            var steps = ChecksSteps(run, survey);
            // Pin and restart: pinned in the restart subtask, once the server is emptied and the guards passed.
            run.NicPins = cluster.NicPins.FirstOrDefault(p => p.Node == node)?.Pins ?? [];
            // One line in the job log, at the first server processed: "VMs on local disk: migrated" or "… : left and shut down".
            if (cluster.LocalDisksLine is { } line)
            {
                cluster.LocalDisksLine = null;
                steps.Insert(0, Info(Messages.Maintenance_LocalDisks_Label, line));
            }

            return steps;
        }
        finally
        {
            maintenances.Release(datacenter.Id);
        }
    }

    /// <summary>
    ///     Resume of the cluster maintenance stopped before the end (under the reservation, by <see cref="ResumeAsync" />): the successful
    ///     subtasks remain; a server stopped along the way resumes its action, what its done actions had set re-read in its steps
    ///     (noout, HA maintenance, VMs shut down, restart sent).
    /// </summary>
    private async Task<(JobDto Job, ClusterRun Run)> ResumeClusterAsync(DatacenterRecord datacenter, JobDto stored, MaintenanceResumeData data,
        IReadOnlyList<string> servers, AppUser user, CancellationToken ct)
    {
        if (servers.FirstOrDefault(n => ProxmoxValidator.NodeName(n) is not null) is { } invalid)
            throw ApiException.Validation(ProxmoxValidator.NodeName(invalid)!);
        if (maintenances.ActiveIn(datacenter.Id).FirstOrDefault() is { Key: { } node, Value: { } running })
            throw ApiException.Conflict(F(Messages.Maintenance_AlreadyRunning, node, running.Title));
        if (Busy(datacenter.Id) is { } busy)
            throw ApiException.Conflict(busy);

        // Identifier given by the caller, once the reservation is released (as at start).
        var cluster = new ClusterRun(datacenter, user, data.Request, data.Action, data.Since, data.Parallelism)
        {
            NicPins = data.NicPins ?? [], Zones = data.Zones ?? [], Kept = Keep(data.Guests)
        };
        var phases = ClusterPhases(cluster, servers);
        if (JobResume.FirstToRedo(stored) is { } redo && cluster.Servers.Values.FirstOrDefault(s => s.Zone is not null && s.Owns(redo))?.Zone is { } zone)
        {
            // "Zone by zone" group stopped along the way: each of its already checked servers resumes where it was (its actions
            // skipped at their turn never redone, what the others had set re-read in its steps: noout, HA maintenance, VMs shut down,
            // restart already sent); the others redo their checks at their turn.
            foreach (var member in zone.Nodes.Select(n => cluster.Servers[n]).Where(s => s.ChecksPhase < redo))
            {
                // Server skipped at its turn (up to date, or already restarted: its checks only left this line): it stays so, none
                // of its upcoming actions (the group restart included) is taken up again for it.
                if (JobPhases.StepsOf(stored, member.ChecksPhase) is [{ } only] && only.Label == F(Messages.ClusterUpdate_Step_Node, member.Node))
                {
                    member.Passed = true;
                    continue;
                }

                var own = MaintenanceResume.OfPhases(stored, member.Phases.Values.Append(member.ChecksPhase).ToHashSet());
                var operations = ClusterOperations(data.Operations);
                foreach (var (operation, index) in member.Phases)
                {
                    if (JobPhases.PassedAtItsTurn(stored.Phases[index], JobPhases.StepsOf(stored, index)))
                        operations &= ~operation;
                }

                if (!data.Operations.HasFlag(MaintenanceOperations.Return) && MaintenanceResume.ShutDown(own).Count == 0)
                    operations &= ~MaintenanceOperations.Return;
                var run = new MaintenanceRun(datacenter, member.Node, user, data.Request, operations, data.UpdateMode, data.Parallelism)
                {
                    HasNextNode = member.HasNext, Kept = cluster.Kept, ReturnAsked = data.Operations.HasFlag(MaintenanceOperations.Return)
                };
                await RestoreAsync(run, own, ct);
                member.Run = run;
            }

            var ids = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
            foreach (var member in zone.Nodes)
                ids[member] = await NodeIdsAsync(datacenter, member, CancellationToken.None);
            maintenances.MoveToGroup(datacenter.Id, zone.Nodes, stored.Id, ids);
        }
        else if (JobResume.FirstToRedo(stored) is { } first && stored.Phases[first].Group is { } group && cluster.Servers.GetValueOrDefault(group) is { } server
            && first != server.ChecksPhase)
        {
            // Actions of this server skipped at their turn: never redone; bringing back VMs that the request keeps moved: only if it shut some down.
            var own = MaintenanceResume.OfServer(stored, group);
            var operations = ClusterOperations(data.Operations);
            var gestures = MaintenancePlanner.Order.Where(o => operations.HasFlag(o)).ToList();
            foreach (var passed in own.Phases.Where(p => p.Index > server.ChecksPhase && p.Index - server.ChecksPhase - 1 < gestures.Count
                         && JobPhases.PassedAtItsTurn(p, JobPhases.StepsOf(own, p.Index))))
                operations &= ~gestures[passed.Index - server.ChecksPhase - 1];
            if (!data.Operations.HasFlag(MaintenanceOperations.Return) && MaintenanceResume.ShutDown(own).Count == 0)
                operations &= ~MaintenanceOperations.Return;
            var run = new MaintenanceRun(datacenter, group, user, data.Request, operations, data.UpdateMode, data.Parallelism)
            {
                HasNextNode = server.HasNext, Kept = cluster.Kept, ReturnAsked = data.Operations.HasFlag(MaintenanceOperations.Return),
                NicPins = cluster.NicPins.FirstOrDefault(p => p.Node == group)?.Pins ?? []
            };
            await RestoreAsync(run, own, ct);
            server.Run = run;
            maintenances.MoveTo(datacenter.Id, group, stored.Id, await NodeIdsAsync(datacenter, group, CancellationToken.None));
        }

        // Labels rebuilt on a separate ClusterRun: ClusterPhases arranges its servers in its own, that of the job does not change.
        var job = await jobs.ResumePhasesAsync(stored, datacenter, user, phases, rebuild: () => ClusterPhases(
            new ClusterRun(datacenter, user, data.Request, data.Action, data.Since, data.Parallelism) { NicPins = data.NicPins ?? [], Zones = data.Zones ?? [] }, servers));
        maintenances.RegisterCluster(datacenter.Id, job.Id);
        logger.LogInformation("Maintenance du cluster {Datacenter} reprise par {User} (lancée par {Requester})", datacenter.Name, user.Email, stored.RequestedBy);
        return (job, cluster);
    }

    /// <summary>
    ///     Pin and restart, in the restart subtask (empty node, quorum / Ceph guards passed), just before the restart:
    ///     pinning card by card (the script first backs up what it touches), then the check before restart of each card (detail
    ///     in the log). A failure, or an interrupted job: rollback re-read, node never restarted; the subtask stops there without failure
    ///     so that the VMs come back, then the job stops with the reason (<see cref="NicPinVerifyStep" />). Failed rollback:
    ///     the step fails (files left modified and backup named by the script) and the job is stopped right away, without "Continue".
    /// </summary>
    private IEnumerable<JobStep> NicPinSteps(MaintenanceRun run)
    {
        if (run.NicPins.Count == 0)
            yield break;
        yield return new JobStep(F(Messages.NicPin_Phase_Pin, run.Node), async (context, token) =>
        {
            var done = new List<(string From, string To)>();
            try
            {
                await PinAndVerifyAsync(run, done, context, token);
                return null;
            }
            catch (Exception ex)
            {
                try
                {
                    await UndoNicPinsAsync(run, done, context);
                }
                catch
                {
                    await jobs.CancelAsync(context.JobId, run.User);
                    throw;
                }

                if (ex is OperationCanceledException)
                    throw;
                run.NicPinStopped = ex.Message;
                throw new JobStepSkippedException(F(Messages.NicPin_NotRebooted, run.Node, ex.Message));
            }
        }) { Guard = true };
    }

    /// <summary>Tool present, bridges re-read, each card pinned (armed, audited), then the check before restart of each one.</summary>
    private async Task PinAndVerifyAsync(MaintenanceRun run, List<(string From, string To)> done, JobStepContext context, CancellationToken ct)
    {
        var (datacenter, node) = (run.Datacenter, run.Node);
        var check = await ssh.RunAsync(datacenter, node, NodeSshCommand.NicPinCheck, run.User, _ => Task.CompletedTask, ct);
        if (check.Error is { } checkError)
            throw ApiException.InvalidState(checkError);
        var (tool, _, stale) = NicPinningRules.Check(check.Output.Split('\n'));
        if (!tool)
            throw ApiException.InvalidState(F(Messages.NicPin_NoTool, node));
        // Re-read at pinning time (the proposal may be old): pending network changes would be applied at restart.
        var envelope = await clients.CreateReader(datacenter).GetEnvelopeAsync($"nodes/{Uri.EscapeDataString(node)}/network", ct);
        if (NetworkAlignmentService.HasPendingChanges(envelope))
            throw ApiException.InvalidState(Messages.NetworkAlign_Excluded_Pending);
        var network = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var data) ? data : default;
        foreach (var pin in run.NicPins)
        {
            var (from, to) = (pin.Split(':')[0], pin.Split(':')[^1]);
            var argument = NodeSshRules.NicPinArgument(from, to) ?? throw ApiException.Validation(F(Messages.NicPin_Failed, from, to, node, pin));
            run.NicPinHolders[pin] = NicPinningRules.Holders(network, from);
            if (NicPinningRules.StaleNote(stale, to) is { } note)
                await context.AppendOutputAsync([note]);
            var result = await ssh.RunAsync(datacenter, node, NodeSshCommand.NicPin, run.User, context.AppendOutputAsync, ct, argument,
                auditDetails: NicPinningRules.Command(from, to));
            // Backup made ("backup="): it is put back on failure, even if the tool failed afterwards.
            if (result.Error is null || result.Output.Contains("backup=", StringComparison.Ordinal))
                done.Add((from, to));
            if (result.Error is { } error)
                throw ApiException.InvalidState(F(Messages.NicPin_Failed, from, to, node, error));
            await context.ReportAsync(F(Messages.NicPin_Pinned, from, to));
        }

        // Check before restart, card by card: what is verified goes to the log; the slightest discrepancy cancels the whole pinning of the node.
        foreach (var (from, to) in done)
        {
            var result = await ssh.RunAsync(datacenter, node, NodeSshCommand.NicPinVerify, run.User, _ => Task.CompletedTask, ct, $"{from}:{to}");
            if (result.Error is { } error)
                throw ApiException.InvalidState(F(Messages.NicPinVerify_Failed, from, to, error));
            var verdict = NicPinningRules.Verify(result.Output.Split('\n'), from, to);
            await context.AppendOutputAsync([.. verdict.Checked.Select(c => $"{from} → {to} : {c}")]);
            if (verdict.Problem is { } problem)
                throw ApiException.InvalidState(F(Messages.NicPinVerify_Failed, from, to, problem));
        }

        await context.ReportAsync(F(Messages.NicPinVerify_Ok, node));
    }

    /// <summary>
    ///     Rollback of the pinned cards (last first): backup put back and .link removed, re-read by the script, then no more
    ///     target name pinned. Never interrupted by the job; a failure stops the job (node not restarted, to be reviewed by hand).
    /// </summary>
    private async Task UndoNicPinsAsync(MaintenanceRun run, List<(string From, string To)> done, JobStepContext context)
    {
        if (done.Count == 0)
            return;
        var (datacenter, node) = (run.Datacenter, run.Node);
        foreach (var (from, to) in Enumerable.Reverse(done))
        {
            var result = await ssh.RunAsync(datacenter, node, NodeSshCommand.NicPinUndo, run.User, context.AppendOutputAsync, CancellationToken.None,
                $"{from}:{to}", auditDetails: F(Messages.NicPin_Undone, from, to));
            if (result.Error is { } error)
                throw ApiException.InvalidState(F(Messages.NicPin_UndoFailed, from, to, node, error));
            await context.AppendOutputAsync([NicPinningRules.UndoMessage(result.Output, from, to)]);
        }

        // A stale earlier pinning (e.g. installer) is put back as is: only a name we would have left matters.
        var check = await ssh.RunAsync(datacenter, node, NodeSshCommand.NicPinCheck, run.User, _ => Task.CompletedTask, CancellationToken.None);
        var still = check.Error is null ? NicPinningRules.StillPinned(check.Output.Split('\n'), done.Select(d => d.To)) : [];
        if (check.Error is not null || still.Count > 0)
            throw ApiException.InvalidState(F(Messages.NicPin_UndoFailed, done[0].From, done[0].To, node,
                check.Error ?? F(Messages.NicPin_StillPinned, ObjectList.Block(still))));
    }

    /// <summary>
    ///     After the server is back (restart subtask, before the VMs return): each card carries its new name and is active, the
    ///     bridges and bonds that referred to it are active, refer to it under this name and keep their address; each VLAN and SDN bridge
    ///     noted before the pinning is active under the new name, in its bridge ("nic-pin-verify" re-read). Otherwise the job is stopped (node in
    ///     maintenance, VMs left elsewhere), never a "Continue" that would bring them back onto a cut VNet.
    /// </summary>
    private IEnumerable<JobStep> NicPinBackSteps(MaintenanceRun run)
    {
        if (run.NicPins.Count == 0)
            yield break;
        yield return new JobStep(F(Messages.NicPin_Phase_Verify, run.Node), async (context, token) =>
        {
            var network = await clients.CreateReader(run.Datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(run.Node)}/network", ct: token);
            foreach (var pin in run.NicPins)
            {
                var (from, to) = (pin.Split(':')[0], pin.Split(':')[^1]);
                var problem = NicPinningRules.AfterReboot(network, from, to, run.NicPinHolders.GetValueOrDefault(pin) ?? []);
                if (problem is null)
                {
                    var result = await ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.NicPinVerify, run.User, _ => Task.CompletedTask, token, $"{from}:{to}");
                    var verdict = result.Error is { } error ? new NicPinVerdict([], error) : NicPinningRules.LinksBack(result.Output.Split('\n'));
                    await context.AppendOutputAsync([.. verdict.Checked.Select(c => $"{from} → {to} : {c}")]);
                    problem = verdict.Problem;
                }

                if (problem is not null)
                {
                    await jobs.CancelAsync(context.JobId, run.User);
                    throw ApiException.InvalidState(F(Messages.NicPin_NotBack, from, to, run.Node, problem));
                }

                await context.ReportAsync(F(Messages.NicPin_Verified, from, to));
            }

            return null;
        }) { Guard = true };
    }

    /// <summary>
    ///     End of the server, after the VMs return: pinning cancelled before the restart, the job stops with the reason (nothing on the next
    ///     server); otherwise its re-read network must carry each card under its new name, and no longer under the old one.
    /// </summary>
    private JobStep NicPinVerifyStep(ClusterRun cluster, ClusterServer server, NicPinNode pins) => new(F(Messages.NicPin_Phase_Verify, pins.Node), async (context, token) =>
    {
        if (server.Run?.NicPinStopped is { } stopped)
            throw ApiException.InvalidState(F(Messages.NicPin_NotRebooted, pins.Node, stopped));
        var network = await clients.CreateReader(cluster.Datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(pins.Node)}/network", ct: token);
        foreach (var pin in pins.Pins)
        {
            var (from, to) = (pin.Split(':')[0], pin.Split(':')[^1]);
            if (!NicPinningRules.Renamed(network, from, to))
                throw ApiException.InvalidState(F(Messages.NicPin_NotRenamed, from, to, pins.Node));
            await context.ReportAsync(F(Messages.NicPin_Verified, from, to));
        }

        return null;
    });

    /// <summary>Shared state of the subtasks of a cluster maintenance: its request, its job (known once started), each server.</summary>
    private sealed class ClusterRun(DatacenterRecord datacenter, AppUser user, MaintenanceRequest request, ClusterMaintenanceAction action, DateTimeOffset? since,
        int parallelism)
    {
        public DatacenterRecord Datacenter { get; } = datacenter;
        public AppUser User { get; } = user;
        public MaintenanceRequest Request { get; } = request;

        /// <summary>"VMs on local disk" line to write to the job log (at the first server processed), null once written.</summary>
        public string? LocalDisksLine { get; set; }
        public ClusterMaintenanceAction Action { get; } = action;
        public DateTimeOffset? Since { get; } = since;
        public int Parallelism { get; } = parallelism;

        /// <summary>
        ///     Job identifier, given once its start is finished and the datacenter reservation released (the checks of the first
        ///     server wait for it, then take the reservation again).
        /// </summary>
        public TaskCompletionSource<string> JobId { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Dictionary<string, ClusterServer> Servers { get; } = new(StringComparer.Ordinal);

        /// <summary>Machines of the datacenter at launch, kept with the job; null: job launched before.</summary>
        public KeptGuests? Kept { get; init; }

        /// <summary>"Pin and restart": cards to pin on each server; empty: ordinary maintenance.</summary>
        public IReadOnlyList<NicPinNode> NicPins { get; init; } = [];

        /// <summary>"Zone by zone": groups of servers restarted together; empty: one server at a time.</summary>
        public IReadOnlyList<ClusterZoneGroup> Zones { get; init; } = [];
    }

    /// <summary>A server of the cluster maintenance: its first subtask (checks), skipped or not, its maintenance once checked.</summary>
    private sealed class ClusterServer(string node, int checksPhase)
    {
        public string Node { get; } = node;
        public int ChecksPhase { get; } = checksPhase;
        public bool Passed { get; set; }

        /// <summary>Another server follows this one in the maintenance: "Leave this node alone, go to the next one" makes sense.</summary>
        public bool HasNext { get; init; }
        public MaintenanceRun? Run { get; set; }

        /// <summary>"Zone by zone": the group it restarts with; null: alone.</summary>
        public ClusterZoneGroup? Zone { get; init; }

        /// <summary>Server of a group: the subtask of each of its actions (its subtasks do not follow one another; the restart is that of the group).</summary>
        public Dictionary<MaintenanceOperations, int> Phases { get; } = [];

        /// <summary>This subtask is one of its own (checks, action, or restart of its group).</summary>
        public bool Owns(int phase) => phase == ChecksPhase || Phases.ContainsValue(phase);
    }
}
