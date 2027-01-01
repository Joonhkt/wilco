using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Preview of a maintenance: cluster readings, checks, VMs to shut down, receiving nodes and update modes.</summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Ceph operation running on the datacenter (action on an OSD, Configure Ceph): a maintenance sets noout and restarts a node,
    ///     so it waits for its end (only one Ceph operation at a time, <see cref="CephSetupRules.TouchesCeph" />). Null: nothing running.
    /// </summary>
    private string? CephBusy(string datacenterId) =>
        CephSetupRules.RunningCephJob(jobs.GetRecent().Where(j => j.Tool != ToolIds.Maintenance), datacenterId) is { } running
            ? F(Messages.Ceph_Busy, running.Title)
            : null;

    /// <summary>
    ///     Single "cluster busy" guard of a maintenance (launch, preview, resume of a node or of the cluster): bulk action or cluster
    ///     operation (<see cref="ClusterBusy" />), then Ceph operation (<see cref="CephBusy" />). Null: free.
    /// </summary>
    private string? Busy(string datacenterId) => (ClusterBusy(datacenterId) is { } other ? BusyMessage(other) : null) ?? CephBusy(datacenterId);

    private void Validate(string node, MaintenanceRequest request)
    {
        if (ProxmoxValidator.NodeName(node) is { } invalidNode)
            throw ApiException.Validation(invalidNode);
        if (MaintenanceValidator.Request(request, MaxParallelism) is { } invalid)
            throw ApiException.Validation(invalid);
    }

    private int LocalDiskMaxParallelism => (int)Math.Clamp(settings.GetInteger(MaintenanceSettings.LocalDiskParallelism), 1, MaintenanceValidator.MaxLocalDiskParallelism);

    /// <summary>Local disk migrations at the same time at the start: the person's choice, otherwise the value from Settings (at most this maximum).</summary>
    private int LocalDiskParallelism(MaintenanceRequest request) =>
        Math.Clamp(request.LocalDiskParallelism > 0 ? request.LocalDiskParallelism : LocalDiskMaxParallelism, 1, LocalDiskMaxParallelism);

    private int MaxParallelism => (int)Math.Max(1, settings.GetInteger(OperationsSettings.MigrationParallelMax));

    /// <summary>Everything the preview and the job checks read on the cluster, in one go.</summary>
    private async Task<MaintenanceSurvey> SurveyAsync(DatacenterRecord datacenter, string node, MaintenanceRequest request, CancellationToken ct,
        bool reuseReads = false, bool firmware = false, bool ownJob = false, NodeMaintenanceLimit? limit = null, IReadOnlyCollection<string>? ownGroup = null,
        bool pinning = false)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var target = nodes.FirstOrDefault(n => n.Name == node)
                     ?? throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var onNode = all.Where(g => g.Node == node && !g.IsTemplate).OrderBy(g => g.VmId).ToList();
        var reader = clients.CreateReader(datacenter);

        // Member node: the reasons never name a node outside its groups (checks, test, MCP).
        var evacuation = MaintenanceProjection.Evacuation(
            target.Online ? await tools.PreviewEvacuationAsync(datacenter.Id, node, request.ExcludedNodes, reuseReads, ct, request.MoveAnywayVmIds) : null, limit);
        var returning = await tools.PreviewReturnAsync(datacenter.Id, node, request.ReturnAnywayVmIds, ct);
        var pending = (await evacuations.PendingAsync(datacenter.Id, node, ct)).ToDictionary(p => p.VmId);
        // What "Bring back" will do with the evacuated disks of each VM (plan shown before launching).
        var returnDisks = new Dictionary<int, IReadOnlyList<EvacuatedDiskPlan>>();
        foreach (var record in pending.Values.Where(r => r.Disks.Count > 0 && returning.Items.Any(i => i.VmId == r.VmId)))
            returnDisks[record.VmId] = await moves.ReturnDisksAsync(datacenter, node, record, ct);
        var quorum = await ClusterFacts.ReadQuorumAsync(reader, maintenances.ForQuorum(datacenter.Id, nodes, node), ct);
        var ceph = await CephReader.ReadAsync(reader, nodes, CephParts.Flags, ct);
        var (backups, staleLocks) = await RunningTasksAsync(datacenter, reader, node, onNode, ct);
        var (planned, touching) = await PlannedBackupsAsync(datacenter, onNode, node, ct);
        // Token rights read at the plan: a missing Sys.PowerMgmt is no longer discovered at restart, with the node already emptied.
        IReadOnlyDictionary<string, IReadOnlySet<string>>? rights = null;
        string? rightsError = null;
        try
        {
            rights = await TokenPrivileges.ReadManyAsync(reader, MaintenanceFrictionRules.RightsPaths(node), ct);
        }
        catch (ApiException ex)
        {
            rightsError = ex.Message;
        }

        var updates = target.Online ? (await tools.UpdatesAsync(datacenter.Id, ct)).FirstOrDefault(u => u.Node == node) : null;
        var modes = await UpdateModesAsync(datacenter, target.Online, ct);
        // HA maintenance read once: the nodes that receive nothing, and the state of the node itself ("Put in maintenance").
        var haNodes = await ClusterFacts.ReadHaMaintenanceNodesAsync(reader, ct);
        // Nodes excluded from the plan by the person: they receive nothing, like a node in maintenance.
        // Nodes that no longer virtualize: never targets, and reported in the checks.
        var noKvm = await maintenances.NoKvmNodesAsync(datacenter, ct);
        var unavailable = MaintenancePlanner.WithExcluded(
            NodeKvmRules.Merge(MaintenancePlanner.UnavailableTargets(node, maintenances.TitlesIn(datacenter.Id), haNodes), noKvm, node), request.ExcludedNodes, node);
        var nodeEmpty = onNode.All(g => g.IsStopped);
        // VMs left off by a maintenance of this node (interrupted before its return): "Bring back" starts them again, the plan says so.
        var alreadyShutDown = MaintenancePlanner.AlreadyShutDown((await shutdowns.PendingAsync(datacenter.Id, node, ct)).Select(r => (r.VmId, r.Name)),
            all.Where(g => !g.IsRunning).Select(g => g.VmId).ToHashSet());
        // VMs that the evacuation will shut down: "Bring back" is enforced to start them again.
        var shutDown = evacuation?.Items.Count(i => GuestStatuses.IsRunning(i.Status) && !Leaves(i, request) && !KeptRunning(i, request)
                                                    && (ChosenToStop(i, request) || request.NonMigratable == MaintenanceNonMigratable.Shutdown)) ?? 0;
        // "Update only": the update alone, in place; no evacuation, no restart, no HA maintenance.
        var (operations, adjustments) = request.UpdateInPlace
            ? (MaintenanceOperations.Update | (request.Operations & MaintenanceOperations.BackupHost), (IReadOnlyList<string>)[Messages.Maintenance_InPlace_Adjust])
            : MaintenancePlanner.Normalize(request.Operations, nodeEmpty, returning.Items.Count, shutDown, alreadyShutDown.Count);
        // "Back up the host": removed if the setting is off; its verdict read only when it is in the plan (the step reads it again itself in the job).
        operations = MaintenanceHostBackupRules.Effective(operations, hostBackups.Enabled);
        var hostBackup = operations.HasFlag(MaintenanceOperations.BackupHost) && !ownJob
            ? await hostBackups.VerdictAsync(datacenter.Id, node, updates is { Online: true, Error: null } ? updates.Packages.Count : null, ct)
            : null;
        var parallelism = Math.Clamp(request.Parallelism > 0 ? request.Parallelism : (int)settings.GetInteger(OperationsSettings.MigrationParallelDefault), 1,
            MaxParallelism);
        // "Ceph: safe to stop": asked to Ceph when the node is going to restart or shut down; the wizard preview keeps the answer for a while.
        var stops = target.Online && ceph.Installed && (operations & (MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0;
        // Network change waiting on the node: applied by its restart. "Pin and restart" (<paramref name="pinning" />) prepares one itself.
        var networkRead = target.Online && !pinning && (operations.HasFlag(MaintenanceOperations.Shutdown)
                                                        || (operations.HasFlag(MaintenanceOperations.Reboot) && request.Reboot != MaintenanceRebootMode.Never));
        return new MaintenanceSurvey(datacenter, target, nodes, onNode, evacuation, returning, pending, quorum, ceph, backups, updates, modes, operations,
            adjustments, request, parallelism, maintenances.TitlesIn(datacenter.Id), unavailable, all, haNodes.Contains(node))
        {
            SshReady = await ssh.IsReadyAsync(ct),
            PackagesBlocked = modes.First(m => m.Mode == MaintenanceUpdateMode.Ssh) is { Available: false } noKey ? noKey.Description
                : await ssh.OldScriptAsync(datacenter, node, NodeSshCommand.UpgradeOnly, ct),
            NoKvm = noKvm,
            HostBackup = hostBackup,
            CephStop = stops ? await CephStopAsync(datacenter, [node], ct, reuse: reuseReads) : null,
            InOwnJob = ownJob,
            OwnGroup = ownGroup,
            AlreadyShutDown = alreadyShutDown,
            HaShutdownPolicy = await ClusterFacts.ReadHaShutdownPolicyAsync(reader, ct),
            PlannedBackups = planned,
            BackupJobs = touching,
            ReturnDisks = returnDisks,
            Firmware = firmware,
            StaleLocks = staleLocks,
            Rights = rights,
            RightsError = rightsError,
            PendingNetwork = networkRead ? await PendingNetwork.RefusalAsync(reader, node, ct) : null,
            // Hardware console entered on the node page: the only recourse if it does not come back from the restart or the shutdown.
            ConsoleSet = await consoles.GetAsync(datacenter.Id, node, ct) is not null,
            WindowsUpdating = await WindowsUpdatingAsync(datacenter, onNode, ct),
            // noout set: wilco's only if an unfinished maintenance of this node left it (otherwise "left as is", never removed).
            NooutLeftByUs = NooutSet(ceph) && await NooutLeftByAsync(datacenter, node, ct) is not null,
            Limit = limit
        };
    }

    /// <summary>
    ///     Running VM held back that the pass will try to migrate, reserve ignored, the question asked if the reserve refuses it
    ///     (<see cref="MaintenanceStuckRules.Tried" />): never when the node shuts down or when all the non-migratable ones are shut down.
    /// </summary>
    private static bool TriedOff(MaintenanceSurvey survey, ToolItemDto item, bool goesDown) =>
        survey.Request.NonMigratable != MaintenanceNonMigratable.Shutdown && !goesDown && MaintenanceStuckRules.Tried(true, NoRoomBlocker(survey, item), item.ForceTarget);

    /// <summary>
    ///     The same VM when the node shuts down or restarts (<see cref="MaintenanceStuckRules.Asked" />): the choice asked before launching, the
    ///     same rule for the diagram, the table, the map and the line of the checks ("Offer the choice").
    /// </summary>
    private static bool AskedOff(MaintenanceSurvey survey, ToolItemDto item, bool goesDown) =>
        survey.Request.NonMigratable != MaintenanceNonMigratable.Shutdown && MaintenanceStuckRules.Asked(goesDown, true, NoRoomBlocker(survey, item), item.ForceTarget);

    /// <summary>
    ///     VMs of the node that HA maintenance will move (<see cref="MaintenancePlanner.HaMoves" />, the rule of the "moved by HA" table):
    ///     never shut down by the evacuation, never counted as non-migratable.
    /// </summary>
    private static HashSet<int> HaTaken(MaintenanceSurvey survey)
    {
        var items = survey.Evacuation?.Items ?? [];
        return survey.OnNode.Where(g => items.FirstOrDefault(i => i.VmId == g.VmId) is var item
                                        && MaintenancePlanner.HaMoves(g.HaState, item is not null && Leaves(item, survey.Request), survey.Operations,
                                            survey.HaMaintenanceAlready, blocked: HaBlocked(item, survey.Request)))
            .Select(g => g.VmId).ToHashSet();
    }

    private static MaintenanceBlocker NoRoomBlocker(MaintenanceSurvey survey, ToolItemDto item) =>
        MaintenanceBlockerRules.Classify(false, item.LocalResources, item.LocalCds, survey.Request.EjectCdVmIds.Contains(item.VmId), item.Snapshots,
            DeletesSnapshots(item, survey.Request), item.Locked, item.ForceTarget is not null);

    private MaintenancePreviewDto Preview(DatacenterRecord datacenter, MaintenanceSurvey survey)
    {
        var goesDown = MaintenancePlanner.NodeGoesDown(survey.Operations, survey.Request.UpdateInPlace && !survey.Firmware);
        var checks = Checks(survey);
        var mode = MaintenancePlanner.UpdateMode(survey.Request.UpdateMode, survey.Modes);
        var items = survey.Evacuation?.Items ?? [];
        var haTaken = HaTaken(survey);
        var guestsOnNode = survey.OnNode.Select(g =>
        {
            var item = items.FirstOrDefault(i => i.VmId == g.VmId);
            var leaves = item is not null && Leaves(item, survey.Request);
            var stays = item is not null && RunningStays(item, survey.Request);
            return new MaintenanceGuestDto
            {
                VmId = g.VmId, Name = g.Name, Type = g.Type, Status = g.Status, Ha = g.HaState is not null, Migratable = leaves,
                // Snapshot on a local disk: no migration possible, not even by HA.
                HaMoved = MaintenancePlanner.HaMoves(g.HaState, leaves, survey.Operations, survey.HaMaintenanceAlready, blocked: HaBlocked(item, survey.Request)),
                Target = leaves ? item!.Argument : null, Snapshots = item?.Snapshots ?? [], DeleteSnapshots = leaves && !item!.Applicable, MemTotal = g.MemTotal,
                StayChosen = stays, ForceTarget = g.IsRunning && !leaves && !stays ? item?.ForceTarget : null, MoveAnyway = g.IsRunning && leaves && survey.Request.MoveAnywayVmIds.Contains(g.VmId),
                ShutdownChosen = g.IsRunning && !stays && (survey.Request.ShutdownVmIds.Contains(g.VmId) || (item is not null && ChosenToStop(item, survey.Request))),
                Reason = leaves && !item!.Applicable
                    ? F(Messages.Maintenance_Snapshots_Deleted, ObjectList.Block(item.Snapshots))
                    // A VM that does not leave always has its reason (apart from the person's choice: they know it).
                    : item is not null && !leaves && !StoppedStays(item, survey.Request) && !RunningStays(item, survey.Request) && !survey.Request.ShutdownVmIds.Contains(g.VmId)
                        ? StuckReason(item, survey.Request, survey.Limit is not null)
                    : item?.Reason,
                // Why it stays and what will happen to it: the classified reason, its detail, local disks and CD.
                Blocker = item is null || !g.IsRunning ? MaintenanceBlocker.None
                    : MaintenanceBlockerRules.Classify(leaves, item.LocalResources, item.LocalCds, survey.Request.EjectCdVmIds.Contains(g.VmId), item.Snapshots,
                        leaves && DeletesSnapshots(item, survey.Request), item.Locked, item.ForceTarget is not null),
                BlockerDetail = item is null || leaves ? null
                    : item.LocalResources.Count > 0 ? MaintenancePlanner.LocalResourceLabels(item.LocalResources)
                    : CdBlocks(item, survey.Request) ? string.Join(", ", item.LocalCds)
                    : item.Snapshots.Count > 0 ? string.Join(", ", item.Snapshots)
                    : StuckReason(item, survey.Request, survey.Limit is not null),
                LocalDiskBytes = item?.LocalDiskBytes ?? 0, LocalStorages = item?.LocalStorages ?? [], LocalCds = item?.LocalCds ?? [],
                EjectCd = item is { LocalCds.Count: > 0 } && survey.Request.EjectCdVmIds.Contains(g.VmId),
                // The same rule as the "will be tried" line of the checks: the diagram, the table and the map say "tried", never "stays".
                Tried = item is not null && g.IsRunning && !leaves && !ChosenToStop(item, survey.Request) && !KeptRunning(item, survey.Request)
                        && !survey.AlreadyShutDown.ContainsKey(item.VmId) && TriedOff(survey, item, goesDown),
                ChoiceAsked = item is not null && g.IsRunning && !leaves && !ChosenToStop(item, survey.Request) && !KeptRunning(item, survey.Request)
                              && !survey.AlreadyShutDown.ContainsKey(item.VmId) && AskedOff(survey, item, goesDown),
                // Outside HA, no room in the plan, "shut them down": tried in its turn, shut down only if there is no room (the rule of the job step).
                NoRoom = item is { NoRoom: true } && g.IsRunning && !leaves,
                RetriedAtTurn = item is not null && !haTaken.Contains(item.VmId) && !survey.AlreadyShutDown.ContainsKey(item.VmId) && IsRetried(item, survey.Request, haTaken)
            };
        }).ToList();
        // A VM that HA maintenance moves is no longer there when the evacuation shuts down those that remain.
        var toShutdown = survey.Request.NonMigratable == MaintenanceNonMigratable.Shutdown
            ? guestsOnNode.Count(g => !g.Migratable && !g.HaMoved && !g.RetriedAtTurn && GuestStatuses.IsRunning(g.Status) && !items.Any(i => i.VmId == g.VmId && KeptRunning(i, survey.Request)))
            : guestsOnNode.Count(g => g.ShutdownChosen && !g.HaMoved);
        var noout = NooutSet(survey.Ceph);
        var facts = new MaintenanceFacts(CephAnnounced(survey.Ceph), noout, guestsOnNode.Any(g => g.Ha), guestsOnNode.Count(g => g.Migratable), toShutdown,
            survey.Returning.Items.Count(i => !survey.Request.ReturnStayVmIds.Contains(i.VmId)), mode, survey.Request.Reboot, survey.Updates?.RebootRequired ?? false, survey.Updates?.KernelUpdatePending ?? false,
            survey.Parallelism, survey.HaMaintenanceAlready, survey.SshReady, guestsOnNode.Count(g => g.HaMoved), noout && survey.NooutLeftByUs,
            survey.Request.UpdateInPlace && !survey.Firmware, [.. guestsOnNode.Where(g => g is { EjectCd: true, Migratable: true }).Select(g => g.Name)],
            survey.HostBackup, survey.AlreadyShutDown.Count, (int)settings.GetInteger(MaintenanceSettings.AskCeilingPercent), guestsOnNode.Count(g => g.RetriedAtTurn),
            survey.NoKvm.Contains(survey.Node.Name),
            [.. guestsOnNode.Where(g => g is { Type: GuestType.Lxc, Migratable: true } && GuestStatuses.IsRunning(g.Status)).Select(g => g.Name)], survey.Request.Packages);
        var busy = Busy(datacenter.Id);
        var blocked = busy
                      ?? (survey.Request.Packages.Count > 0 ? survey.PackagesBlocked : null)
                      // Node up to date, with update as the goal: nothing to do, the node is not emptied for nothing.
                      // "Node already empty" on a node that holds VMs: "not empty" is said first.
                      ?? MaintenanceFrictionRules.NotEmptyFirst(survey.Node.Name, survey.Request.Operations, survey.Request.UpdateInPlace,
                          survey.OnNode.Count(g => g.IsRunning),
                          MaintenancePlanner.NothingToUpdate(survey.Node.Name, survey.Operations, survey.Request.Reboot, survey.Updates, survey.Firmware))
                      // Evacuate alone on an empty node: "Nothing to evacuate", button greyed out.
                      ?? MaintenancePlanner.NothingToEvacuate(survey.Node.Name, survey.Operations, guestsOnNode.Count, MaintenancePlanner.GuestsLeaving(guestsOnNode))
                      // "Bring back" with no VM to bring back or start again: "Nothing to bring back", buttons greyed out.
                      ?? MaintenancePlanner.NothingToReturn(survey.Node.Name, survey.Request.Operations, survey.Operations, survey.HaMaintenanceAlready)
                      ?? checks.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking)?.Message;
        return new MaintenancePreviewDto
        {
            ArrivalChoices = survey.Evacuation?.ArrivalChoices ?? [],
            HostBackupEnabled = hostBackups.Enabled,
            HostBackup = survey.HostBackup,
            Datacenter = datacenter.ToRef(),
            Node = survey.Node.Name,
            NodeOnline = survey.Node.Online,
            NodeNoKvm = survey.NoKvm.Contains(survey.Node.Name),
            Operations = survey.Operations,
            Adjustments = survey.Adjustments,
            Checks = checks,
            StaleLocks = survey.StaleLocks,
            // Full shutdown, adding or removing a node, All nodes: they refuse a maintenance, it refuses them too (before Ceph: the shutdown counts there).
            Blocked = blocked,
            BackupJobs = survey.BackupJobs,
            // Temporary refusal: the wizard reads itself again alone, "Run" turns on as soon as the backup ends.
            RecheckSeconds = MaintenanceFrictionRules.RecheckSeconds(blocked, checks, busy is not null, (int)settings.GetInteger(MaintenanceSettings.WizardRecheckSeconds)),
            Guests = guestsOnNode,
            PendingReturn = survey.Returning.Items.Select(i => new MaintenanceReturnDto
            {
                VmId = i.VmId, Name = i.Name, Node = i.Node,
                EvacuatedAt = survey.Pending.TryGetValue(i.VmId, out var record) ? record.CreatedAt : default,
                EvacuatedBy = survey.Pending.TryGetValue(i.VmId, out var by) ? by.CreatedBy : "",
                Disks = survey.ReturnDisks.GetValueOrDefault(i.VmId) ?? [],
                Stays = survey.Request.ReturnStayVmIds.Contains(i.VmId), Running = GuestStatuses.IsRunning(i.Status),
                Refusal = i.Applicable ? null : i.Reason, ForcePercent = i.Applicable ? null : i.ForcePercent,
                Anyway = i.Applicable && survey.Request.ReturnAnywayVmIds.Contains(i.VmId)
            }).ToList(),
            PackagesPending = survey.Updates?.Packages.Count ?? 0,
            UpdatesError = survey.Updates?.Error,
            Packages = PackageListRules.Ordered(survey.Updates?.Packages ?? []),
            KernelUpdatePending = survey.Updates?.KernelUpdatePending ?? false,
            RebootRequired = survey.Updates?.RebootRequired ?? false,
            RunningKernel = survey.Updates?.RunningKernel,
            InstalledKernel = survey.Updates?.InstalledKernel,
            UpdateModes = survey.Modes,
            PackagesBlocked = survey.PackagesBlocked,
            UpdateMode = mode,
            CephPresent = CephAnnounced(survey.Ceph),
            CephNooutAlready = noout,
            HaManaged = facts.HaManaged,
            NodeHaMaintenance = survey.HaMaintenanceAlready,
            SshReady = survey.SshReady,
            HaShutdownPolicy = survey.HaShutdownPolicy,
            Parallelism = survey.Parallelism,
            MaxParallelism = MaxParallelism,
            LocalDiskParallelism = LocalDiskParallelism(survey.Request),
            LocalDiskMaxParallelism = LocalDiskMaxParallelism,
            LocalDiskMBps = (int)settings.GetInteger(MaintenanceSettings.LocalDiskMBps),
            UpdateInPlace = survey.Request.UpdateInPlace,
            Plan = MaintenancePlanner.Plan(survey.Node.Name, survey.Operations, facts),
            ActiveJobId = maintenances.Active(datacenter.Id, survey.Node.Name)?.Id,
            Targets = Targets(survey, guestsOnNode),
            ReturnTarget = ReturnTarget(survey),
            RamThresholdPercent = settings.MaintenanceCeiling(datacenter),
            RamWarningPercent = settings.RamThresholds(datacenter).Warning,
            ShutdownSuggestion = ShutdownSuggestion(survey)
        };
    }

    /// <summary>Not enough room for the VMs that leave: those to shut down during the maintenance (the biggest first); empty otherwise.</summary>
    private IReadOnlyList<int> ShutdownSuggestion(MaintenanceSurvey survey)
    {
        if (!survey.Operations.HasFlag(MaintenanceOperations.Evacuate) || survey.Evacuation is null)
            return [];
        var (loads, moving, reserve) = LoadPicture(survey);
        // Shut down, a paused VM would lose its memory.
        var paused = moving.Where(g => g.IsPaused).Select(g => g.VmId).ToHashSet();
        return [.. MaintenancePlanner.SuggestShutdown(loads, survey.Node.Name, moving.Select(g => (g.VmId, MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemTotal, g.Type == GuestType.Lxc))), reserve)
            .Where(id => !paused.Contains(id))];
    }

    /// <summary>
    ///     Bring back: the node coming back, its RAM used today and the RAM the running VMs to bring back add to it
    ///     (<see cref="MaintenancePlanner.ArrivalMemory" />, as for the evacuation), those left where they are not counted. null: nothing to
    ///     bring back, evacuation checked (the diagram then shows the targets) or node RAM unreadable.
    /// </summary>
    private static MaintenanceTargetDto? ReturnTarget(MaintenanceSurvey survey)
    {
        if (survey.Operations.HasFlag(MaintenanceOperations.Evacuate) || !survey.Operations.HasFlag(MaintenanceOperations.Return) || !survey.Node.Online
            || survey.Node.MemTotal <= 0)
            return null;
        var memory = survey.All.ToDictionary(g => g.VmId, g => MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemTotal, g.Type == GuestType.Lxc));
        var (arriving, added) = MaintenancePlanner.ReturnLoad(survey.Returning.Items.Select(i => (memory.GetValueOrDefault(i.VmId), GuestStatuses.HoldsMemory(i.Status),
            survey.Request.ReturnStayVmIds.Contains(i.VmId))));
        if (arriving == 0)
            return null;
        return new MaintenanceTargetDto
        {
            Node = survey.Node.Name,
            Running = survey.OnNode.Count(g => g.IsRunning),
            Stopped = survey.OnNode.Count(g => !g.IsRunning),
            Arriving = arriving,
            MemUsed = survey.Node.MemUsed,
            MemAdded = added,
            MemTotal = survey.Node.MemTotal
        };
    }

    /// <summary>Nodes that receive the VMs that leave (none if evacuation is not checked): "Where the VMs go" diagram.</summary>
    private static IReadOnlyList<MaintenanceTargetDto> Targets(MaintenanceSurvey survey, IReadOnlyList<MaintenanceGuestDto> guests)
    {
        if (!survey.Operations.HasFlag(MaintenanceOperations.Evacuate))
            return [];
        var memory = survey.OnNode.ToDictionary(g => g.VmId, g => MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemTotal, g.Type == GuestType.Lxc));
        // Each online host is shown, even if it receives nothing, with the reason (node added, in maintenance, storage missing…).
        var stuck = guests.Any(g => g is { Migratable: false, ShutdownChosen: false } && GuestStatuses.IsRunning(g.Status));
        var idle = survey.Nodes.Where(n => n.Online).Select(n => n.Name);
        return MaintenancePlanner.Targets(survey.Node.Name, survey.Nodes.Select(n => new MaintenanceNodeLoad(n.Name, n.Online, n.MemUsed, n.MemTotal)),
            survey.All, guests.Where(g => g is { Migratable: true, Target: not null })
                .Select(g => (g.Target!, memory.GetValueOrDefault(g.VmId), GuestStatuses.HoldsMemory(g.Status))), survey.Request.ExcludedNodes, idle,
            MaintenancePlanner.IdleReasons(survey.Evacuation?.TargetRefusals, stuck));
    }

    /// <summary>Checks before maintenance: outright refusal (blocking) when it is not safe, warning otherwise.</summary>
    private List<MaintenanceCheckDto> Checks(MaintenanceSurvey survey)
    {
        var node = survey.Node.Name;
        var operations = survey.Operations;
        // "Update only": the VMs stay, no migration or node shutdown check.
        var inPlace = survey.Request.UpdateInPlace && !survey.Firmware;
        var goesDown = MaintenancePlanner.NodeGoesDown(operations, inPlace);
        var moves = operations.HasFlag(MaintenanceOperations.Evacuate) || goesDown;
        var checks = new List<MaintenanceCheckDto>();
        void Add(string code, string label, MaintenanceCheckStatus status, string message, IReadOnlyList<string>? mentions = null) =>
            checks.Add(new MaintenanceCheckDto { Code = code, Label = label, Status = status, Message = message, Mentions = mentions ?? [] });

        if (operations == MaintenanceOperations.None)
            Add("operations", Messages.Maintenance_Check_Operations, MaintenanceCheckStatus.Blocking, Messages.Maintenance_NoOperation);

        Add("node", F(Messages.Maintenance_Check_Node, node), survey.Node.Online ? MaintenanceCheckStatus.Ok : MaintenanceCheckStatus.Blocking,
            survey.Node.Online ? F(Messages.Maintenance_Check_NodeOnline, node) : F(Messages.Maintenance_Check_NodeOffline, node));
        // Member node: where its VMs go (its nodes only, none: blocking), steps that apply to the whole cluster (blocking),
        // snapshots of a VM they do not see (blocking). Nothing for the whole datacenter.
        checks.AddRange(NodeMaintenanceRules.Checks(survey.Limit, node, operations, CephAnnounced(survey.Ceph), NooutSet(survey.Ceph) && survey.NooutLeftByUs,
            survey.OnNode.Count, survey.Nodes.Where(n => n.Online && !survey.Unavailable.ContainsKey(n.Name)).Select(n => n.Name),
            survey.Limit is { } limit && survey.Request.DeleteSnapshots
            && (survey.Evacuation?.Items ?? []).Any(i => limit.Mask.Hides(i.VmId) && i.Snapshots.Count > 0),
            survey.OnNode.Any(g => g.HaState is not null), survey.HaMaintenanceAlready));

        // Only one node at a time per cluster (a suspended maintenance counts: its node may be half stopped).
        var (concurrency, concurrencyMessage) = MaintenancePlanner.ConcurrencyCheck(node, survey.OtherMaintenances, survey.InOwnJob, survey.OwnGroup);
        Add("concurrency", Messages.Maintenance_Check_Concurrency, concurrency, concurrencyMessage);
        // Node that no longer virtualizes (KVM unavailable): this one (its VMs will not come back to it, only if they leave), or a target
        // removed from the plan, named.
        if (survey.NoKvm.Contains(survey.Node.Name))
            Add("kvm", Messages.Maintenance_Check_Kvm, MaintenanceCheckStatus.Warning, NodeKvmRules.SelfCheck(node, moves));
        // Member node: a node outside its groups is never named, it receives nothing anyway.
        else if (survey.NoKvm.Where(n => survey.Limit?.Excluded.Contains(n) != true).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } noKvmShown
                 && operations.HasFlag(MaintenanceOperations.Evacuate))
            Add("kvm", Messages.Maintenance_Check_Kvm, MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_KvmTargets, ObjectList.Block(noKvmShown)));

        // Token rights for the planned steps (restart, shutdown, noout): outright refusal before anything moves.
        var required = MaintenanceFrictionRules.RequiredRights(node, operations, CephAnnounced(survey.Ceph));
        if (required.Count > 0)
        {
            if (survey.Rights is null)
                Add("rights", Messages.Maintenance_Check_Rights, MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_RightsUnreadable, survey.RightsError ?? "?"));
            else if (MaintenanceFrictionRules.MissingRights(required, survey.Rights) is { } missing)
                Add("rights", Messages.Maintenance_Check_Rights, MaintenanceCheckStatus.Blocking, F(Messages.Maintenance_Check_RightsMissing, missing));
            else
                Add("rights", Messages.Maintenance_Check_Rights, MaintenanceCheckStatus.Ok, Messages.Maintenance_Check_RightsOk);
        }

        if (survey.PendingNetwork is { } pendingNetwork)
            Add("network", Messages.Maintenance_Check_Network, MaintenanceCheckStatus.Blocking, pendingNetwork);

        // Windows VM installing its updates through wilco: said at the plan, the person waits for it to end or launches anyway.
        if (survey.WindowsUpdating.Count > 0 && (operations & (MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0)
            Add("windows-updates", Messages.Maintenance_Check_WindowsUpdates, MaintenanceCheckStatus.Warning,
                F(Messages.Maintenance_Check_WindowsUpdating, ObjectList.Block(survey.WindowsUpdating), settings.GetInteger(MaintenanceSettings.WindowsStopWaitMinutes)));
        if (MaintenanceFrictionRules.ConsoleMissing(operations, survey.ConsoleSet))
            Add("console", Messages.Maintenance_Check_Console, MaintenanceCheckStatus.Info, F(Messages.Maintenance_Check_ConsoleMissing, node));

        if (!inPlace)
        {
            var (quorumStatus, quorumMessage) = MaintenancePlanner.QuorumCheck(node, survey.Quorum, goesDown);
            Add("quorum", Messages.Maintenance_Check_Quorum, quorumStatus, quorumMessage);
        }

        if (survey.Ceph.Installed)
        {
            var status = survey.Ceph.Status;
            var (cephStatus, cephMessage) = MaintenancePlanner.CephPrecheck(CephStatusParser.Health(status), CephStatusParser.Checks(status),
                // Same requirement as the job (quorum / Ceph guard before the update, even in place).
                CephStatusParser.Pgs(status), CephStatusParser.Osds(status), MaintenancePlanner.NeedsEmptyNode(operations));
            Add("ceph", Messages.Maintenance_Check_Ceph, cephStatus, cephMessage);
        }
        else if (survey.Ceph.Error is { } cephError)
            Add("ceph", Messages.Maintenance_Check_Ceph, MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_CephUnreadable, cephError));
        // "Ceph: safe to stop": Ceph's answer for the OSDs and the monitor of the node, if it is going to stop.
        if (survey.CephStop is { } cephStop)
        {
            var (stopStatus, stopMessage) = MaintenancePlanner.CephStopCheck(node, cephStop);
            Add("ceph-stop", Messages.Maintenance_CephStop_Label, stopStatus, stopMessage);
        }

        if (survey.Backups.Count > 0)
            Add(MaintenanceFrictionRules.BackupsCheckCode, Messages.Maintenance_Check_Backups, moves ? MaintenanceCheckStatus.Blocking : MaintenanceCheckStatus.Warning,
                F(Messages.Maintenance_Check_BackupsRunning, node, ObjectList.Block(survey.Backups)));
        else
            Add(MaintenanceFrictionRules.BackupsCheckCode, Messages.Maintenance_Check_Backups, MaintenanceCheckStatus.Ok, F(Messages.Maintenance_Check_NoBackup, node));
        // Backups planned during the maintenance: those of the node paused, those of the whole cluster announced.
        if (survey.PlannedBackups.Count > 0)
        {
            var paused = survey.PlannedBackups.Where(j => j.Node == node).Select(BackupPlannerRules.Name).ToList();
            var kept = survey.PlannedBackups.Where(j => j.Node != node).Select(BackupPlannerRules.Name).ToList();
            var parts = new List<string>();
            if (paused.Count > 0)
                parts.Add(F(operations.HasFlag(MaintenanceOperations.Prepare) && operations.HasFlag(MaintenanceOperations.Control)
                    && settings.GetBoolean(MaintenanceSettings.PauseBackups) ? Messages.Maintenance_Check_BackupsPaused : Messages.Maintenance_Check_BackupsNotPaused,
                    ObjectList.Block(paused)));
            if (kept.Count > 0)
                parts.Add(F(Messages.Maintenance_Check_BackupsKept, ObjectList.Block(kept)));
            Add("backups-planned", Messages.Maintenance_Check_BackupsPlanned, MaintenanceCheckStatus.Info, string.Join(" ", parts));
        }

        var items = survey.Evacuation?.Items ?? [];
        if (operations.HasFlag(MaintenanceOperations.Evacuate) && survey.Evacuation is not null)
        {
            // A node in maintenance (another maintenance, HA maintenance) receives nothing: its RAM does not count.
            var (loads, moving, reserve) = LoadPicture(survey);
            // Same RAM as the "Where the VMs go" diagram and the evacuation plan (ArrivalMemory): they no longer contradict each other.
            var (fits, needed, available) = MaintenancePlanner.LoadFits(loads, node, moving.Sum(g => MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemTotal, g.Type == GuestType.Lxc)), reserve);
            // Unknown RAM (statistics unreadable, Sys.Audit right): the room on these nodes is neither counted nor assumed.
            var unknown = MaintenancePlanner.UnknownTargets(loads, node);
            if (unknown.Count > 0 && !loads.Any(n => n is { Online: true, MemTotal: > 0 } && n.Name != node))
                Add("load", Messages.Maintenance_Check_Load, MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_LoadUnknown, ObjectList.Block(unknown)));
            else
            {
                Add("load", Messages.Maintenance_Check_Load, fits ? MaintenanceCheckStatus.Ok : MaintenanceCheckStatus.Blocking,
                    LoadSentence(moving.Count, StoppedLeaving(survey), fits, DisplayFormat.Bytes(needed), DisplayFormat.Bytes(available), RamThresholdRules.ReservePercent(reserve),
                        survey.OnNode.Count(g => survey.Request.MoveAnywayVmIds.Contains(g.VmId) && g.HoldsMemory))
                    + (fits ? MaintenancePlanner.LoadMargin(needed, available) : "")
                    // The running VMs that do not leave (the table shows them too): the "to move" count does not contain them, it is said.
                    + (survey.OnNode.Count(g => StaysRunning(survey, g, items)) is > 0 and var staying
                        ? F(staying == 1 ? Messages.Maintenance_Check_LoadStayingOne : Messages.Maintenance_Check_LoadStaying, staying) : "")
                    + (unknown.Count > 0 ? F(Messages.Maintenance_Check_LoadSomeUnknown, ObjectList.Block(unknown)) : ""));
            }
        }

        if (moves && survey.Evacuation is not null)
        {
            // Those this pass will shut down (chosen, or non-migratable with the setting), then those already shut down (resume): the right count.
            // A VM that HA maintenance moves (the table says "moved by HA") is neither shut down nor non-migratable.
            var haTaken = HaTaken(survey);
            var ceiling = RamThresholdRules.ReservePercent(settings.MaintenanceReserve(survey.Datacenter));
            string Why(ToolItemDto i) => MaintenancePlanner.WhyLine(i.Name, i.NoRoom && !CdBlocks(i, survey.Request) && !LeftOnLocalDisk(i, survey.Request),
                survey.OnNode.FirstOrDefault(g => g.VmId == i.VmId) is { } g ? MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemTotal, g.Type == GuestType.Lxc) : 0,
                ceiling, i.ForceTarget, StuckReason(i, survey.Request, survey.Limit is not null));
            // Without those tried in their turn: they are only shut down if no node takes them.
            var off = MaintenancePlanner.ShutDownNames(items.Where(i => WillStop(i, survey.Request, haTaken) && !IsRetried(i, survey.Request, haTaken)).Select(i => (i.VmId, i.Name)),
                survey.AlreadyShutDown);
            if (off.Count > 0)
            {
                checks.Add(new MaintenanceCheckDto
                {
                    Code = "shutdown-chosen", Label = Messages.Maintenance_Check_ShutdownChosenLabel, Status = MaintenanceCheckStatus.Info,
                    Message = Words.Format(off.Count, Messages.Maintenance_Check_ShutdownChosen_One, Messages.Maintenance_Check_ShutdownChosen), Guests = off
                });
            }

            var haMoved = items.Where(i => haTaken.Contains(i.VmId)).ToList();
            if (haMoved.Count > 0)
            {
                checks.Add(new MaintenanceCheckDto
                {
                    Code = "ha-moved", Label = Messages.Maintenance_Check_HaMovedLabel, Status = MaintenanceCheckStatus.Info,
                    Message = F(Words.Of(haMoved.Count, Messages.Maintenance_Check_HaMoved_One,
                        Messages.Maintenance_Check_HaMoved_Many), haMoved.Count, settings.GetInteger(MaintenanceSettings.AskCeilingPercent)),
                    Guests = [.. haMoved.Select(i => i.Name)], Details = [.. haMoved.Where(i => GuestStatuses.IsRunning(i.Status)).Select(Why)]
                });
            }

            // VMs already shut down by this maintenance (resume) are listed under "shut down during the maintenance", not also under "left".
            var stuck = items.Where(i => !Leaves(i, survey.Request) && !ChosenToStop(i, survey.Request) && !KeptRunning(i, survey.Request)
                                         && !survey.AlreadyShutDown.ContainsKey(i.VmId) && !haTaken.Contains(i.VmId)).ToList();
            var running = stuck.Where(i => GuestStatuses.IsRunning(i.Status)).ToList();
            // The VMs grouped by reason, all the names ("why is it non-migratable? you do not say"): the line, its detail, the
            // cluster simulation and the job banner give the reason for each, without cutting a name.
            // Those a host holds without the reserve: the pass tries them (the question is asked if the reserve refuses them), never "will stay".
            var tried = running.Where(i => TriedOff(survey, i, goesDown)).ToList();
            if (tried.Count > 0)
            {
                running = [.. running.Except(tried)];
                stuck = [.. stuck.Except(tried)];
                var triedCode = running.Count == 0 && stuck.Count == 0 ? MaintenancePlanner.NonMigratableCode : "move-tried";
                Add(triedCode, Messages.Maintenance_Check_NonMigratable, MaintenanceCheckStatus.Info,
                    F(tried.Count > 1 ? Messages.Maintenance_Check_WillTry : Messages.Maintenance_Check_WillTryOne, tried.Count, node,
                        MaintenancePlanner.StuckByReason(tried.Select(i => (i.Name, (string?)StuckReason(i, survey.Request, survey.Limit is not null))))), [.. tried.Select(i => i.Name)]);
            }

            var list = MaintenancePlanner.StuckByReason(running.Select(i => (i.Name, (string?)StuckReason(i, survey.Request, survey.Limit is not null))));
            string Listed(IEnumerable<ToolItemDto> guests) => MaintenancePlanner.StuckByReason(guests.Select(i => (i.Name, (string?)StuckReason(i, survey.Request, survey.Limit is not null))));
            string StuckChoices(List<ToolItemDto> all, List<ToolItemDto> asked)
            {
                // A VM the person does not see: no choice to offer them, the administrator alone decides it.
                var unseen = survey.Limit is { } seenLimit ? all.Where(i => seenLimit.Mask.Hides(i.VmId)).ToList() : [];
                var others = all.Except(asked).Except(unseen).ToList();
                var parts = new List<string>();
                if (asked.Count > 0)
                    parts.Add(F(asked.Count > 1 ? Messages.Maintenance_Check_AskMove : Messages.Maintenance_Check_AskMoveOne, asked.Count, node, Listed(asked)));
                if (others.Count > 0)
                    parts.Add(F(others.Count > 1 ? Messages.Maintenance_Check_MustChoose : Messages.Maintenance_Check_MustChooseOne, others.Count, node, Listed(others)));
                if (unseen.Count > 0)
                    parts.Add(F(unseen.Count > 1 ? Messages.Maintenance_Check_UnseenStuck : Messages.Maintenance_Check_UnseenStuckOne, unseen.Count, node, Listed(unseen)));
                return string.Join(" ", parts);
            }

            // Leftover lock (as in Health): the VM would not leave, the evacuation would wait for it; "Remove the lock" in the wizard.
            if (MaintenancePlanner.LockCheck(survey.StaleLocks) is var (lockStatus, lockMessage))
                Add("locks", Messages.Maintenance_Check_Locks, lockStatus, lockMessage);
            if (tried.Count > 0 && running.Count == 0 && stuck.Count == 0)
            {
                // Already said by the line of the tried VMs.
            }
            else if (running.Count == 0 && stuck.Count == 0 && survey.StaleLocks.Count > 0)
                Add(MaintenancePlanner.NonMigratableCode, Messages.Maintenance_Check_NonMigratable, MaintenanceCheckStatus.Warning, Messages.Maintenance_Check_AllMigratableButLocks);
            else if (running.Count == 0)
                Add(MaintenancePlanner.NonMigratableCode, Messages.Maintenance_Check_NonMigratable, stuck.Count == 0 ? MaintenanceCheckStatus.Ok : MaintenanceCheckStatus.Info,
                    stuck.Count == 0 ? Messages.Maintenance_Check_AllMigratable
                        : F(Messages.Maintenance_Check_StoppedStay, stuck.Count, ObjectList.Block(stuck.Select(i => $"{i.Name} ({i.VmId})"))));
            else if (survey.Request.NonMigratable == MaintenanceNonMigratable.Shutdown)
            {
                // Short title; the names apart, the reason folded, one line per VM. The truth:
                // "will be stopped" only for the VMs that certainly will be; those with no room in the plan are tried in their turn.
                var retried = running.Where(i => IsRetried(i, survey.Request, haTaken)).ToList();
                var certain = running.Except(retried).ToList();
                if (certain.Count > 0)
                {
                    checks.Add(new MaintenanceCheckDto
                    {
                        Code = MaintenancePlanner.NonMigratableCode, Label = Messages.Maintenance_Check_NonMigratable, Status = MaintenanceCheckStatus.Warning,
                        Message = F(certain.Count > 1 ? Messages.Maintenance_Check_WillShutdown : Messages.Maintenance_Check_WillShutdownOne, certain.Count),
                        Guests = [.. certain.Select(i => i.Name)], Details = [.. certain.Select(Why)]
                    });
                }

                if (retried.Count > 0)
                {
                    checks.Add(new MaintenanceCheckDto
                    {
                        Code = MaintenancePlanner.RetriedCode, Label = Messages.Maintenance_Check_RetriedLabel, Status = MaintenanceCheckStatus.Warning,
                        Message = F(Words.Of(retried.Count, Messages.Maintenance_Check_Retried_One, Messages.Maintenance_Check_Retried_Many),
                            retried.Count, settings.GetInteger(MaintenanceSettings.AskCeilingPercent)),
                        Guests = [.. retried.Select(i => i.Name)], Details = [.. retried.Select(Why)]
                    });
                }
            }
            else
                Add(MaintenancePlanner.NonMigratableCode, Messages.Maintenance_Check_NonMigratable, goesDown ? MaintenanceCheckStatus.Blocking : MaintenanceCheckStatus.Warning,
                    // Node shutting down: the map's question ("Offer the choice") only for the VMs a host holds without the reserve
                    // (those that have "Move anyway"), "shut down or cancel" for the others (a single backup host for several).
                    goesDown ? StuckChoices(running, running.Where(i => AskedOff(survey, i, goesDown)).ToList())
                        : F(running.Count > 1 ? Messages.Maintenance_Check_WillStay : Messages.Maintenance_Check_WillStayOne, running.Count, node, list),
                    [.. running.Select(i => i.Name)]);
            // "Will stay on the node" is a forecast: if the evacuation then places the VM, the warning is lifted.
            if (!goesDown && survey.Request.NonMigratable != MaintenanceNonMigratable.Shutdown && running.Count > 0)
                checks[^1] = checks[^1] with { LiftsWhenEmpty = true };
        }

        // Shutting down the node through which the application reaches the cluster, without a backup URL: it would lose the cluster until power-on
        // (refusal); a restart only cuts the tracking for a moment (warning).
        if (operations.HasFlag(MaintenanceOperations.Shutdown) && EntryIsNode(survey.Datacenter, survey.Node))
            Add("entry", Messages.Maintenance_Check_Entry, MaintenanceCheckStatus.Blocking, F(Messages.Maintenance_Check_EntryIsNodeShutdown, node));
        else if (operations.HasFlag(MaintenanceOperations.Reboot) && EntryIsNode(survey.Datacenter, survey.Node))
            Add("entry", Messages.Maintenance_Check_Entry, MaintenanceCheckStatus.Warning, F(Messages.Maintenance_Check_EntryIsNode, node));

        // Firmwares ("Empty then update"): the packages are not updated, nothing to say about them.
        if (operations.HasFlag(MaintenanceOperations.Update) && survey.Updates is { } updates && !survey.Firmware)
        {
            var wanted = survey.Request.UpdateMode;
            var mode = MaintenancePlanner.UpdateMode(wanted, survey.Modes);
            if (wanted is { } asked && asked != mode)
                Add("update-mode", Messages.Maintenance_Check_UpdateMode, MaintenanceCheckStatus.Warning,
                    F(Messages.Maintenance_Check_UpdateModeFallback, ModeLabel(asked), survey.Modes.First(m => m.Mode == asked).Description, ModeLabel(mode)));
            Add("updates", Messages.Maintenance_Check_Updates, MaintenanceCheckStatus.Info, updates.Error ?? F(Messages.Maintenance_Check_UpdatesPending,
                updates.Packages.Count, updates.KernelUpdatePending ? Messages.Maintenance_Check_KernelPending : "",
                updates.RebootRequired ? Messages.Maintenance_Check_RebootRequired : ""));
        }

        // HA shutdown policy: counted only if the node restarts or shuts down with VMs under HA; "migrate" offered in the wizard.
        if (survey.HaShutdownPolicy is { } policy && HaPolicyRules.Relevant(operations, survey.OnNode.Any(g => g.HaState is not null)))
            Add("ha-policy", Messages.Maintenance_Check_HaPolicy, MaintenanceCheckStatus.Info,
                policy == HaPolicyRules.Migrate ? Messages.Maintenance_Check_HaPolicyMigrate : F(Messages.Maintenance_Check_HaPolicyOther, policy));

        // Those left where they are do not come back: neither counted nor listed (PO).
        var coming = MaintenanceReturnRules.Coming(survey.Returning.Items, survey.Request.ReturnStayVmIds);
        if (operations.HasFlag(MaintenanceOperations.Return) && coming.Count > 0)
            Add("return", Messages.Maintenance_Check_Return, MaintenanceCheckStatus.Info,
                F(Messages.Maintenance_Check_ReturnPending, coming.Count, node, ObjectList.Block(coming.Select(i => F(Messages.Maintenance_GuestOnNode, i.Name, i.VmId, i.Node)))));
        return checks;
    }

    /// <summary>The application talks to Proxmox through this node, without a backup URL: it loses sight of it during its restart or shutdown.</summary>
    private static bool EntryIsNode(DatacenterRecord datacenter, NodeSummary node)
    {
        if (datacenter.FallbackUrls.Count > 0 || !Uri.TryCreate(datacenter.ApiUrl, UriKind.Absolute, out var url))
            return false;
        var host = url.Host;
        return string.Equals(host, node.Ip, StringComparison.OrdinalIgnoreCase) || string.Equals(host, node.Name, StringComparison.OrdinalIgnoreCase)
               || host.StartsWith(node.Name + ".", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ceph present or unreadable: the preview announces noout and "Ceph healthy", never "no Ceph" on a failed read.</summary>
    private static bool CephAnnounced(CephSnapshot ceph) => CephPresenceRules.Of(ceph.Installed, ceph.Error, seenPresent: false) != CephPresence.Absent;

    private static bool NooutSet(CephSnapshot ceph) =>
        ceph.Installed && ceph.Flags is { } flags && CephFlagsParser.FromApi(flags).Any(f => f.Name == "noout");

    /// <summary>Backups (vzdump) running on the node: a VM being backed up is locked, its migration would fail.</summary>
    /// <summary>Backups that touch the VMs of the node and will run within the set horizon; unreadable: none (the preview does not depend on it).</summary>
    /// <summary>
    ///     Running Windows VMs of the node where an update launched by wilco is running ("Windows update" job). The guest agent
    ///     does not say, without running a command, whether Windows Update is working: only what goes through wilco is seen. Unreadable: none.
    /// </summary>
    private async Task<IReadOnlyList<string>> WindowsUpdatingAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> onNode, CancellationToken ct)
    {
        if (!onNode.Any(g => g.IsRunning && MaintenanceFrictionRules.WaitBeforeForcing(g.OsType, TimeSpan.MaxValue)))
            return [];
        try
        {
            var page = await jobs.SearchAsync(new JobQuery { Tool = ToolIds.GuestPackages, DatacenterId = datacenter.Id, State = JobState.Running, PageSize = 50 }, ct);
            var origins = new List<string?>();
            foreach (var summary in page.Items)
                origins.Add((await jobs.GetAsync(summary.Id, ct))?.Origin);
            return MaintenanceFrictionRules.WindowsUpdating(onNode, origins, datacenter.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation(ex, "Maintenance : mises à jour Windows en cours illisibles sur {Datacenter}", datacenter.Name);
            return [];
        }
    }

    /// <remarks>Also all those that touch these VMs, without horizon: the time of a schedule is crossed with them.</remarks>
    private async Task<(IReadOnlyList<BackupJobDto> Soon, IReadOnlyList<BackupJobDto> Touching)> PlannedBackupsAsync(DatacenterRecord datacenter,
        IReadOnlyList<GuestSummary> onNode, string node, CancellationToken ct)
    {
        try
        {
            var jobs = (await config.GetBackupJobsAsync(datacenter.Id, ct)).Jobs;
            var guests = onNode.Select(g => (g.VmId, g.Pool)).ToList();
            return (MaintenanceBackupRules.Soon(jobs, guests, node, time.GetUtcNow(), TimeSpan.FromHours(settings.GetInteger(MaintenanceSettings.PauseBackupsHours)),
                time.LocalTimeZone), MaintenanceBackupRules.Touching(jobs, guests, node));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Maintenance de {Node} : sauvegardes illisibles pour l'aperçu : {Message}", node, ex.Message);
            return ([], []);
        }
    }

    private async Task<(IReadOnlyList<string> Backups, IReadOnlyList<MaintenanceLockDto> StaleLocks)> RunningTasksAsync(DatacenterRecord datacenter,
        ProxmoxClient reader, string node, IReadOnlyList<GuestSummary> onNode, CancellationToken ct)
    {
        try
        {
            var tasks = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
            var backups = tasks.Where(t => t.Node == node && t.Type == "vzdump" && string.IsNullOrEmpty(t.Status) && t.EndTime is null or 0)
                .Select(t => string.IsNullOrEmpty(t.Id) ? t.Upid ?? "?" : t.Id).ToList();
            var known = tasks.Where(t => t.Upid is not null).Select(t => TaskQueryService.ToDto(datacenter, t)).ToList();
            return (backups, MaintenancePlanner.StaleLocks(onNode, node, known));
        }
        catch (ApiException ex)
        {
            // Tasks unreadable: each lock is reported, as in Health (better to see it than to discover it during the evacuation).
            logger.LogInformation("Maintenance de {Node} : tâches illisibles ({Message})", node, ex.Message);
            return ([], MaintenancePlanner.StaleLocks(onNode, node, []));
        }
    }

    /// <summary>
    ///     Update modes and their availability. The console is never offered with a token: Proxmox reserves pveupgrade through
    ///     termproxy for root@pam in session (its "Upgrade" button is greyed out for others), and a token, even from root@pam, would get
    ///     /bin/login instead, without error.
    /// </summary>
    private async Task<IReadOnlyList<MaintenanceUpdateModeDto>> UpdateModesAsync(DatacenterRecord datacenter, bool online, CancellationToken ct)
    {
        var semaphore = await upgrades.SemaphoreAvailabilityAsync(ct);
        var sshReady = await ssh.IsReadyAsync(ct);
        var root = MaintenancePlanner.ConsoleUpgradeAllowed(datacenter.TokenId);
        var console = !online ? Messages.Maintenance_Mode_ConsoleOffline
            : !root ? F(Messages.Maintenance_Mode_ConsoleRootOnly, datacenter.TokenId)
            : null;
        return
        [
            new MaintenanceUpdateModeDto
            {
                Mode = MaintenanceUpdateMode.Ssh, Available = sshReady && online,
                Description = !sshReady ? Messages.Maintenance_Mode_SshNoKey : !online ? Messages.Maintenance_Mode_SshOffline : Messages.Maintenance_Mode_Ssh
            },
            new MaintenanceUpdateModeDto { Mode = MaintenanceUpdateMode.Semaphore, Available = semaphore is null, Description = semaphore ?? Messages.Maintenance_Mode_Semaphore },
            new MaintenanceUpdateModeDto
            {
                Mode = MaintenanceUpdateMode.Console, Available = console is null, Description = console ?? Messages.Maintenance_Mode_Console
            },
            new MaintenanceUpdateModeDto { Mode = MaintenanceUpdateMode.Manual, Available = true, Description = Messages.Maintenance_Mode_Manual }
        ];
    }

    private static string ModeLabel(MaintenanceUpdateMode mode) => mode switch
    {
        MaintenanceUpdateMode.Ssh => Messages.Maintenance_ModeLabel_Ssh,
        MaintenanceUpdateMode.Semaphore => "Semaphore",
        MaintenanceUpdateMode.Console => Messages.Maintenance_ModeLabel_Console,
        _ => Messages.Maintenance_ModeLabel_Manual
    };
}
