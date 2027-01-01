using System.Collections.Concurrent;
using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IMaintenanceService
{
    /// <summary>Per node: evacuated VMs waiting for their return, maintenance in progress (buttons of the node cards).</summary>
    Task<IReadOnlyList<NodeMaintenanceStatusDto>> StatusAsync(string datacenterId, CancellationToken ct);

    /// <summary>What the maintenance of the node would do with these operations: checks, VMs, updates, plan (nothing is modified).</summary>
    Task<MaintenancePreviewDto> PreviewAsync(string datacenterId, string node, MaintenanceRequest request, CancellationToken ct);

    /// <summary>
    ///     Why this node must not be stopped now outside a maintenance (order to its management card); null: it can be, or it is offline for the
    ///     cluster and no longer counts. The readings of the guard of a maintenance: quorum, Ceph, then the network waiting on the node.
    /// </summary>
    Task<string?> NodeStopRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct);

    /// <summary>Excerpt of the changelog of a pending package of the node (Proxmox apt/changelog API, read-only).</summary>
    Task<PackageChangelogDto> ChangelogAsync(string datacenterId, string node, string package, string? version, CancellationToken ct);

    /// <summary>
    ///     Launches the maintenance: a job whose subtasks are the selected operations, checks first; "run a tool" number (2397)
    ///     right away, "schedule a maintenance" number (2387) when it starts at its time (<paramref name="scheduled" />).
    /// </summary>
    /// <remarks>
    ///     <c>grants</c>: the person's rights when they are not the caller of the request (schedule launched at the set time); null: those
    ///     of the request (none outside a request). Member node: its VMs only go to its nodes, steps for the whole cluster
    ///     refused, VMs they do not see never named.
    /// </remarks>
    Task<JobDto> StartAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct, bool scheduled = false,
        IReadOnlyList<AccessGrant>? grants = null);

    /// <summary>
    ///     Storages chosen for local disks (arrival per node, moved disk) within the person's groups: traced 403 refusal
    ///     otherwise; the whole datacenter, or outside a request without given rights: nothing.
    /// </summary>
    Task EnsureStoragesAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct,
        IReadOnlyList<AccessGrant>? grants = null);

    /// <summary>
    ///     Switches the datacenter HA shutdown policy to "migrate" (PUT cluster/options ha=shutdown_policy=migrate), under the
    ///     arming veto, audited; returns the previous policy.
    /// </summary>
    Task<string> SetHaMigratePolicyAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Return dismissed: the VMs evacuated from the node stay where they are, the "Bring back" banner disappears; audited, returns their number.
    /// </summary>
    Task<int> DismissReturnAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>Update of the whole cluster: servers in order, pending updates, mode, refusals (nothing is modified).</summary>
    /// <remarks><c>byZone</c>: "Zone by zone", each group of servers says "together" or the reason for falling back to node by node.</remarks>
    Task<ClusterUpdatePreviewDto> PreviewClusterAsync(string datacenterId, MaintenanceUpdateMode? mode, ClusterMaintenanceAction action, CancellationToken ct,
        bool byZone = false);

    /// <summary>Launches the update of the whole cluster: a job that runs the full maintenance of each server, one after the other.</summary>
    Task<JobDto> StartClusterAsync(string datacenterId, ClusterUpdateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Pin and restart": rolling restart of the given nodes only, one at a time; on each, its checks,
    ///     the pinning of its cards through the SSH key, then its maintenance (empty, restart, check, bring back) and the verification of the names.
    /// </summary>
    Task<JobDto> StartNicPinningAsync(DatacenterRecord datacenter, IReadOnlyList<NicPinNode> plan, IReadOnlyDictionary<string, string> arrivals, AppUser user,
        CancellationToken ct);

    /// <summary>Pin and restart these nodes: target storages to choose per target node for their VMs with local disks.</summary>
    Task<IReadOnlyList<ArrivalChoiceDto>> NicPinArrivalsAsync(DatacenterRecord datacenter, IReadOnlyList<string> nodes, CancellationToken ct);

    /// <summary>Migration plan of "The whole cluster" recomputed for the given order and choices (nothing is modified).</summary>
    Task<ClusterPlanDto> PlanClusterAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct);

    /// <summary>"Confirm" the maintenance of a single node: the checks of "Run", without writing anything or requesting arming.</summary>
    Task<ClusterSimulationDto> SimulateAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct);

    /// <summary>Simulation of "The whole cluster": the launch checks, server by server, without writing anything.</summary>
    Task<ClusterSimulationDto> SimulateClusterAsync(string datacenterId, ClusterUpdateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Resumes a maintenance stopped before the end (interrupted, API restart, failure), from its page: same job and same number, the
    ///     rest from the first subtask that did not succeed, in the name of <paramref name="user" /> (noted next to the requester). Audited.
    /// </summary>
    Task<JobDto> ResumeAsync(string datacenterId, string jobId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Reason why this interrupted maintenance can no longer be resumed (<see cref="MaintenanceResume.RefusedNewer" />: a more recent one has
    ///     touched the same node; <see cref="MaintenanceResume.RefusedOld" />: finished too long ago), null if it can be resumed or is not
    ///     a resumable maintenance.
    /// </summary>
    Task<string?> ResumeRefusalAsync(JobDto job, CancellationToken ct);

    /// <summary>
    ///     "Empty then update" the firmwares of a node where VMs are running (Hardware window): the maintenance offered by default, with the
    ///     firmwares (through the management card) instead of the packages and the restart through the card if it applies any: prepare, put in
    ///     HA maintenance, evacuate, update, restart, check, leave maintenance, bring the VMs back. Same checks and refusals
    ///     as a maintenance (not audited here: the caller audits them, label "Targeted firmwares" in the subtask description); number
    ///     of the firmware update.
    /// </summary>
    Task<JobDto> StartFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest firmware, string labels, AppUser user, CancellationToken ct);

    /// <summary>"Upgrade to 9" of a node: cluster prerequisites, pve8to9, repositories, "Confirm" still valid; nothing is written.</summary>
    Task<NodeMajorUpgradeDto> GetMajorAsync(string datacenterId, string node, AppUser user, CancellationToken ct);

    /// <summary>"Confirm" the upgrade: node maintenance readings and prerequisites read again; good verdict kept for the set delay (nothing is written).</summary>
    Task<NodeMajorUpgradeDto> ValidateMajorAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, AppUser user, CancellationToken ct);

    /// <summary>Launches the version upgrade of the node (after "Confirm", cluster name typed): a maintenance, one node at a time.</summary>
    Task<JobDto> StartMajorAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     "Node maintenance" wizard (as a job): check, prepare (noout), put in HA maintenance (guided
///     command, observed on the cluster), evacuate until the migrations truly end, update (Semaphore, Proxmox console or by
///     hand), restart and wait for the node to come back or shut it down (the job then ends with the node stopped), check (Ceph healthy, noout
///     removed), leave HA maintenance, then bring the VMs back. Each subtask computes its steps when it starts, from the current state;
///     every write goes through the audited operations and the arming veto.
/// </summary>
internal sealed partial class MaintenanceService(
    IInventoryService inventory,
    IToolsService tools,
    IGuestOperationsService guests,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    ITaskTracker tracker,
    IEvacuationRepository evacuations,
    IAuditService audit,
    INotificationService notifications,
    ISettingsService settings,
    NodeUpgradeRunner upgrades,
    NodeSshService ssh,
    NodeTuningService tuning,
    MaintenanceRegistry maintenances,
    NodeFirmwareSteps firmwares,
    GuestMoveSteps moves,
    JobWaiter waiter,
    INodeConsoleStore consoles,
    IClusterConfigService config,
    IDbContextFactory<WilcoDbContext> contexts,
    TimeProvider time,
    ILogger<MaintenanceService> logger,
    IClusterPlanReader planReader,
    IArmingService arming,
    INodeReachability reach,
    NodeScreenCapture screens,
    MaintenanceHostBackupStep hostBackups,
    IMaintenanceShutdownStore shutdowns,
    IAccessContext access,
    ICephStopReader? cephStop = null,
    ICephPauseMarks? pauseMarks = null,
    IHostSoftwareReader? hostSoftware = null) : IMaintenanceService
{
    public async Task<int> DismissReturnAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // The count of the banner and the audit: the VMs actually marked, still elsewhere (a VM that returned or was deleted was no longer waiting);
        // a VM evacuated in the meantime is neither marked nor counted.
        var all = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var dismissed = await evacuations.DismissAsync(datacenter.Id, node, ct);
        var count = dismissed.Count(id => all.TryGetValue(id, out var g) && g.Node != node);
        await audit.LogAsync(user, AuditActions.ReturnDismiss, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Maintenance_ReturnDismiss_Audit), count)
        });
        return count;
    }

    public async Task<string> SetHaMigratePolicyAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var before = await ClusterFacts.ReadHaShutdownPolicyAsync(clients.CreateReader(datacenter), ct) ?? HaPolicyRules.Default;
        if (before == HaPolicyRules.Migrate)
            throw ApiException.InvalidState(F(Messages.Maintenance_HaPolicy_Already, datacenter.Name));
        var context = new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Maintenance_HaPolicy_Audit), before)
        };
        try
        {
            await clients.CreateWriter(datacenter, user).PutAsync("cluster/options", new Dictionary<string, string?> { ["ha"] = HaPolicyRules.MigrateOption }, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.HaPolicy, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message));
            throw;
        }

        await audit.LogAsync(user, AuditActions.HaPolicy, AuditEntityTypes.Datacenter, datacenter.Id, context);
        return before;
    }

    public async Task<IReadOnlyList<NodeMaintenanceStatusDto>> StatusAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Without the whole datacenter (member node, pool, VM): its nodes only, only its VMs named (the others counted).
        var read = access.Current?.Grants is { } grants ? AccessScope.Of(grants, Capabilities.Infrastructure) : null;
        var whole = read is null || read.CoversDatacenter(datacenter.Id);
        // Open to member nodes only: a pool or a VM has no node to maintain, 403 traced as before.
        if (!whole && !read!.HasNodeIn(datacenter.Id))
            throw ApiException.Forbidden(F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(Capabilities.Infrastructure)?.Label ?? Capabilities.Infrastructure,
                F(Messages.Roles_Scope_Datacenter, datacenter.Name)));
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var all = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var ha = await ClusterFacts.ReadHaMaintenanceNodesAsync(clients.CreateReader(datacenter), ct);
        bool Visible(GuestSummary g) => whole || read!.CoversGuest(datacenter.Id, g.VmId, g.Pool);
        var result = new List<NodeMaintenanceStatusDto>();
        foreach (var node in nodes.Where(n => whole || read!.CoversNode(datacenter.Id, n.Name)).OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            // Like the "Bring back" tool: a deleted or already returned VM is no longer waiting for anything, nor is a number taken over by a VM with another name
            // (creation is only read again at the return preview, not at each reading of this state).
            var pending = (await evacuations.PendingAsync(datacenter.Id, node.Name, ct))
                .Where(p => all.TryGetValue(p.VmId, out var g) && g.Node != node.Name && p.SameVm(g.Name, null))
                .ToList();
            var active = maintenances.Active(datacenter.Id, node.Name);
            // Date and author of the oldest evacuation, not of the last one.
            var (evacuatedAt, evacuatedBy) = NodeReceiveRules.Evacuation([.. pending.Select(p => (p.CreatedAt, p.CreatedBy))]);
            // Still stopped: a VM started again outside wilco (or deleted) has nothing left to restart; a VM with another name under
            // the same number (number taken over) is not the one the maintenance shut down: never offered for "Restart the VMs shut down".
            var shutDown = (await shutdowns.PendingAsync(datacenter.Id, node.Name, ct))
                .Where(s => all.TryGetValue(s.VmId, out var g) && !g.IsRunning && string.Equals(g.Name, s.Name, StringComparison.Ordinal) && Visible(g)).ToList();
            result.Add(new NodeMaintenanceStatusDto
            {
                Node = node.Name,
                Online = node.Online,
                PendingReturn = pending.Count,
                PendingReturnGuests = [.. pending.Select(p => all[p.VmId]).Where(Visible).Select(g => new PendingReturnGuestDto(g.VmId, g.Name, g.Node))],
                EvacuatedAt = evacuatedAt,
                EvacuatedBy = evacuatedBy,
                ActiveJobId = active?.Id,
                ActiveJobTitle = active?.Title,
                ActivePhase = active is null ? null : JobPhases.Current(active)?.Label,
                ActiveState = active?.State,
                Running = all.Values.Count(g => g.Node == node.Name && g is { IsRunning: true, IsTemplate: false }),
                MemUsed = node.MemUsed,
                MemTotal = node.MemTotal,
                HaMaintenance = ha.Contains(node.Name),
                ShutDownStopped = [.. shutDown.Select(s => s.VmId)],
                ShutDownGuests = [.. shutDown.Select(s => new ShutDownGuestDto(s.VmId, s.Name, s.JobId))]
            });
        }

        return result;
    }

    public async Task<MaintenancePreviewDto> PreviewAsync(string datacenterId, string node, MaintenanceRequest request, CancellationToken ct)
    {
        Validate(node, request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Member node: only its nodes receive, only its VMs named; the whole datacenter: nothing changes.
        var limit = await LimitAsync(datacenter, null, ct);
        // Preview: the migration constraints read a moment ago are reused (excluding a host recomputes quickly).
        var survey = await SurveyAsync(datacenter, node, NodeMaintenanceRules.Restrict(request, limit, node), ct, reuseReads: true, limit: limit);
        var preview = Preview(datacenter, survey);
        // The entry node note talks about the restart: only when the plan restarts or shuts down the node.
        if (EntryDoorRules.Relevant(preview.Operations))
            preview = preview with { EntryDoor = await EntryDoorAsync(datacenter, node, limit is not null, ct) };
        return MaintenanceProjection.Preview(preview, limit, datacenter.TokenId);
    }

    /// <summary>
    ///     Limit of a member node on this datacenter (<see cref="NodeMaintenanceRules.Limit" />) according to <paramref name="grants" />, otherwise the
    ///     rights of the request; null for the whole datacenter, or outside a request (background processing: as before).
    /// </summary>
    private async Task<NodeMaintenanceLimit?> LimitAsync(DatacenterRecord datacenter, IReadOnlyList<AccessGrant>? grants, CancellationToken ct)
    {
        grants ??= access.Current?.Grants;
        if (grants is null)
            return null;
        var maintain = AccessScope.Of(grants, Capabilities.NodesMaintenance);
        var read = AccessScope.Of(grants, Capabilities.Infrastructure);
        if (maintain.CoversDatacenter(datacenter.Id) && read.CoversDatacenter(datacenter.Id))
            return null;
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        return NodeMaintenanceRules.Limit(maintain, read, datacenter.Id, nodes.Select(n => n.Name), await inventory.GetGuestsAsync(datacenter, ct));
    }

    public async Task EnsureStoragesAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct,
        IReadOnlyList<AccessGrant>? grants = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        grants ??= access.Current?.Grants;
        await StoragesAsync(datacenter, node, NodeMaintenanceRules.Restrict(request, await LimitAsync(datacenter, grants, ct), node), user, grants);
    }

    /// <summary>Refusal of a storage outside its groups (<see cref="NodeMaintenanceRules.StorageRefused" />), traced as an access denied.</summary>
    private async Task StoragesAsync(DatacenterRecord datacenter, string node, MaintenanceRequest request, AppUser user, IReadOnlyList<AccessGrant>? grants)
    {
        if (grants is null || NodeMaintenanceRules.StorageRefused(request, AccessScope.Of(grants, Capabilities.NodesMaintenance), datacenter.Id) is not { } storage)
            return;
        var reason = F(Messages.ResourceScope_StorageRefused, storage);
        var label = FunctionCatalog.Find(Capabilities.NodesMaintenance)?.Label ?? Capabilities.NodesMaintenance;
        await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_ResourceRefused), label, reason)
        });
        throw ApiException.Forbidden(reason);
    }

    /// <summary>Hosts of the cluster members that the connector already uses as entry points (fingerprint learned); empty for a remote connector.</summary>
    private IReadOnlyList<string> MemberDoors(DatacenterRecord datacenter) =>
        EntryDoorRules.MemberDoorHosts(clients.EntryPoints(datacenter).Select(e => e.Url), datacenter.ApiUrl, datacenter.FallbackUrls);

    /// <summary>Is the node wilco's only way into the datacenter? Warning and suggested backup URL (another known node).</summary>
    private async Task<EntryDoorWarningDto?> EntryDoorAsync(DatacenterRecord datacenter, string node, bool masked, CancellationToken ct)
    {
        try
        {
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            if (nodes.Count < 2 || nodes.FirstOrDefault(n => n.Name == node) is not { } maintained)
                return null;
            string[] urls = [datacenter.ApiUrl, .. datacenter.FallbackUrls];
            string[] ids = [node, .. maintained.Ip is { Length: > 0 } ip ? [ip] : Array.Empty<string>()];
            var others = nodes.Where(n => n.Name != node && n.Online).Select(n => n.Ip).ToList();
            // Entry node: the connector automatically goes through another cluster member (or a backup URL), then comes back.
            if (EntryDoorRules.RerouteDoor(datacenter.ApiUrl, datacenter.FallbackUrls, ids, others, !string.IsNullOrWhiteSpace(datacenter.TlsCaCertificate),
                    !string.IsNullOrEmpty(datacenter.TlsFingerprint), MemberDoors(datacenter)) is { } via)
            {
                return new EntryDoorWarningDto(F(Messages.Maintenance_EntryDoor_Reroute, node, datacenter.Name,
                    masked ? Messages.Maintenance_Hidden_Node : EntryDoorRules.HostOf(via) ?? via), null, Rerouted: true);
            }

            if (!EntryDoorRules.IsOnlyDoor(urls, ids))
                return null;
            return new EntryDoorWarningDto(F(Messages.Maintenance_EntryDoor_Single, node, datacenter.Name),
                EntryDoorRules.SuggestFallback(datacenter.ApiUrl, others));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The warning is a bonus: an unreadable inventory does not block the preview.
            return null;
        }
    }

    public async Task<JobDto> StartAsync(string datacenterId, string node, MaintenanceRequest request, AppUser user, CancellationToken ct,
        bool scheduled = false, IReadOnlyList<AccessGrant>? grants = null)
    {
        Validate(node, request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        grants ??= access.Current?.Grants;
        var limit = await LimitAsync(datacenter, grants, ct);
        await StoragesAsync(datacenter, node, NodeMaintenanceRules.Restrict(request, limit, node), user, grants);
        try
        {
            return await StartReservedAsync(datacenter, node, NodeMaintenanceRules.Restrict(request, limit, node), user, fromCluster: false, ct, scheduled,
                limit: limit, viewer: limit is null ? null : grants);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status409Conflict)
        {
            // Traced refusal: another maintenance on the cluster, a blocking check.
            await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Node, node, new AuditContext
            {
                EntityName = node, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_Refused), ToolIds.Maintenance, MaintenancePlanner.Title(node, request.Operations, request.Packages), ex.Message)
            });
            throw;
        }
    }

    /// <summary>
    ///     Firmware maintenance: all operations offered by default, restart decided by the firmwares (never by the packages),
    ///     except "Back up the host": the packages are not updated there, and the host copy is only useful before packages to install.
    /// </summary>
    private static readonly MaintenanceRequest _FirmwareRequest = new()
    {
        Operations = MaintenanceOperations.All & ~MaintenanceOperations.BackupHost, Reboot = MaintenanceRebootMode.Always
    };

    public async Task<JobDto> StartFirmwareAsync(string datacenterId, string node, FirmwareUpdateRequest firmware, string labels, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        // Target storages chosen in the firmware window: passed on to the evacuation, never a default storage.
        var request = _FirmwareRequest with { ArrivalStorages = new Dictionary<string, string>(firmware.ArrivalStorages, StringComparer.Ordinal) };
        Validate(node, request);
        if (request.ArrivalStorages.Keys.Select(ProxmoxValidator.NodeName).Concat(request.ArrivalStorages.Values.Select(ProxmoxValidator.StorageId))
                .OfType<string>().FirstOrDefault() is { } invalidArrival)
            throw ApiException.Validation(invalidArrival);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await StartReservedAsync(datacenter, node, request, user, fromCluster: false, ct, firmware: new FirmwareLaunch(firmware with { Drain = true }, labels));
    }

    /// <summary>Firmwares to update instead of the packages ("Empty then update") and their labels.</summary>
    private sealed record FirmwareLaunch(FirmwareUpdateRequest Request, string Labels);

    /// <summary>Only one node at a time per cluster: reservation of the datacenter, then refusal if a maintenance is running on it.</summary>
    private async Task<JobDto> StartReservedAsync(DatacenterRecord datacenter, string node, MaintenanceRequest request, AppUser user, bool fromCluster,
        CancellationToken ct, bool scheduled = false, FirmwareLaunch? firmware = null, MajorLaunch? major = null, NodeMaintenanceLimit? limit = null,
        IReadOnlyList<AccessGrant>? viewer = null)
    {
        if (!maintenances.TryReserve(datacenter.Id))
            throw ApiException.Conflict(F(Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
        try
        {
            // Seen under the reservation: a maintenance launched just before is already recorded as running.
            if (!fromCluster && maintenances.ActiveCluster(datacenter.Id) is { } cluster)
                throw ApiException.Conflict(F(Messages.ClusterUpdate_Running, datacenter.Name, cluster.Title));
            if (maintenances.Active(datacenter.Id, node) is { } running)
                throw ApiException.Conflict(F(Messages.Maintenance_AlreadyRunning, node, running.Title));
            if (MaintenancePlanner.ConcurrencyCheck(node, maintenances.TitlesIn(datacenter.Id)) is (MaintenanceCheckStatus.Blocking, var other))
                throw ApiException.Conflict(other);
            return await LaunchAsync(datacenter, node, request, user, scheduled, ct, firmware, major, limit, viewer);
        }
        finally
        {
            maintenances.Release(datacenter.Id);
        }
    }

    /// <summary>Node name and address from the inventory (cache): enough to recognize the entry URL that targets it; the name alone if the inventory is missing.</summary>
    private async Task<IReadOnlyCollection<string>> NodeIdsAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            var found = (await inventory.GetNodesAsync(datacenter, ct)).FirstOrDefault(n => n.Name == node);
            return string.IsNullOrWhiteSpace(found?.Ip) ? [node] : [node, found.Ip];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [node];
        }
    }

    private async Task<JobDto> LaunchAsync(DatacenterRecord datacenter, string node, MaintenanceRequest request, AppUser user, bool scheduled,
        CancellationToken ct, FirmwareLaunch? firmware = null, MajorLaunch? major = null, NodeMaintenanceLimit? limit = null, IReadOnlyList<AccessGrant>? viewer = null)
    {
        // The preview is recomputed: a refusal cannot be bypassed by a direct call (the checks are redone in the job).
        var survey = await SurveyAsync(datacenter, node, request, ct, firmware: firmware is not null, limit: limit);
        // Snapshots to delete not named by the caller: those read now, never one taken while the job runs (kept for the resume).
        if (request.SnapshotsSeen is null && MaintenanceSnapshotRules.AnyAsked(request.DeleteSnapshots, request.DeleteSnapshotVmIds))
            request = request with { SnapshotsSeen = MaintenanceSnapshotRules.Seen((survey.Evacuation?.Items ?? []).Select(i => (i.VmId, i.Snapshots))) };
        var preview = Preview(datacenter, survey);
        // Member node: the refusal names no VM they do not see.
        if (preview.Blocked is { } blocked)
        {
            blocked = limit?.Mask.Text(blocked) ?? blocked;
            throw preview.RecheckSeconds is null ? ApiException.InvalidState(blocked) : new TransientRefusalException(blocked);
        }

        await EnsureScriptAsync(datacenter, node, preview.Operations, preview.UpdateMode, major is not null, request.Packages.Count > 0, ct);
        var launched = await LaunchedGuestsAsync(datacenter, node, ct);
        var run = new MaintenanceRun(datacenter, node, user, request, preview.Operations, preview.UpdateMode, preview.Parallelism)
        {
            Limit = limit, Kept = Keep(launched), SurveyCephStop = survey.CephStop, SurveyCeph = survey.Ceph,
            Firmware = firmware?.Request, Major = major, ExpectedMoves = MaintenancePlanner.ExpectedEvacuations(preview),
            ExpectedReturns = MaintenancePlanner.ExpectedReturns(preview), RestartPhase = MaintenancePlanner.MayShutGuestsDown(preview.Operations)
        };
        // Firmwares: the update and the restart are those of the management card, described as such.
        var phases = Phases(run, operation => firmware is not null && operation == MaintenanceOperations.Update
            ? F(Messages.Hardware_Drain_PlanUpdate, firmware.Labels)
            : firmware is not null && operation == MaintenanceOperations.Reboot
                ? Messages.Hardware_Drain_PlanRestart
                : preview.Plan.FirstOrDefault(p => p.Operation == operation) is { } plan ? string.Join(" ", plan.Actions) : null);

        // Origin: the wizard on this node (Tools page), "Back to the origin" link of the operation page. Resume data: what is
        // needed to resume the maintenance from its page if it stops before the end (even after an API restart).
        var origin = MaintenancePlanner.WizardPath(datacenter.Id, node);
        var resume = MaintenanceResume.Serialize(new MaintenanceResumeData
        {
            Node = node, Request = request, Operations = run.Operations, UpdateMode = run.UpdateMode, Parallelism = run.Parallelism, Firmware = run.Firmware,
            MajorFrom = major?.Rule.From, MajorKeep = major?.Keep ?? [],
            // Member node: its rights at launch, for what its progress and its emails show it (VMs they do not see masked).
            Viewer = viewer, Guests = launched
        });
        var title = major is not null
            ? F(Messages.Dist_Node_Title, node, major.Rule.ToLabel)
            : firmware is not null
            ? F(Messages.Hardware_Drain_Title, node)
            : MaintenancePlanner.Title(node, run.Operations, request.Packages);
        var job = await jobs.StartPhasesAsync(ToolIds.Maintenance, title, datacenter, user, phases, origin, resume,
            major is not null ? OperationCodes.NodeMajorUpgrade : scheduled ? OperationCodes.MaintenanceScheduled : OperationCodes.MaintenanceNow);
        // Job already launched: its registration (one node at a time, entry point avoided) no longer depends on the HTTP request.
        maintenances.Register(datacenter.Id, node, job.Id, await NodeIdsAsync(datacenter, node, CancellationToken.None));
        logger.LogInformation("Maintenance de {Node} sur {Datacenter} lancée par {User} : {Operations}", node, datacenter.Name, user.Email, run.Operations);
        return job;
    }

    public async Task<JobDto> ResumeAsync(string datacenterId, string jobId, AppUser user, CancellationToken ct)
    {
        var stored = await jobs.GetAsync(jobId, ct);
        if (stored is null || stored.DatacenterId != datacenterId)
            throw ApiException.NotFound(Messages.Jobs_NotFound);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (stored.Tool != ToolIds.Maintenance || !JobResume.CanResume(stored) || MaintenanceResume.Deserialize(stored.ResumeData) is not { } data)
        {
            // Refusal audited like the other resume refusals (below).
            var refusal = ApiException.InvalidState(JobResume.RanToEnd(stored) ? Messages.Jobs_Resume_RanToEnd : Messages.Maintenance_Resume_NotResumable);
            await audit.LogAsync(user, AuditActions.MaintenanceResume, AuditEntityTypes.Job, stored.Id, new AuditContext
            {
                EntityName = stored.Title, Datacenter = datacenter, OperationNumber = stored.OperationNumber, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_ResumeRefused), ToolIds.Maintenance, stored.Title, refusal.Message)
            });
            throw refusal;
        }
        if (await ResumeRefusalAsync(stored, ct) is { } tooLate)
        {
            // A more recent one on the same node, or too old: its original checks no longer hold (refusal audited like the others).
            var refusal = ApiException.InvalidState(ResumeRefusalText(tooLate));
            await audit.LogAsync(user, AuditActions.MaintenanceResume, AuditEntityTypes.Job, stored.Id, new AuditContext
            {
                EntityName = stored.Title, Datacenter = datacenter, OperationNumber = stored.OperationNumber, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_ResumeRefused), ToolIds.Maintenance, stored.Title, refusal.Message)
            });
            throw refusal;
        }
        if (data.Cluster is null)
            Validate(data.Node, data.Request);
        if (!maintenances.TryReserve(datacenter.Id))
            throw ApiException.Conflict(F(Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
        (ClusterRun Run, string Id)? resumed = null;
        try
        {
            if (maintenances.ActiveCluster(datacenter.Id) is { } cluster)
                throw ApiException.Conflict(F(Messages.ClusterUpdate_Running, datacenter.Name, cluster.Title));
            // Maintenance of the whole cluster: each server resumes where it was.
            if (data.Cluster is { Count: > 0 } servers)
            {
                var (clusterJob, clusterRun) = await ResumeClusterAsync(datacenter, stored, data, servers, user, ct);
                resumed = (clusterRun, stored.Id);
                return clusterJob;
            }
            if (maintenances.Active(datacenter.Id, data.Node) is { } running)
                throw ApiException.Conflict(F(Messages.Maintenance_AlreadyRunning, data.Node, running.Title));
            if (MaintenancePlanner.ConcurrencyCheck(data.Node, maintenances.TitlesIn(datacenter.Id)) is (MaintenanceCheckStatus.Blocking, var other))
                throw ApiException.Conflict(other);
            if (Busy(datacenter.Id) is { } busy)
                throw ApiException.Conflict(busy);

            var run = new MaintenanceRun(datacenter, data.Node, user, data.Request, data.Operations, data.UpdateMode, data.Parallelism) 
            {
                Firmware = data.Firmware, Kept = Keep(data.Guests),
                Major = data.MajorFrom is { } from && DistUpgradeRules.Next(DistUpgradeSystem.ProxmoxVe, from) is { } rule ? new MajorLaunch(rule, data.MajorKeep) : null,
                RestartPhase = MaintenancePlanner.MayShutGuestsDown(data.Operations)
            };
            // Job stored by an earlier version, without this last subtask: resumed as it was.
            if (run.RestartPhase && !JobResume.SamePhases(stored, () => Phases(run, _ => null).Select(p => p.Label)))
                run.RestartPhase = false;
            await RestoreAsync(run, stored, ct);
            // Never the old checks: redone before any action (unless the restart has already been sent, node off).
            var job = await jobs.ResumePhasesAsync(stored, datacenter, user, Phases(run, _ => null), MaintenanceResume.ChecksToRedo(stored, run.PowerSentAt is not null),
                () => Phases(run, _ => null));
            maintenances.Register(datacenter.Id, data.Node, job.Id, await NodeIdsAsync(datacenter, data.Node, CancellationToken.None));
            logger.LogInformation("Maintenance de {Node} sur {Datacenter} reprise par {User} (lancée par {Requester})", data.Node, datacenter.Name, user.Email,
                stored.RequestedBy);
            return job;
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status409Conflict)
        {
            await audit.LogAsync(user, AuditActions.MaintenanceResume, AuditEntityTypes.Job, stored.Id, new AuditContext
            {
                EntityName = stored.Title, Datacenter = datacenter, OperationNumber = stored.OperationNumber, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_ResumeRefused), ToolIds.Maintenance, stored.Title, ex.Message)
            });
            throw;
        }
        finally
        {
            maintenances.Release(datacenter.Id);
            // Cluster maintenance resumed: its checks take the reservation back, released first.
            resumed?.Run.JobId.TrySetResult(resumed.Value.Id);
        }
    }

    public async Task<string?> ResumeRefusalAsync(JobDto job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.Maintenance || !JobResume.CanResume(job) || MaintenanceResume.Deserialize(job.ResumeData) is not { } data)
            return null;
        var maxAge = TimeSpan.FromHours(Math.Max(1, settings.GetInteger(MaintenanceSettings.ResumeMaxHours)));
        return MaintenanceResume.ResumeRefusal(job, data, await NewerMaintenancesAsync(job, ct), maxAge, time.GetUtcNow());
    }

    private string ResumeRefusalText(string refusal) => refusal == MaintenanceResume.RefusedNewer
        ? Messages.Maintenance_Resume_Newer
        : F(Messages.Maintenance_Resume_Old, Math.Max(1, settings.GetInteger(MaintenanceSettings.ResumeMaxHours)));

    /// <summary>Datacenter maintenances launched after this job (the 30 most recent) and the nodes they target.</summary>
    private async Task<IReadOnlyList<(string Id, DateTimeOffset StartedAt, IReadOnlyCollection<string> Nodes)>> NewerMaintenancesAsync(JobDto job, CancellationToken ct)
    {
        var page = await jobs.SearchAsync(new JobQuery { Tool = ToolIds.Maintenance, DatacenterId = job.DatacenterId, From = job.StartedAt, PageSize = JobQuery.MaxPageSize }, ct);
        var newer = new List<(string, DateTimeOffset, IReadOnlyCollection<string>)>();
        foreach (var item in page.Items.Where(i => i.Id != job.Id && i.StartedAt > job.StartedAt).OrderByDescending(i => i.StartedAt).Take(30))
            if (await jobs.GetAsync(item.Id, ct) is { } other && MaintenanceResume.Deserialize(other.ResumeData) is { } otherData)
                newer.Add((other.Id, other.StartedAt, MaintenanceResume.NodesOf(otherData)));
        return newer;
    }

    /// <summary>
    ///     State left by the subtasks already done, read again for the resume: Ceph (present, earlier alerts without those of the maintenance),
    ///     noout set by it, HA maintenance found in place, shut down VMs to restart.
    /// </summary>
    private async Task RestoreAsync(MaintenanceRun run, JobDto stored, CancellationToken ct)
    {
        var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), await inventory.GetNodesAsync(run.Datacenter, ct), CephParts.Status, ct);
        run.Resumed = true;
        run.NooutSetByUs = MaintenanceResume.NooutSetByUs(stored)
                           // Stopped before knowing whether noout was set: the mark written before the order says it is its own.
                           || (pauseMarks is not null && MaintenanceResume.NooutOrdered(stored, await pauseMarks.NooutSetByWilcoAtAsync(run.Datacenter.Id, ct)));
        // noout set by this maintenance: Ceph was seen there, a failed read or "absent" leaves it unreadable.
        run.CephSeen = run.NooutSetByUs;
        run.SeeCeph(ceph);
        if (ceph.Installed)
            run.CephBaseline = MaintenanceResume.Baseline(MaintenancePlanner.Baseline(CephStatusParser.Checks(ceph.Status)));
        run.HaEnabledBefore = MaintenanceResume.HaEnabledByUs(stored, run.Node);
        run.HaMaintenanceKept = MaintenanceResume.HaMaintenanceKept(stored, run.Node);
        run.HaMaintenance = run.Operations.HasFlag(MaintenanceOperations.HaMaintenance) && !run.HaMaintenanceKept;
        foreach (var (vmId, name) in MaintenanceResume.ShutDown(stored))
            run.ShutDown[vmId] = name;
        // Noted before each shutdown: a VM shut down on an answer, or whose step was cut, is not in the steps.
        foreach (var noted in (await shutdowns.PendingAsync(run.Datacenter.Id, run.Node, ct)).Where(s => s.JobId == stored.Id))
            run.ShutDown.TryAdd(noted.VmId, noted.Name);
        if (!run.ShutDown.IsEmpty)
            run.RestartDue();
        // Restart or shutdown already sent: never sent again, the resume only waits for the node to come back.
        var stops = run.Operations.HasFlag(MaintenanceOperations.Shutdown);
        run.PowerSentAt = MaintenanceResume.PowerSentAt(stored, run.Node, stops);
        // Answer lost: the node itself says whether it stopped or restarted since the attempt.
        if (run.PowerSentAt is null && MaintenanceResume.PowerTriedAt(stored, run.Node, stops) is { } tried && await NodeAsync(run, ct) is { } node
            && MaintenanceResume.PowerWentThrough(tried, node.Online, node.UptimeSeconds, time.GetUtcNow()))
            run.PowerSentAt = tried;
        await RecordFinishedMovesAsync(run, stored, ct);
    }

    /// <summary>
    ///     Migrations launched before the interruption and finished without the job (API restarted while following them): the resume plan no longer
    ///     sees these VMs, gone from the node; they are recorded for the return, otherwise "Bring the VMs back" would forget them.
    /// </summary>
    private async Task RecordFinishedMovesAsync(MaintenanceRun run, JobDto stored, CancellationToken ct)
    {
        var launched = MaintenanceResume.LaunchedMoves(stored, run.Node);
        if (launched.Count == 0)
            return;
        inventory.Invalidate(run.Datacenter.Id);
        var all = await inventory.GetGuestsAsync(run.Datacenter, ct);
        var pending = (await evacuations.PendingAsync(run.Datacenter.Id, run.Node, ct)).Select(p => p.VmId).ToHashSet();
        foreach (var vmId in launched.Where(id => !pending.Contains(id)))
        {
            if (all.FirstOrDefault(g => g.VmId == vmId) is { } guest && !string.Equals(guest.Node, run.Node, StringComparison.Ordinal))
                await evacuations.AddAsync(run.Datacenter.Id, run.Node, vmId, guest.Node, stored.RequestedBy, ct, await FinishedMoveDisksAsync(run, stored, guest, ct),
                    new EvacuatedIdentity(guest.Name, await guests.GetCreatedAtAsync(run.Datacenter.Id, vmId, ct)));
        }
    }

    /// <summary>
    ///     Local disks copied elsewhere by a migration finished without the job, as a followed one would have noted them: read in the log of its
    ///     Proxmox task. Unreadable: none, the VM comes back with its disks where they are, and it is logged.
    /// </summary>
    private async Task<IReadOnlyList<EvacuatedDisk>> FinishedMoveDisksAsync(MaintenanceRun run, JobDto stored, GuestSummary guest, CancellationToken ct)
    {
        var task = stored.Steps.Select(s => JobRules.StepTask(stored, s)).LastOrDefault(t => t is { Type: "qmigrate" } && t.Node == run.Node
            && t.TargetId == guest.VmId.ToString(CultureInfo.InvariantCulture));
        if (task is null)
            return [];
        try
        {
            var log = await clients.CreateReader(run.Datacenter).GetAsync<List<PveTaskLogLine>>(
                $"nodes/{Uri.EscapeDataString(run.Node)}/tasks/{Uri.EscapeDataString(task.Upid)}/log",
                new Dictionary<string, string?> { ["limit"] = settings.GetInteger(MaintenanceSettings.TaskLogLines).ToString(CultureInfo.InvariantCulture) }, ct);
            return EvacuationDiskRules.Copied(log.Select(l => l.T ?? ""), await moves.DisksAsync(run.Datacenter, guest.VmId, ct));
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogWarning("Maintenance de {Node} : disques déplacés de {Guest} ({VmId}) illisibles, ils resteront où ils sont ({Message})", run.Node, guest.Name,
                guest.VmId, ex.Message);
            return [];
        }
    }

    // ============================================================================ steps

    /// <summary>Step that only says something (decision, nothing to do).</summary>
    private static JobStep Info(string label, string message) => new(label, async (context, _) =>
    {
        await context.ReportAsync(message);
        return null;
    });

    /// <summary>
    ///     Precondition of its subtask: never an update or a restart of a node that still holds a running VM.
    ///     A VM powered on: a question that names it: "Force stop" (then the node is read again), "Do not touch this node,
    ///     go to the next one" (step not run, nor the rest for the node, its VMs come back) or "Stop the maintenance". <c>beforeUpdate</c>:
    ///     only the step of the update phase says "not updated"; the other phases (restart, shutdown, firmwares) say "set aside".
    /// </summary>
    private JobStep EmptyNodeStep(MaintenanceRun run, bool beforeUpdate = false) =>
        new(F(Messages.Maintenance_Step_Empty, run.Node), async (context, token) =>
        {
            while (await RunningOnNodeAsync(run, token) is { Count: > 0 } left)
            {
                // "Migrate the VMs (retry)" only if at least one VM can leave; otherwise the reason is given (no endless rerun with 0 VMs).
                var canMigrate = await CanMigrateAsync(run, token);
                var movable = canMigrate ? await RetryItemsAsync(run, left, token) : [];
                if (canMigrate && movable.Count == 0)
                    await context.ReportAsync(Messages.Maintenance_NodeBusy_NoneMovable);
                // Gate taken when the question is displayed: the basis is the machine shown (name, markers, node), never the one holding the number
                // at click time (a VM recreated under this number during the wait, on any node, is never stopped).
                var gate = await guests.ConfirmShownAsync([.. left.Select(g => Shown(run, g.VmId, g.Name))], token, harmless: true, clicked: true);
                var answer = await context.AskAsync(new JobManualAction(F(Messages.Maintenance_NodeBusy_Ask, run.Node, GuestStopRules.BusyVms(left.Count), Names(left)))
                {
                    Choices = GuestStopRules.BusyNodeChoices(run.HasNextNode, movable.Count > 0)
                });
                if (answer == GuestStopRules.RetryMigration)
                {
                    await RetryMigrationAsync(run, movable, context, token);
                    continue;
                }

                if (answer == GuestStopRules.SkipNode)
                {
                    run.LeftAlone = true;
                    var skipped = GuestStopRules.SkippedText(run.Node, beforeUpdate);
                    await context.ReportAsync(skipped);
                    throw new JobStepSkippedException(skipped);
                }

                if (answer != GuestStopRules.ForceStop)
                {
                    await jobs.CancelAsync(context.JobId, run.User);
                    throw ApiException.InvalidState(F(Messages.Maintenance_NodeBusy_Stopped, run.Node, GuestStopRules.BusyVms(left.Count)));
                }

                // Only the VMs named in the question, judged against their identity taken at display time; without a marker or a readable task list,
                // the click counts as confirmation within the window counted from it (never a question that comes back endlessly).
                gate.Clicked();
                // Forced stop of each one still on the node (already stopped by hand: nothing to send); started again on return. The node is read again then.
                foreach (var guest in left)
                {
                    // Node read again after the click: a VM migrated (by hand, by HA) or deleted during the question no longer blocks, and is
                    // never stopped on its new node.
                    var current = await CurrentGuestAsync(run, guest.VmId, token);
                    if (current is null || !string.Equals(current.Node, run.Node, StringComparison.Ordinal))
                    {
                        await context.ReportAsync(F(Messages.Maintenance_NodeBusy_LeftNode, guest.Name, guest.VmId, run.Node));
                        continue;
                    }

                    // Recorded BEFORE the shutdown, like the "Shut down" step: a job cut off just after the forced stop does not leave the VM off and forgotten.
                    await RecordShutDownAsync(run, guest.VmId, guest.Name, context);
                    string? failure;
                    try
                    {
                        failure = current.IsStopped ? null : await TryStopAsync(run, guest.VmId, guest.Name, true, gate, context, token);
                    }
                    catch (MaintenanceGuestReplacedException ex)
                    {
                        await shutdowns.MarkRestartedAsync(run.Datacenter.Id, guest.VmId, CancellationToken.None);
                        await context.ReportAsync(ex.Message);
                        continue;
                    }

                    if (failure is not null)
                    {
                        await context.ReportAsync(F(Messages.Maintenance_Shutdown_TryFailed, 1, 1, failure));
                        continue;
                    }

                    await MarkShutDownAsync(run, guest.VmId, guest.Name);
                    run.RestartDue();
                    run.LeftRunning.TryRemove(guest.VmId, out _);
                }
            }

            var empty = F(Messages.Maintenance_EvacuationCheck_Empty, run.Node);
            await context.ReportAsync(empty);
            // VMs had stayed (incomplete evacuation, VM skipped) and have left since: the evacuation warning is no longer relevant.
            await context.LiftWarningsAsync(JobRules.NodeNotEmptyKind(run.Node), empty);
            return null;
        }) { Guard = true };

    /// <summary>Another cluster node is online and allowed: the VMs still there can be migrated (otherwise "Migrate the VMs" is not offered).</summary>
    private async Task<bool> CanMigrateAsync(MaintenanceRun run, CancellationToken ct)
    {
        var unavailable = MaintenancePlanner.WithExcluded(await maintenances.UnavailableTargetsAsync(run.Datacenter, run.Node, ct), run.Request.ExcludedNodes, run.Node);
        return (await inventory.GetNodesAsync(run.Datacenter, ct)).Any(n => n.Online && n.Name != run.Node && !unavailable.ContainsKey(n.Name));
    }

    /// <summary>VMs still running on the node that can leave (same targets and same rules as the plan: <see cref="Leaves" />).</summary>
    private async Task<IReadOnlyList<ToolItemDto>> RetryItemsAsync(MaintenanceRun run, IReadOnlyList<GuestSummary> left, CancellationToken ct)
    {
        var preview = await tools.PreviewEvacuationAsync(run.Datacenter.Id, run.Node, run.Request.ExcludedNodes, false, ct, run.Request.MoveAnywayVmIds);
        return [.. preview.Items.Where(i => left.Any(g => g.VmId == i.VmId) && i.Argument is not null && Leaves(i, run.Request))];
    }

    /// <summary>
    ///     "Migrate the VMs (retry)": the evacuation run again for the VMs still running on the node (same targets, same migration
    ///     steps as the plan, so same audits and same tries); a failure is reported, the node is read again and the question asked again.
    ///     One VM after the other in the context of the guard: only one question at a time, the guard title stays its own (the
    ///     real target is said), and each VM that left is recorded for "Bring the VMs back" as by the job.
    /// </summary>
    private async Task RetryMigrationAsync(MaintenanceRun run, IReadOnlyList<ToolItemDto> items, JobStepContext context, CancellationToken ct)
    {
        await context.ReportAsync(F(Messages.Maintenance_NodeBusy_Retrying, items.Count));
        context.KeepsLabel = true;
        try
        {
            foreach (var item in items)
            {
                try
                {
                    var step = MoveStep(run, item.VmId, $"{item.Name} ({item.VmId}) {run.Node} → {item.Argument}", item.Argument!, evacuate: true);
                    var upid = await step.Run!(context, ct);
                    // Last try failed: the step returns the task without throwing; followed to its end, the failure is reported and audited.
                    var task = upid is null ? null : await tracker.WaitAsync(upid, ct);
                    if (!GuestMoveRules.RetryMoved(task?.State))
                    {
                        var reason = task!.ExitStatus ?? "";
                        await context.ReportAsync(F(Messages.Maintenance_NodeBusy_RetryFailed, $"{item.Name} ({item.VmId})", reason));
                        await audit.LogAsync(run.User, AuditActions.Migrate, AuditEntityTypes.VirtualMachine, item.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                        {
                            EntityName = item.Name, Datacenter = run.Datacenter, Success = false, Upid = upid,
                            Detail = AuditDetail.Of(nameof(Messages.Maintenance_NodeBusy_RetryFailed), $"{item.Name} ({item.VmId})", reason)
                        });
                        continue;
                    }

                    if (step.OnSuccess is not null)
                        await step.OnSuccess(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await context.ReportAsync(F(Messages.Maintenance_NodeBusy_RetryFailed, $"{item.Name} ({item.VmId})", ex.Message));
                }
            }
        }
        finally
        {
            context.KeepsLabel = false;
        }
    }

    /// <summary>
    ///     Moving a VM, without duplicates: already gone (evacuation) or already back (return) → nothing to do; a migration that HA
    ///     is already running (HA maintenance, return to its preferred node) is awaited; otherwise, audited migration, followed to its true end.
    ///     <c>anyway</c>: migrated without the plan reserve (VM tried in its turn, its room already read again under the ceiling of the question).
    /// </summary>
    private JobStep MoveStep(MaintenanceRun run, int vmId, string label, string target, bool evacuate, string? refusal = null, bool anyway = false)
    {
        var step = moves.Move(run.Datacenter, run.User, run.Node, vmId, label, target, evacuate,
            moveAnyway: anyway || (evacuate ? run.Request.MoveAnywayVmIds.Contains(vmId) : run.Request.ReturnAnywayVmIds.Contains(vmId)),
            whenStuck: evacuate ? (context, guest, tried, refusal, failed, token) => AskStuckAsync(run, context, guest, tried, refusal, failed, token) : null,
            localDiskParallelism: evacuate ? LocalDiskParallelism(run.Request) : 0, arrivals: run.Request.ArrivalStorages, refusal: refusal,
            retarget: evacuate ? (guest, planned, token) => RetargetAsync(run, guest, planned, token) : null,
            sameGuest: (context, token) => StillOursAsync(run, vmId, evacuate, context, token));
        // Evacuation skipped: the VM stays on the node by choice, the HA maintenance guard does not move it again.
        return evacuate && step.Pass is { } pass ? step with { Pass = pass.Noting(() => run.Stays[vmId] = label) } : step;
    }

    /// <summary>
    ///     Migration refused only for RAM although the plan announced it possible (the RAM moved): the wizard question, asked in
    ///     the waiting step ("Continue and move it anyway", "… and shut it down during the update", "Stop the update"),
    ///     then the choice carried out; "stop" interrupts the job (nothing is updated or restarted).
    /// </summary>
    private async Task<MoveStuckAnswer> AskStuckAsync(MaintenanceRun run, JobStepContext context, GuestSummary guest, IReadOnlyCollection<string> tried,
        string refusal, bool failed, CancellationToken ct)
    {
        // HA service in error: no longer just a warning, the HA question (remove from HA and migrate, shut it down, ignore, stop).
        if (failed && HaRepairRules.IsHaQuestion(refusal, guest.HaState))
            return await AskHaErrorAsync(run, context, guest, tried, ct);

        // RAM refusal from a target: RAM read again, the next node that has room (same reserve, unavailable nodes excluded) takes the VM on its own.
        // Migration failed after its tries: the question directly, without offering the node that just failed.
        if (MaintenanceStuckRules.ElsewhereAlone(failed, tried.Count) && await NextTargetAsync(run, guest, tried, ct) is { } next)
        {
            await context.ReportAsync(F(Messages.Maintenance_Evacuate_NextTarget, next, ObjectList.Block(tried)));
            return new MoveStuckAnswer(MoveStuckChoice.Elsewhere, next);
        }

        // The freest host at this moment (reserve ignored): moving it anyway is only offered if it holds the VM.
        var preview = await tools.PreviewEvacuationAsync(run.Datacenter.Id, run.Node, MaintenanceStuckRules.ForceExcluded(run.Request.ExcludedNodes, tried, failed), false,
            ct, [guest.VmId]);
        var force = preview.Items.FirstOrDefault(i => i.VmId == guest.VmId) is { Applicable: true } item ? item.Argument : null;
        // Snapshot taken since the checks, on a disk that cannot send it: read again, named, and deleted if the person says so.
        var held = failed ? await SnapshotsHoldingAsync(run, guest, ct) : [];
        if (held.Count > 0)
        {
            try
            {
                await LeavesWithoutAsync(run, guest.VmId, held, tried.Last(), ct);
            }
            catch (ApiException refused)
            {
                // Deleting them would not let it leave: not offered, the real reason is said.
                held = [];
                refusal = Sentence(refused.Message);
            }
        }

        var name = $"{guest.Name} ({guest.VmId})";
        var answer = await context.AskAsync(StuckQuestion(name, run.Node,
            held.Count > 0 ? Sentence(F(Messages.Tool_Evacuate_Snapshots, ObjectList.Block(held))) : refusal, force, run.Operations.HasFlag(MaintenanceOperations.Update), held.Count > 0));
        if (answer == MaintenanceBlockerRules.DeleteSnapshots && held.Count > 0)
        {
            var target = tried.Last();
            var upid = await DeleteBlockingSnapshotsAsync(run, guest.VmId, guest.Name, held, target, ct);
            if (await tracker.WaitAsync(upid!, ct) is { State: not TaskState.Ok } last)
                throw ApiException.InvalidState(last.ExitStatus ?? held[^1]);
            await context.ReportAsync(F(Messages.Maintenance_Stuck_AnsweredSnapshots, name, target));
            return new MoveStuckAnswer(MoveStuckChoice.SnapshotsDeleted);
        }

        return await AnsweredAsync(run, context, guest, answer, force, ct);
    }

    /// <summary>The snapshots that alone keep a VM on its node, read again; none if it stays for another reason.</summary>
    private async Task<IReadOnlyList<string>> SnapshotsHoldingAsync(MaintenanceRun run, GuestSummary guest, CancellationToken ct) =>
        (await tools.PreviewEvacuationAsync(run.Datacenter.Id, run.Node, run.Request.ExcludedNodes, false, ct, [guest.VmId])).Items
            .FirstOrDefault(i => i.VmId == guest.VmId && HeldBySnapshots(i))?.Snapshots ?? [];

    /// <summary>
    ///     Question for a VM refused because its HA service is in error, reason in French: "Take the VM out of HA and migrate it" (resource
    ///     removed, options kept; the migration runs live to the same target, then the VM goes back under HA on its arrival node),
    ///     "Shut it down", then ignore or stop. Job resume: the step starts again and the question is asked again.
    /// </summary>
    private async Task<MoveStuckAnswer> AskHaErrorAsync(MaintenanceRun run, JobStepContext context, GuestSummary guest, IReadOnlyCollection<string> tried,
        CancellationToken ct)
    {
        var name = $"{guest.Name} ({guest.VmId})";
        var answer = await context.AskAsync(new JobManualAction(MaintenanceStuckRules.Instruction(name, run.Node, HaRepairRules.Reason))
        {
            Choices = HaRepairRules.Choices(run.Operations.HasFlag(MaintenanceOperations.Update)),
            ChoiceRoles = new Dictionary<string, string>(StringComparer.Ordinal) { [HaRepairRules.LeaveAndMove] = UserRoles.HaVm }
        });
        if (answer != HaRepairRules.LeaveAndMove)
            return await AnsweredAsync(run, context, guest, answer, null, ct);
        var options = await guests.TakeOutOfHaAsync(run.Datacenter.Id, guest.VmId, run.User, ct);
        await context.ReportAsync(F(Messages.Maintenance_HaError_Left, name, ObjectList.Block(tried)));
        return new MoveStuckAnswer(MoveStuckChoice.LeftHa, HaBack: options);
    }

    /// <summary>Choice of the question carried out (move anyway, shut down, ignore; otherwise the job stops).</summary>
    private async Task<MoveStuckAnswer> AnsweredAsync(MaintenanceRun run, JobStepContext context, GuestSummary guest, string answer, string? force,
        CancellationToken ct)
    {
        switch (answer)
        {
            case MaintenanceStuckRules.Move when force is not null:
                return new MoveStuckAnswer(MoveStuckChoice.MoveAnyway, force);
            case MaintenanceStuckRules.Shutdown:
            {
                // Shut down cleanly, like the VMs chosen before launching; "Bring back" restarts it.
                await RecordShutDownAsync(run, guest.VmId, guest.Name, context);
                run.RestartDue();
                var shutdown = await guests.PowerAsync(run.Datacenter.Id, guest.VmId, PowerAction.Shutdown, run.User, ct);
                if (shutdown.Upid is { } upid)
                {
                    await tracker.WaitAsync(upid, ct);
                    await context.KeepTaskLogAsync(upid);
                }

                if (!await WaitStoppedAsync(run.Datacenter.Id, guest.VmId, ct))
                    throw ApiException.InvalidState(F(Messages.Maintenance_Stuck_ShutdownFailed, guest.Name));
                await MarkShutDownAsync(run, guest.VmId, guest.Name);
                return new MoveStuckAnswer(MoveStuckChoice.ShutDown);
            }
            case MaintenanceStuckRules.Ignore:
                // Ignored: running on the node, the maintenance continues without it; the HA maintenance guard does not move it.
                run.UpdateRequest(r => r with { RunningStayVmIds = [.. r.RunningStayVmIds, guest.VmId] });
                run.Stays[guest.VmId] = $"{guest.Name} ({guest.VmId})";
                await context.ReportAsync(F(Messages.Maintenance_Stuck_AnsweredIgnore, $"{guest.Name} ({guest.VmId})", run.Node));
                return new MoveStuckAnswer(MoveStuckChoice.Ignore);
            default:
                await jobs.CancelAsync(context.JobId, run.User);
                throw ApiException.InvalidState(MaintenanceStuckRules.StoppedText(guest.Name, run.Node, run.Operations.HasFlag(MaintenanceOperations.Update)));
        }
    }

    /// <summary>
    ///     Next node that has room for the VM (<see cref="EvacuationRetry.NextTarget" />): RAM read again, maintenance reserve, neither a
    ///     node already refused, nor a node in maintenance or excluded. null: none.
    /// </summary>
    private async Task<string?> NextTargetAsync(MaintenanceRun run, GuestSummary guest, IReadOnlyCollection<string> tried, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var plan = await guests.GetMigrationPlanAsync(run.Datacenter.Id, guest.VmId, ct);
        var unavailable = MaintenancePlanner.WithExcluded(await maintenances.UnavailableTargetsAsync(run.Datacenter, run.Node, ct), run.Request.ExcludedNodes,
            run.Node);
        return EvacuationRetry.NextTarget(plan.Candidates, plan.SourceNode, tried, [.. unavailable.Keys], MemoryBudget.Need(plan.GuestMemUsed, plan.GuestMemMax),
            settings.MaintenanceReserve(run.Datacenter));
    }

    /// <summary>
    ///     Target read again just before an evacuation migration (<see cref="EvacuationReeval.Retarget" />): node RAM read right then, running
    ///     migrations counted, maintenance reserve; the chosen node is reserved until the end of the step. null: the plan target.
    /// </summary>
    private async Task<EvacuationTarget?> RetargetAsync(MaintenanceRun run, GuestSummary guest, string planned, CancellationToken ct)
    {
        var (plan, unavailable, need) = await FreshPlacementAsync(run, guest.VmId, ct);
        lock (run.Arriving)
        {
            var node = EvacuationReeval.Retarget(plan.Candidates, plan.SourceNode, planned, unavailable, ArrivingByNode(run, guest.VmId), need,
                settings.MaintenanceReserve(run.Datacenter));
            if (node is null)
                return null;
            run.Arriving[guest.VmId] = (node, need);
            if (node != planned)
                logger.LogInformation("Maintenance de {Node} : {Guest} part vers {Target} au lieu de {Planned} (RAM relue)", run.Node, guest.Name, node, planned);
            return new EvacuationTarget(node, () =>
            {
                lock (run.Arriving)
                    run.Arriving.Remove(guest.VmId);
            });
        }
    }

    /// <summary>Migration constraints and node RAM read again right then, unavailable nodes (maintenance, excluded) and VM RAM.</summary>
    private async Task<(MigrationPlanDto Plan, IReadOnlyCollection<string> Unavailable, long Need)> FreshPlacementAsync(MaintenanceRun run, int vmId,
        CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        var plan = await guests.GetMigrationPlanAsync(run.Datacenter.Id, vmId, ct);
        var unavailable = MaintenancePlanner.WithExcluded(await maintenances.UnavailableTargetsAsync(run.Datacenter, run.Node, ct), run.Request.ExcludedNodes,
            run.Node);
        return (plan, [.. unavailable.Keys], MemoryBudget.Need(plan.GuestMemUsed, plan.GuestMemMax));
    }

    /// <summary>RAM in transit per arrival node, without the VM itself; to be read under the lock of <see cref="MaintenanceRun.Arriving" />.</summary>
    private static Dictionary<string, long> ArrivingByNode(MaintenanceRun run, int vmId) =>
        run.Arriving.Where(a => a.Key != vmId).GroupBy(a => a.Value.Node, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.Value.Need), StringComparer.Ordinal);

    /// <summary>VMs of the node that may be running, paused and "unknown" included: its stop would cut them.</summary>
    private async Task<List<GuestSummary>> RunningOnNodeAsync(MaintenanceRun run, CancellationToken ct)
    {
        inventory.Invalidate(run.Datacenter.Id);
        return (await inventory.GetGuestsAsync(run.Datacenter, ct)).Where(g => g.Node == run.Node && g is { IsStopped: false, IsTemplate: false })
            .OrderBy(g => g.VmId).ToList();
    }

    /// <summary>VM read again at the source (current node and state); null if it no longer exists.</summary>
    private async Task<GuestSummary?> CurrentGuestAsync(MaintenanceRun run, int vmId, CancellationToken ct)
    {
        try
        {
            return (await inventory.FindFreshGuestAsync(run.Datacenter.Id, vmId, ct)).Guest;
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            return null;
        }
    }

    /// <summary>A VM that may run without being seen running has its state said.</summary>
    private static string Names(IEnumerable<GuestSummary> guests) =>
        string.Join(", ", guests.Select(g => !g.IsStopped && !g.IsRunning ? $"{g.Name} ({g.VmId}, {GuestFacts.StatusLabel(g.Status)})" : $"{g.Name} ({g.VmId})"));

    /// <summary>
    ///     Node read again at the source, without emptying the datacenter inventory on each try; emptied once when the node state changes
    ///     (<see cref="NodeReturnRules.InventoryStale" />); null if it is not readable (restart of the entry node…).
    /// </summary>
    private async Task<NodeSummary?> NodeAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            var node = await inventory.FindFreshNodeAsync(run.Datacenter, run.Node, ct);
            if (NodeReturnRules.InventoryStale(run.ProbedOnline, node?.Online))
                inventory.Invalidate(run.Datacenter.Id);
            run.ProbedOnline = node?.Online ?? run.ProbedOnline;
            return node;
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Maintenance de {Node} : état du cluster illisible ({Message})", run.Node, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Waits for a condition to be true, re-reading it at a configurable interval ("maintenance.attente.intervalle"); the progress is
    ///     shown on the step. A failed read (node rebooting…) counts as "not yet". Beyond the delay, the step fails;
    ///     an interruption of the job stops it at once (nothing is being written during a wait).
    /// </summary>
    private Task WaitAsync(JobStepContext context, TimeSpan limit, string timeout, Func<CancellationToken, Task<(bool Done, string Message)>> probe,
        CancellationToken stepToken, bool reportDone = true, WaitDeadline? clock = null, string? node = null) =>
        waiter.WaitAsync(context, limit, timeout, probe, stepToken, reportDone, clock, node);

    /// <summary>Waiting state of a Ceph read that Proxmox could not serve (node restarting).</summary>
    private string ProxmoxWaiting(string? node) => waiter.Waiting(node);

    private async Task<IReadOnlyList<PackageUpdateDto>> PackagesAsync(MaintenanceRun run, CancellationToken ct) =>
        [.. ((await tools.UpdatesAsync(run.Datacenter.Id, ct)).FirstOrDefault(u => u.Node == run.Node)?.Packages ?? [])
            .Where(p => run.Request.Packages.Count == 0 || run.Request.Packages.Contains(p.Package))];

    /// <summary>apt update (package list read again after the update); optional privilege: its absence is reported, without failure.</summary>
    private async Task<string?> RefreshPackagesAsync(MaintenanceRun run, CancellationToken ct)
    {
        try
        {
            var result = await tools.RefreshUpdatesAsync(run.Datacenter.Id, run.Node, run.User, ct);
            if (result.Upid is { } upid)
                await tracker.WaitAsync(upid, ct);
            return null;
        }
        catch (ApiException ex)
        {
            return F(Messages.Maintenance_PackagesNotRefreshed, ex.Message);
        }
    }

    /// <summary>
    ///     Installed packages of the node read again after its update: the fixed vulnerability leaves the reports right away, as on a VM. A reading
    ///     that fails changes nothing in the job: the next scheduled one takes care of it.
    /// </summary>
    private async Task RereadSoftwareAsync(MaintenanceRun run, CancellationToken ct)
    {
        if (hostSoftware is null)
            return;
        try
        {
            await hostSoftware.ReadAsync(run.Datacenter, [run.Node], ct);
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException or HttpRequestException or TimeoutException)
        {
            logger.LogInformation("Mise à jour de {Node} : paquets installés non relus à la fin ({Message})", run.Node, ex.Message);
        }
    }

    private static string PackagesText(IReadOnlyList<PackageUpdateDto> packages, bool before)
    {
        if (packages.Count == 0)
            return before ? Messages.Maintenance_Packages_NoneBefore : Messages.Maintenance_Packages_NoneAfter;
        var names = string.Join(", ", packages.Take(12).Select(p => p.Package)) + (packages.Count > 12 ? $" … (+{packages.Count - 12})" : "");
        return F(before ? Messages.Maintenance_Packages_Before : Messages.Maintenance_Packages_After, packages.Count,
            names);
    }

    /// <summary>Reading of the quorum / Ceph guard: verdict, message, and what the wait compares.</summary>
    private sealed record GuardCheck(MaintenanceCheckStatus Status, string Message, GuardReading Reading);

    /// <summary>Preview readings, shared by the job checks.</summary>
    private sealed record MaintenanceSurvey(
        DatacenterRecord Datacenter,
        NodeSummary Node,
        IReadOnlyList<NodeSummary> Nodes,
        IReadOnlyList<GuestSummary> OnNode,
        ToolPreviewDto? Evacuation,
        ToolPreviewDto Returning,
        IReadOnlyDictionary<int, EvacuationRecord> Pending,
        QuorumDto Quorum,
        CephSnapshot Ceph,
        IReadOnlyList<string> Backups,
        NodeUpdatesDto? Updates,
        IReadOnlyList<MaintenanceUpdateModeDto> Modes,
        MaintenanceOperations Operations,
        IReadOnlyList<string> Adjustments,
        MaintenanceRequest Request,
        int Parallelism,
        IReadOnlyDictionary<string, string> OtherMaintenances,
        IReadOnlyDictionary<string, string> Unavailable,
        IReadOnlyList<GuestSummary> All,
        bool HaMaintenanceAlready)
    {
        /// <summary>The application SSH key exists: HA maintenance (and update, if chosen) through it.</summary>
        public bool SshReady { get; init; }

        /// <summary>Why some packages alone cannot be updated on this node (<see cref="MaintenancePreviewDto.PackagesBlocked" />).</summary>
        public string? PackagesBlocked { get; init; }

        /// <summary>Online nodes where no VM can start (KVM unavailable): never targets, reported in the checks.</summary>
        public IReadOnlySet<string> NoKvm { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Verdict of "Back up the host" (null: not in the plan).</summary>
        public MaintenanceHostBackupDto? HostBackup { get; init; }

        /// <summary>Ceph's answer to stopping the node daemons ("ok-to-stop"); null: not asked (the node does not stop, no Ceph, setting off).</summary>
        public CephStopReading? CephStop { get; init; }

        /// <summary>Reading done in the job of this node: its own maintenance is not "another one running".</summary>
        public bool InOwnJob { get; init; }

        /// <summary>"Zone by zone": the servers of this node's group, recorded in maintenance by the same job, are not "another one running".</summary>
        public IReadOnlyCollection<string>? OwnGroup { get; init; }

        /// <summary>
        ///     VMs already shut down by a maintenance of this node and still stopped (this pass, the resume, open rows of maintenance_shutdowns):
        ///     counted in "Shut down during the maintenance" of the job checks.
        /// </summary>
        public IReadOnlyDictionary<int, string> AlreadyShutDown { get; init; } = new Dictionary<int, string>();

        /// <summary>Backups that will run during the maintenance (set horizon): those of the node will be paused.</summary>
        public IReadOnlyList<BackupJobDto> PlannedBackups { get; init; } = [];

        /// <summary>Active backups that touch the VMs of the node, without horizon (crossed with the time of a schedule).</summary>
        public IReadOnlyList<BackupJobDto> BackupJobs { get; init; } = [];

        /// <summary>Per VM to bring back: what happens to its evacuated disks (sent back to their original storage, or left).</summary>
        public IReadOnlyDictionary<int, IReadOnlyList<EvacuatedDiskPlan>> ReturnDisks { get; init; } = new Dictionary<int, IReadOnlyList<EvacuatedDiskPlan>>();

        /// <summary>HA shutdown policy of the datacenter, null if unreadable.</summary>
        public string? HaShutdownPolicy { get; init; }

        /// <summary>Firmware maintenance ("Empty then update"): the packages are not updated.</summary>
        public bool Firmware { get; init; }

        /// <summary>Token rights on the paths of the planned steps (<see cref="MaintenanceFrictionRules.RightsPaths" />); null: unreadable.</summary>
        public IReadOnlyDictionary<string, IReadOnlySet<string>>? Rights { get; init; }

        /// <summary>Reason of the failed rights reading.</summary>
        public string? RightsError { get; init; }

        /// <summary>Network change waiting on a node about to stop (<see cref="PendingNetworkRules" />): the reason to refuse; null: nothing waits, or the node does not stop.</summary>
        public string? PendingNetwork { get; init; }

        /// <summary>Hardware console (iDRAC, iLO, IPMI) entered on the node page.</summary>
        public bool ConsoleSet { get; init; }

        /// <summary>Windows VMs of the node where an update launched by wilco is running.</summary>
        public IReadOnlyList<string> WindowsUpdating { get; init; } = [];

        /// <summary>Leftover locks on the VMs of the node (without a task holding them).</summary>
        public IReadOnlyList<MaintenanceLockDto> StaleLocks { get; init; } = [];
        /// <summary>noout set by an unfinished maintenance of this node and never removed: "Check" removes it; otherwise it stays as is.</summary>
        public bool NooutLeftByUs { get; init; }

        /// <summary>Member node: its "Your nodes" checks; null for the whole datacenter.</summary>
        public NodeMaintenanceLimit? Limit { get; init; }
    }

    /// <summary>State shared by the subtasks of a maintenance (what the first ones did, what the next ones undo).</summary>
    private sealed class MaintenanceRun(
        DatacenterRecord datacenter,
        string node,
        AppUser user,
        MaintenanceRequest request,
        MaintenanceOperations operations,
        MaintenanceUpdateMode updateMode,
        int parallelism)
    {
        public DatacenterRecord Datacenter { get; } = datacenter;
        public string Node { get; } = node;
        public AppUser User { get; } = user;

        /// <summary>Member node: its limit, checked again by the job checks; null for the whole datacenter.</summary>
        public NodeMaintenanceLimit? Limit { get; init; }

        /// <summary>
        ///     Maintenance request, completed by the answers to the "VM that cannot leave" question asked during the checks
        ///     (VMs moved anyway, VMs shut down); read in turn by the evacuation.
        /// </summary>
        public MaintenanceRequest Request => _Request.Value;

        private readonly LockedValue<MaintenanceRequest> _Request = new(request);

        /// <summary>Completes the request under lock: two answers given at the same time (parallel migrations) do not erase each other.</summary>
        public void UpdateRequest(Func<MaintenanceRequest, MaintenanceRequest> change) => _Request.Update(change);

        /// <summary>Maintenance actions; "Bring back" is added when a VM is shut down by choice (it has to be started again).</summary>
        public MaintenanceOperations Operations { get; set; } = operations;

        /// <summary>Actions planned at launch: the subtasks of the job, which never change afterwards.</summary>
        public MaintenanceOperations Planned { get; } = operations;

        /// <summary>
        ///     "Bring back" was asked (or announced by the preview). Otherwise it only starts the VMs that the maintenance shut down: those it moved
        ///     stay where they are.
        /// </summary>
        public bool ReturnAsked { get; init; } = operations.HasFlag(MaintenanceOperations.Return);

        /// <summary>Last subtask kept for the VMs that would be shut down on an answer although "Bring back" is not planned; skipped if there are none.</summary>
        public bool RestartPhase { get; set; }

        /// <summary>A VM has just been shut down by the maintenance: started again at the end, unless the node itself is shut down (power-on has its own sequence).</summary>
        public void RestartDue()
        {
            if (!Planned.HasFlag(MaintenanceOperations.Shutdown))
                Operations |= MaintenanceOperations.Return;
        }

        public MaintenanceUpdateMode UpdateMode { get; } = updateMode;
        public int Parallelism { get; } = parallelism;

        /// <summary>
        ///     Evacuation migrations started and not finished (VM → arrival node, RAM): their RAM is not yet read on their node, the target
        ///     read again for another migration counts it. Read and completed under its own lock.
        /// </summary>
        public Dictionary<int, (string Node, long Need)> Arriving { get; } = [];

        /// <summary>Ceph according to the last reading: present, absent (proven) or unreadable, never taken as absent.</summary>
        public CephPresence Ceph { get; set; }

        /// <summary>Ceph seen there during the maintenance: a later "absent" reading leaves it unreadable.</summary>
        public bool CephSeen { get; set; }

        /// <summary>"Continue without the Ceph guards" chosen while Ceph remained unreadable.</summary>
        public bool CephWaived { get; set; }

        /// <summary>Ceph guards required: noout, guard before stopping the node, "Ceph healthy".</summary>
        public bool CephGuarded => CephPresenceRules.Guarded(Ceph, CephWaived);

        /// <summary>Records a Ceph reading (core <see cref="CephPresenceRules.Of" />).</summary>
        public void SeeCeph(CephSnapshot snapshot)
        {
            Ceph = CephPresenceRules.After(Ceph, snapshot.Installed, snapshot.Error, CephSeen);
            CephSeen |= snapshot.Installed;
        }

        /// <summary>Failed send of the restart or shutdown: the guard passed before no longer holds, it is read again before any new send.</summary>
        public bool GuardStale { get; set; }

        /// <summary>Last answer from Ceph read by the guard before stopping the node ("ok-to-stop"): the MDS failover uses it; null: not asked.</summary>
        public CephStopReading? CephStop { get; set; }

        /// <summary>Ceph's answer read at the preview: without an MDS in the cluster, the MDS failover step is not in the plan; null: not read (step kept).</summary>
        public CephStopReading? SurveyCephStop { get; init; }

        /// <summary>
        ///     Ceph as the launch reading saw it: taken over only if the job checks could not read anything (never "absent"
        ///     by default); null: resume, or server of "The whole cluster" (its reading is the one of its checks).
        /// </summary>
        public CephSnapshot? SurveyCeph { get; init; }

        /// <summary>Ceph alerts from before the maintenance: the final check only waits for the new ones to disappear.</summary>
        public IReadOnlySet<string> CephBaseline { get; set; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>noout set by this maintenance (already set before: left at the end).</summary>
        public bool NooutSetByUs { get; set; }

        /// <summary>noout asked to be set by hand (token without the privilege): "Done" counts as noout set by this maintenance.</summary>
        public bool NooutByHand { get; set; }

        /// <summary>HA maintenance set by this maintenance (observed or confirmed): "Leave maintenance" lifts it.</summary>
        public bool HaMaintenance { get; set; }

        /// <summary>Leaving HA maintenance done by this job (observed or "Done", not skipped): the return waits for HA to see the node online.</summary>
        public bool HaExited { get; set; }

        /// <summary>Resume: the node HA maintenance was set by this job before its interruption; found in place, it remains its own.</summary>
        public bool HaEnabledBefore { get; set; }

        /// <summary>The node was already in HA maintenance before "Put in maintenance": it is left at the end.</summary>
        public bool HaMaintenanceKept { get; set; }

        /// <summary>VMs shut down during the maintenance, to restart when bringing back.</summary>
        public ConcurrentDictionary<int, string> ShutDown { get; } = new();

        /// <summary>VMs that would not stop, left running at a person's request: the "empty node" check finds them again.</summary>
        public ConcurrentDictionary<int, string> LeftRunning { get; } = new();

        /// <summary>Machines of the launch, kept with the job: compared before each stop, move and start; null: job launched before.</summary>
        public KeptGuests? Kept { get; init; }

        /// <summary>
        ///     Machines that the launch did not know: identity gates of the VMs the maintenance will shut down or move, taken at the plan (name seen, stable markers) and passed again before each
        ///     shutdown try (TryStopAsync).
        /// </summary>
        public ConcurrentDictionary<int, IGuestGate> StopGates { get; } = new();

        /// <summary>Numbers taken over by another machine since the plan: neither stopped nor started again by the maintenance.</summary>
        public ConcurrentDictionary<int, string> NotOurs { get; } = new();

        /// <summary>
        ///     Running VMs left on the node by choice: kept on its local disk ("Move only"), or its move skipped;
        ///     the HA maintenance guard does not move them (<see cref="Wilco.Api.Proxmox.HaLeftRules" />).
        /// </summary>
        public ConcurrentDictionary<int, string> Stays { get; } = new();

        /// <summary>VMs under HA with no node allowed for wilco (restricted HA group, Proxmox refusal): handed to HA maintenance, as before.</summary>
        public ConcurrentDictionary<int, string> LeftToHa { get; } = new();

        /// <summary>"Do not touch this node": no update, no restart, no check; its VMs come back.</summary>
        public bool LeftAlone { get; set; }

        /// <summary>Another node is maintained after this one (cluster maintenance): without it, "go to the next one" is not offered.</summary>
        public bool HasNextNode { get; init; }

        /// <summary>Node uptime just before its restart (in seconds): a smaller uptime says it has restarted.</summary>
        public long UptimeBefore { get; set; }

        /// <summary>Node probe taken just before the shutdown or restart request (see <see cref="NodeStopWatch" />).</summary>
        public NodeStopWatch? Watch { get; set; }

        /// <summary>
        ///     The shutdown or restart of the node is proven (probe silent several times in a row, or shorter uptime): only then
        ///     can "answers ping", "interface reachable" and "back in the cluster" pass.
        /// </summary>
        public bool StopConfirmed { get; set; }

        /// <summary>Last node state read by <see cref="NodeAsync" /> (online or not): the inventory is only emptied when it changes.</summary>
        public bool? ProbedOnline { get; set; }

        /// <summary>Resume (<see cref="RestoreAsync" />): the redone checks do not take for "from before" what the maintenance caused.</summary>
        public bool Resumed { get; set; }

        /// <summary>Resume: time at which the restart or shutdown of the node had been sent (never sent again), null otherwise.</summary>
        public DateTimeOffset? PowerSentAt { get; set; }

        /// <summary>Pending package that needs a restart of the node (<see cref="PackageListRules.NeedsRestart" />), read before the update.</summary>
        public string? RestartPackage { get; set; }

        /// <summary>Update stopped on unreachable repositories, nothing installed: "Skip" continues without a restart.</summary>
        public bool NothingInstalled { get; set; }

        /// <summary>Used RAM of the node read before the evacuation; 0: not read (resume, no evacuation).</summary>
        public long MemUsedBefore { get; set; }

        /// <summary>"Pin and restart": "card:name" cards pinned just before the restart; empty: ordinary maintenance.</summary>
        public IReadOnlyList<string> NicPins { get; set; } = [];

        /// <summary>Bridges and bonds that referenced each card before its pinning ("card:name" → interfaces), read again after the restart.</summary>
        public Dictionary<string, IReadOnlyList<NicPinHolder>> NicPinHolders { get; } = new(StringComparer.Ordinal);

        /// <summary>Pinning cancelled (rollback done, node not restarted): the reason, which stops the job once the VMs are back.</summary>
        public string? NicPinStopped { get; set; }

        /// <summary>Firmwares updated through the management card instead of the packages ("Empty then update"); null: packages.</summary>
        public FirmwareUpdateRequest? Firmware { get; init; }

        /// <summary>Major version upgrade ("Upgrade to 9") instead of the package update; null otherwise.</summary>
        public MajorLaunch? Major { get; init; }

        /// <summary>VMs that leave according to the launch preview (proposed target): weight of the evacuation and the return in the bar; 0: unknown.</summary>
        public int ExpectedMoves { get; init; }

        /// <summary>VMs that "Bring back" brings back according to the launch preview (<see cref="MaintenancePlanner.ExpectedReturns" />); 0: unknown.</summary>
        public int ExpectedReturns { get; init; }

        /// <summary>Firmware update prepared by "Update" (null before, or after a resume).</summary>
        public FirmwarePlan? FirmwarePlan { get; set; }

        /// <summary>Card tasks waiting for the host restart.</summary>
        public ConcurrentQueue<string> FirmwarePending { get; } = new();
    }
}
