using Entities.Settings;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface IToolsService
{
    /// <summary>What the tool would do, VM by VM (nothing is changed).</summary>
    /// <remarks>
    ///     <paramref name="haMaintenance" />: evacuation preceded by the node's HA maintenance (notes, VMs under HA ticked by default: HA
    ///     moves them itself, their step waits for its migration).
    /// </remarks>
    Task<ToolPreviewDto> PreviewAsync(string datacenterId, string tool, string? choice, bool option, bool haMaintenance, CancellationToken ct);

    /// <summary>Preview of "Bring back" on <paramref name="node" />, with the VMs brought back anyway (reserve ignored, physical RAM
    /// respected).</summary>
    Task<ToolPreviewDto> PreviewReturnAsync(string datacenterId, string node, IReadOnlyCollection<int> returnAnyway, CancellationToken ct);

    /// <summary>
    ///     Evacuation of a node for the maintenance wizard (stopped VMs included), without the nodes the person excluded from the plan
    ///     : they receive nothing, what no longer fits stays where it is with its reason. <paramref name="reuseReads" />: the
    ///     migration constraints read recently are reused (preview recomputed after a click); otherwise read again (launch).
    /// </summary>
    Task<ToolPreviewDto> PreviewEvacuationAsync(string datacenterId, string node, IReadOnlyCollection<string> excluded, bool reuseReads, CancellationToken ct,
        IReadOnlyCollection<int>? moveAnyway = null);

    /// <summary>Runs the tool on the selected items: a background job, one audited step per VM.</summary>
    Task<JobDto> ApplyAsync(string datacenterId, string tool, ToolApplyRequest request, AppUser user, CancellationToken ct);

    /// <summary>VMs that left their node for a maintenance and have not been brought back yet (page of a VM, "Evacuated" tile of the
    /// Inventory).</summary>
    Task<IReadOnlyList<EvacuatedGuestDto>> EvacuatedAsync(string datacenterId, CancellationToken ct);

    Task<CapacityReportDto> CapacityAsync(string datacenterId, CancellationToken ct);
    Task<IReadOnlyList<NodeUpdatesDto>> UpdatesAsync(string datacenterId, CancellationToken ct);
    Task<OperationResult> RefreshUpdatesAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
}

/// <summary>
///     The operations tools: preview first (nothing is done), then execution as a job,
///     each step going through the same audited and locked operations as the interface.
/// </summary>
internal sealed partial class ToolsService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    ITaskTracker tracker,
    IEvacuationRepository evacuations,
    IAuditService audit,
    ISettingsService settings,
    MaintenanceRegistry maintenances,
    GuestMoveSteps moves,
    NodeSshService ssh,
    JobWaiter waiter,
    IQemuDiskAwayStore disksAway,
    IAccessContext access,
    ILogger<ToolsService> logger) : IToolsService
{
    private const int ReadParallelism = 8;

    /// <summary>Migration constraints of a node's VMs, kept between two maintenance previews ("kept readings" setting).</summary>
    private readonly AsyncTtlCache<IReadOnlyList<EvacuationCandidate>> _Candidates = new(TimeProvider.System);

    public async Task<ToolPreviewDto> PreviewAsync(string datacenterId, string tool, string? choice, bool option, bool haMaintenance, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Account limited to pools or VMs: "VM object" tools only, reduced to its VMs; otherwise as is.
        var mine = PreviewPerimeter(datacenter, tool);
        var preview = tool switch
        {
            ToolIds.Onboot => await PreviewOnbootAsync(datacenter, ct, mine: mine),
            ToolIds.Ha => await PreviewHaAsync(datacenter, ct),
            ToolIds.OsType => await PreviewOsTypeAsync(datacenter, option, ct, mine: mine),
            ToolIds.DiskMove => await PreviewDiskMoveAsync(datacenter, choice, ct, mine),
            ToolIds.Evacuate => WithoutArrival(await PreviewEvacuationAsync(datacenter, choice, option, haMaintenance, null, ct)),
            ToolIds.ReturnGuests => await PreviewReturnAsync(datacenter, choice, ct),
            ToolIds.CloudInit => await PreviewCloudInitAsync(datacenter, ct, mine: mine),
            ToolIds.Rebalance => await PreviewRebalanceAsync(datacenter, choice, ct),
            ToolIds.QemuRefresh => await PreviewQemuRefreshAsync(datacenter, option, choice, ct),
            _ => throw ApiException.NotFound(F(Messages.Error_Tool_Unknown, tool))
        };
        // One bulk action at a time per cluster: refusal stated from the preview (chosen node), with the running job to follow.
        if (MassGestureRules.MovesGuests(tool) && (tool is ToolIds.Rebalance or ToolIds.QemuRefresh || !string.IsNullOrEmpty(choice)) && MassBusy(datacenter.Id) is { } busy)
            preview = preview with { Blocked = MassGestureRules.Refusal(busy), BlockedJobId = busy.Id };
        var ram = settings.RamThresholds(datacenter);
        return preview with { Tool = tool, Datacenter = datacenter.ToRef(), RamWarningPercent = ram.Warning, RamCriticalPercent = ram.Critical };
    }

    /// <summary>Bulk action running on this datacenter (maintenance, evacuation, return, rebalancing, shutdown, adding or removing a node).</summary>
    private JobDto? MassBusy(string datacenterId) => MassGestureRules.Running(jobs.GetRecent(), datacenterId);

    public async Task<JobDto> ApplyAsync(string datacenterId, string tool, ToolApplyRequest request, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var selected = request.Items.Select(i => i.VmId).ToHashSet();
        if (selected.Count == 0)
            throw ApiException.Validation(Messages.Error_Bulk_Empty);
        var dcId = datacenter.Id;
        await EnsureLaunchPerimeterAsync(datacenter, tool, request, selected, ct);

        // Evacuate, bring back, rebalance: one bulk action at a time per cluster, reservation shared with maintenance (two simultaneous
        // launches do not both get through); refusal traced, with the name of the running action.
        if (MassGestureRules.MovesGuests(tool))
        {
            if (!maintenances.TryReserve(dcId))
                throw await MassRefusedAsync(datacenter, tool, user,
                    F(Messages.Maintenance_StartingOnDatacenter, datacenter.Name));
            try
            {
                if (MassBusy(dcId) is { } busy)
                    throw await MassRefusedAsync(datacenter, tool, user, MassGestureRules.Refusal(busy));
                return await ApplyCoreAsync(datacenter, tool, request, selected, user, ct);
            }
            finally
            {
                maintenances.Release(dcId);
            }
        }

        if (tool is not (ToolIds.CloudInit or ToolIds.OsType))
            return await ApplyCoreAsync(datacenter, tool, request, selected, user, ct);

        // One VM at a time per tool that modifies it and may restart it: a second launch while the first is running is refused
        // (two simultaneous runs = two real shutdowns and restarts). Reservation taken under lock, released when the job ends.
        var keys = selected.Select(vm => (dcId, vm, tool)).ToList();
        if (!TryReserveGuests(keys))
            throw await MassRefusedAsync(datacenter, tool, user, Messages.Tool_GuestBusy);
        try
        {
            var job = await ApplyCoreAsync(datacenter, tool, request, selected, user, ct);
            lock (_GuestJobs)
            {
                foreach (var key in keys)
                    _GuestJobs[key] = job.Id;
            }

            return job;
        }
        catch
        {
            lock (_GuestJobs)
            {
                foreach (var key in keys.Where(k => _GuestJobs.GetValueOrDefault(k) == GuestPending))
                    _GuestJobs.Remove(key);
            }

            throw;
        }
    }

    private const string GuestPending = "";

    /// <summary>Running job per (datacenter, VM, tool): a second launch is refused while it is not finished (empty: launch in progress).</summary>
    private readonly Dictionary<(string Datacenter, int VmId, string Tool), string> _GuestJobs = [];

    /// <summary>Reserves these VMs for this launch under lock; false (nothing reserved) if one has an unfinished job or a launch in progress.</summary>
    private bool TryReserveGuests(IReadOnlyList<(string Datacenter, int VmId, string Tool)> keys)
    {
        var live = jobs.GetRecent().Where(j => !j.IsFinished).Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        lock (_GuestJobs)
        {
            if (keys.Any(k => _GuestJobs.TryGetValue(k, out var running) && (running == GuestPending || live.Contains(running))))
                return false;
            foreach (var key in keys)
                _GuestJobs[key] = GuestPending;
            return true;
        }
    }

    private async Task<ApiException> MassRefusedAsync(DatacenterRecord datacenter, string tool, AppUser user, string reason)
    {
        await audit.LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Tool_RefusedShort), tool, reason)
        });
        return ApiException.Conflict(reason);
    }

    private async Task<JobDto> ApplyCoreAsync(DatacenterRecord datacenter, string tool, ToolApplyRequest request, HashSet<int> selected, AppUser user,
        CancellationToken ct)
    {
        var applied = tool switch
        {
            ToolIds.Onboot => await ApplyOnbootAsync(datacenter, selected, user, ct),
            ToolIds.Ha => await ApplyHaAsync(datacenter, selected, user, ct),
            ToolIds.OsType => await ApplyOsTypeAsync(datacenter, request, selected, user, await ConfirmToolTargetsAsync(datacenter, request, ct), ct),
            ToolIds.DiskMove => await ApplyDiskMoveAsync(datacenter, request, user, ct),
            ToolIds.Evacuate => await ApplyEvacuateAsync(datacenter, request, selected, user, ct),
            ToolIds.ReturnGuests => await ApplyReturnAsync(datacenter, request, selected, user, ct),
            ToolIds.CloudInit => await ApplyCloudInitAsync(datacenter, selected, user, ct),
            ToolIds.Rebalance => await ApplyRebalanceAsync(datacenter, request, user, await ConfirmToolTargetsAsync(datacenter, request, ct), ct),
            ToolIds.QemuRefresh => await ApplyQemuRefreshAsync(datacenter, request, user, await ConfirmToolTargetsAsync(datacenter, request, ct), ct),
            _ => throw ApiException.NotFound(F(Messages.Error_Tool_Unknown, tool))
        };
        var origin = applied.Origin ?? Origin(datacenter.Id, tool, request.Choice);
        return applied.Phases is { } phases
            ? await jobs.StartPhasesAsync(tool, applied.Title, datacenter, user, phases, origin)
            : await jobs.StartAsync(tool, applied.Title, datacenter, user, applied.Steps, request.Parallelism, origin);
    }

    /// <summary>
    ///     Job of a tool: its title and steps, or its subtasks (<see cref="Phases" />, run instead of the steps); <see cref="Origin" />:
    ///     its own origin (null: the tool and its choice).
    /// </summary>
    private sealed record ToolJob(string Title, IReadOnlyList<JobStep> Steps, IReadOnlyList<JobPhase>? Phases = null, string? Origin = null);

    /// <summary>
    ///     Identity gate of a tool that restarts or migrates VMs chosen in the preview: each ticked VM, confirmed at launch (inventory
    ///     name at launch), checked again by <see cref="PassAsync" /> just before its action.
    /// </summary>
    private sealed record ToolGate(IGuestGate Gate, IReadOnlyDictionary<int, GuestTarget> Shown)
    {
        public Task PassAsync(int vmId, CancellationToken ct) =>
            Shown.TryGetValue(vmId, out var target) ? Gate.PassAsync(target, ct)
                : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_NotFound, vmId, ""));

        public void Own(int vmId, string? upid)
        {
            if (Shown.TryGetValue(vmId, out var target))
                Gate.Own(target, upid);
        }
    }

    private async Task<ToolGate> ConfirmToolTargetsAsync(DatacenterRecord datacenter, ToolApplyRequest request, CancellationToken ct)
    {
        var known = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var shown = request.Items.DistinctBy(i => i.VmId).Where(i => known.ContainsKey(i.VmId)).ToDictionary(i => i.VmId,
            i => new GuestTarget { DatacenterId = datacenter.Id, VmId = i.VmId, Name = string.IsNullOrWhiteSpace(i.Name) ? known[i.VmId].Name : i.Name });
        return new ToolGate(await guests.ConfirmShownAsync([.. shown.Values], ct), shown);
    }

    /// <summary>The preview is recomputed: only the items still applicable, with the argument computed by the API, are run.</summary>
    private static List<ToolItemDto> Retained(ToolPreviewDto preview, HashSet<int> selected) =>
        preview.Items.Where(i => i.Applicable && selected.Contains(i.VmId)).ToList();

    private async Task<ToolJob> ApplyOnbootAsync(DatacenterRecord datacenter, HashSet<int> selected, AppUser user, CancellationToken ct)
    {
        var items = Retained(await PreviewOnbootAsync(datacenter, ct, selected), selected);
        return new ToolJob(Messages.Tool_Onboot_Title, items.Select(i => Step(i, $"{i.Proposed}", async token =>
            (await guests.SetOnbootAsync(datacenter.Id, i.VmId, i.Argument == "1", user, token)).Upid)).ToList());
    }

    private async Task<ToolJob> ApplyHaAsync(DatacenterRecord datacenter, HashSet<int> selected, AppUser user, CancellationToken ct)
    {
        // Refusal checked again here: a blocking preview must not be bypassable by a direct call.
        var preview = await PreviewHaAsync(datacenter, ct);
        if (preview.Blocked is { } refusal)
            throw ApiException.InvalidState(refusal);
        var items = Retained(preview, selected);
        return new ToolJob(Messages.Tool_Ha_Title, items.Select(i => Step(i, i.Proposed, async token =>
            (await guests.SetHaAsync(datacenter.Id, i.VmId,
                new HaRequest { State = i.Argument == "stopped" ? HaRequestedState.Stopped : HaRequestedState.Started, Comment = Messages.Tool_Ha_Comment },
                user, token)).Upid)).ToList());
    }

    private async Task<ToolJob> ApplyOsTypeAsync(DatacenterRecord datacenter, ToolApplyRequest request, HashSet<int> selected, AppUser user, ToolGate gate,
        CancellationToken ct)
    {
        // Option = restart the running VMs after the fix ("Do not restart" by default).
        var reboot = request.Option;
        var items = Retained(await PreviewOsTypeAsync(datacenter, reboot, ct, selected), selected);
        var title = Messages.Tool_OsType_Title;
        var corrected = new ConcurrentDictionary<int, byte>();
        IReadOnlyList<JobStep> steps = items.Select(i => Step(i, "ostype=l26", async token =>
        {
            await gate.PassAsync(i.VmId, token);
            await guests.SetOsTypeAsync(datacenter.Id, i.VmId, "l26", user, token);
            // Written by wilco: the restart that follows judges the VM from it.
            gate.Own(i.VmId, null);
            return null;
        }, _ =>
        {
            corrected[i.VmId] = 0;
            return Task.CompletedTask;
        })).ToList();
        if (!reboot || steps.Count == 0)
            return new ToolJob(title, steps);

        // Restart chosen: a second subtask, computed when it starts on the VMs that were fixed and are still running (a stopped VM
        // is never started); clean restart by Proxmox, which applies the new type, audited and tracked.
        var planned = items.Where(i => OsTypeRebootRules.Planned(reboot, i.Status)).ToList();
        JobPhase[] phases =
        [
            JobPhase.Of(Messages.Tool_OsType_Phase_Fix, steps, request.Parallelism, blocking: false),
            new(Messages.Tool_OsType_Phase_Reboot, token => PlanOsTypeRebootAsync(datacenter, user, planned, corrected, gate, token), request.Parallelism,
                Blocking: false)
        ];
        return new ToolJob(title, steps, phases);
    }

    private async Task<ToolJob> ApplyDiskMoveAsync(DatacenterRecord datacenter, ToolApplyRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.StorageId(request.Choice) is { } error)
            throw ApiException.Validation(error);
        var target = request.Choice!;
        var title = F(Messages.Tool_DiskMove_Title, target);
        // Preview recomputed: only the disks still movable to this storage are run (disk still there, not already on the
        // target, target active on the VM's current node); an outdated preview never moves a different disk.
        var requested = request.Items.Where(i => !string.IsNullOrEmpty(i.Argument)).Select(i => (i.VmId, Disk: i.Argument!)).ToList();
        var ids = requested.Select(r => r.VmId).ToHashSet();
        var configs = await ReadConfigsAsync(datacenter, g => !g.IsTemplate && ids.Contains(g.VmId), ct);
        var names = configs.GroupBy(c => c.Guest.VmId).ToDictionary(g => g.Key, g => g.First().Guest.Name);
        var current = configs
            .Where(c => c.Parsed is not null)
            .SelectMany(c => c.Parsed!.Disks.Select(d => new DiskMoveCandidate(c.Guest.VmId, c.Guest.Node, d, c.Guest.Type)))
            .ToList();
        var retained = DiskMoveRules.Retained(requested, current, await inventory.GetStoragesAsync(datacenter, ct), target);
        // Identity gate: the VM of the preview, checked again before the move (the source may be deleted).
        var gate = await ConfirmToolTargetsAsync(datacenter, request, ct);
        return new ToolJob(title, retained.Select(d => new JobStep(
            $"{d.VmId} {d.Disk.Key} → {target}",
            async (context, token) =>
            {
                await gate.PassAsync(d.VmId, token);
                var moved = await guests.MoveDiskAsync(datacenter.Id, d.VmId,
                    new MoveDiskRequest { Disk = d.Disk.Key, TargetStorage = target, DeleteSource = request.Option }, user, token);
                return context.Moved(moved);
            })
        {
            Pass = moves.DiskPass(datacenter, d.VmId, names.GetValueOrDefault(d.VmId) ?? d.VmId.ToString(CultureInfo.InvariantCulture), d.Disk.Key)
        }).ToList());
    }

    private async Task<ToolJob> ApplyCloudInitAsync(DatacenterRecord datacenter, HashSet<int> selected, AppUser user, CancellationToken ct)
    {
        var items = Retained(await PreviewCloudInitAsync(datacenter, ct, selected), selected);
        return new ToolJob(Messages.Tool_CloudInit_Title,
            items.Select(i => Step(i, i.Proposed, token => guests.MoveCloudInitToScsiAsync(datacenter.Id, i.VmId, i.Argument!, user, token))).ToList());
    }

    private async Task<ToolJob> ApplyRebalanceAsync(DatacenterRecord datacenter, ToolApplyRequest request, AppUser user, ToolGate gate, CancellationToken ct)
    {
        // The migrations seen in the preview are run as they are: RAM moves constantly, a new computation could
        // choose other VMs than the ticked ones. Target validated again (node online), room checked again by Proxmox at launch.
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var known = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        return new ToolJob(Messages.Tool_Rebalance_Title, request.Items
            .Where(i => i.Argument is { } target && ProxmoxValidator.NodeName(target) is null && online.Contains(target)
                        && known.TryGetValue(i.VmId, out var g) && g.Node != target)
            .Select(i =>
            {
                var label = $"{known[i.VmId].Name} ({i.VmId}) {known[i.VmId].Node} → {i.Argument}";
                return new JobStep(label, async token =>
                {
                    await gate.PassAsync(i.VmId, token);
                    return (await guests.MigrateAsync(datacenter.Id, i.VmId, new MigrateRequest { TargetNode = i.Argument!, Online = true }, user, token)).Upid;
                }) { Pass = moves.GuestPass(datacenter, i.VmId, label) };
            })
            .ToList());
    }

    /// <summary>Origin of a job: the tool with its parameters ("Back to the origin" link of the operation page).</summary>
    private static string Origin(string datacenterId, string tool, string? choice) =>
        $"/tools?dc={Uri.EscapeDataString(datacenterId)}&tool={Uri.EscapeDataString(tool)}"
        + (string.IsNullOrEmpty(choice) ? "" : $"&choice={Uri.EscapeDataString(choice)}");

    /// <summary>
    ///     Restart of the VMs fixed by "Fix the OS type": one step per VM running at preview time, which reads the VM again (cache
    ///     invalidated) and only restarts if its fix succeeded and it is still running (a stopped VM is never started).
    /// </summary>
    private async Task<IReadOnlyList<JobStep>> PlanOsTypeRebootAsync(DatacenterRecord datacenter, AppUser user, IReadOnlyList<ToolItemDto> planned,
        ConcurrentDictionary<int, byte> corrected, ToolGate gate, CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var now = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var steps = planned.Where(i => corrected.ContainsKey(i.VmId)).Select(i => new JobStep(
            F(Messages.Tool_OsType_Step_Reboot, i.Name, i.VmId), async (context, token) =>
            {
                if (!OsTypeRebootRules.ShouldReboot(true, now.GetValueOrDefault(i.VmId)))
                {
                    await context.ReportAsync(F(Messages.Tool_OsType_NotRunning, i.Name, i.VmId));
                    return null;
                }

                await gate.PassAsync(i.VmId, token);
                var upid = (await guests.PowerAsync(datacenter.Id, i.VmId, PowerAction.Reboot, user, token)).Upid;
                if (upid is not null)
                    await context.FollowAsync(upid);
                await guests.EnsureRestartedAsync(datacenter.Id, i.VmId, upid, token);
                return upid;
            })).ToList();
        return steps.Count > 0
            ? steps
            : [HaMaintenanceSteps.Info(Messages.Tool_OsType_Step_NothingToReboot, Messages.Tool_OsType_NothingToReboot)];
    }

    // ============================================================================ apercus

    /// <summary>Automatic start: onboot = current state (running → 1, stopped → 0).</summary>
    // At launch (only): only the ticked VMs are read again, never the whole datacenter to handle two of them.
    private async Task<ToolPreviewDto> PreviewOnbootAsync(DatacenterRecord datacenter, CancellationToken ct, IReadOnlySet<int>? only = null,
        ToolGuestPerimeter? mine = null)
    {
        var configs = await ReadConfigsAsync(datacenter, g => !g.IsTemplate && (only is null || only.Contains(g.VmId)) && ToolGuestPerimeter.Keeps(mine, g), ct);
        var items = configs
            .Where(c => c.Config is not null && c.Parsed!.Onboot != c.Guest.IsRunning)
            .Select(c => Item(c.Guest, $"onboot={(c.Parsed!.Onboot ? 1 : 0)}", $"onboot={(c.Guest.IsRunning ? 1 : 0)}", argument: c.Guest.IsRunning ? "1" : "0"))
            .Concat(configs.Where(c => c.Config is null).Select(c => Unreadable(c.Guest, c.Error)))
            .ToList();
        return Empty() with { Items = items, Notes = [Messages.Tool_Onboot_Note] };
    }

    /// <summary>
    ///     Put under HA: every VM outside HA joins it, in the "stopped" state if it is stopped. Refused on a cluster that the loss
    ///     of a node would deprive of quorum (2 nodes without QDevice); a VM that HA could not restart elsewhere (local disk,
    ///     host device) is not offered, a lab VM is not ticked by default.
    /// </summary>
    private async Task<ToolPreviewDto> PreviewHaAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var quorum = await ClusterFacts.ReadQuorumAsync(reader, nodes, ct);
        if (QuorumRules.HaRefusal(quorum) is { } refusal)
            return Empty() with { Blocked = refusal, Notes = [Messages.Tool_Ha_Note] };

        var resources = await reader.GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct);
        var managed = resources.Select(r => r.Sid).ToHashSet(StringComparer.Ordinal);
        var candidates = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => !g.IsTemplate && !managed.Contains((g.Type == GuestType.Lxc ? "ct:" : "vm:") + g.VmId.ToString(CultureInfo.InvariantCulture)))
            .ToList();
        var replication = await ClusterFacts.ReadReplicationAsync(reader, nodes, ct);
        var locality = await ClusterFacts.ReadLocalityAsync(reader, candidates, await inventory.GetStoragesAsync(datacenter, ct), replication, ct);
        var items = candidates
            .Select(g =>
            {
                var (applicable, preselected, reason) = HaToolRules.Assess(g, locality[g.VmId]);
                return Item(g, Messages.Tool_Ha_NotManaged, HaToolRules.ProposedLabel(g.IsRunning), applicable, reason,
                    g.IsRunning ? "started" : "stopped") with { Preselected = preselected };
            })
            .ToList();
        return Empty() with { Items = items, Notes = [Messages.Tool_Ha_Note, Messages.N3_Ha_Note, QuorumRules.HaNote(quorum)] };
    }

    /// <summary>
    ///     OS type: Linux VMs declared "other" or without type → l26. <paramref name="reboot" />: the running VMs will be
    ///     restarted after the fix (remark and note say so).
    /// </summary>
    private async Task<ToolPreviewDto> PreviewOsTypeAsync(DatacenterRecord datacenter, bool reboot, CancellationToken ct, IReadOnlySet<int>? only = null,
        ToolGuestPerimeter? mine = null)
    {
        var configs = await ReadConfigsAsync(datacenter,
            g => !g.IsTemplate && g.Type == GuestType.Qemu && (only is null || only.Contains(g.VmId)) && ToolGuestPerimeter.Keeps(mine, g), ct);
        var items = new List<ToolItemDto>();
        foreach (var c in configs)
        {
            if (c.Config is null)
            {
                items.Add(Unreadable(c.Guest, c.Error));
                continue;
            }

            if (!OsTypeHeuristics.NeedsReview(c.Parsed!.OsType))
                continue;

            var current = $"ostype={c.Parsed.OsType ?? Messages.Tool_OsType_Undefined}";
            items.Add(OsTypeHeuristics.LinuxHint(c.Guest.Name, c.Config) is { } hint
                ? Item(c.Guest, current, OsTypeRebootRules.Planned(reboot, c.Guest.Status) ? F(Messages.Tool_OsType_WithReboot, "ostype=l26") : "ostype=l26",
                    reason: OsTypeRebootRules.Reason(hint, reboot, c.Guest.Status))
                : Item(c.Guest, current, "—", applicable: false, reason: Messages.Tool_OsType_NotLinux));
        }

        return Empty() with { Items = items, Notes = [Messages.Tool_OsType_Note, OsTypeRebootRules.Note(reboot)] };
    }

    /// <summary>Targets that do not take this disk (container to a storage without "rootdir", VM to a storage without "images"), with the
    /// reason.</summary>
    private static Dictionary<string, string> RefusedTargets(IReadOnlyList<StorageSummary> storages, GuestSummary guest, IEnumerable<string> targets)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            if (DiskMoveRules.TargetRefusal(storages, guest.Node, target, guest.Type) is { } reason)
                refused[target] = reason;
        }

        return refused;
    }

    /// <summary>Disk move: all the disks of one storage to another.</summary>
    private async Task<ToolPreviewDto> PreviewDiskMoveAsync(DatacenterRecord datacenter, string? source, CancellationToken ct, ToolGuestPerimeter? mine = null)
    {
        var configs = await ReadConfigsAsync(datacenter, g => !g.IsTemplate && ToolGuestPerimeter.Keeps(mine, g), ct);
        var disks = configs.Where(c => c.Parsed is not null)
            .SelectMany(c => c.Parsed!.Disks.Where(d => d.Movable).Select(d => (c.Guest, Disk: d, c.Parsed.HasSnapshots)))
            .ToList();

        if (string.IsNullOrEmpty(source))
        {
            // First step: the storages holding movable disks, with their disks and VMs as a hint.
            var bySource = disks.GroupBy(d => d.Disk.Storage!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            return Empty() with
            {
                Choices = bySource.Select(g => g.Key).ToList(),
                ChoiceHints = bySource.ToDictionary(g => g.Key, g => ToolChoiceHints.Source(g.Count(), g.Select(d => d.Guest.VmId).Distinct().Count()),
                    StringComparer.Ordinal),
                Notes = [Messages.Tool_DiskMove_ChooseSource]
            };
        }

        var onSource = disks.Where(d => d.Disk.Storage == source).ToList();
        var nodes = onSource.Select(d => d.Guest.Node).Distinct(StringComparer.Ordinal).ToList();
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        // Limited account: only the storages of its object groups (the submission checks it again).
        var targets = DiskMoveRules.Targets(storages, source, nodes).Where(t => mine?.Storage(t) ?? true).ToList();
        // Hint of a target: type, shared, free space on the nodes concerned.
        var targetHints = targets.ToDictionary(t => t,
            t => ToolChoiceHints.Target(storages.Where(s => s.Storage == t && (s.Shared || nodes.Contains(s.Node))).ToList()), StringComparer.Ordinal);

        var items = onSource
            .Select(d => Item(d.Guest, F(Messages.Tool_Item_DiskOn, d.Disk.Key, source, d.Disk.SizeBytes is { } size ? Entities.Services.DisplayFormat.Bytes(size) : d.Disk.Size),
                Messages.Tool_Item_ChosenStorage, reason: d.HasSnapshots ? Messages.Tool_DiskMove_Snapshots : null, argument: d.Disk.Key)
                with { RefusedTargets = RefusedTargets(storages, d.Guest, targets) })
            .ToList();
        return Empty() with { Items = items, Choices = targets, ChoiceHints = targetHints, Notes = [Messages.Tool_DiskMove_Note] };
    }

    /// <summary>
    ///     RAM rebalancing (RAM reading for the finding, live migrations for the fix): only the QEMU VMs
    ///     of the nodes above average are candidates; containers stay (their migration restarts them).
    /// </summary>
    /// <param name="datacenter">Datacenter.</param>
    /// <param name="choice">Nodes excluded by the person (comma-separated): neither departure nor arrival, left out of the average.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task<ToolPreviewDto> PreviewRebalanceAsync(DatacenterRecord datacenter, string? choice, CancellationToken ct)
    {
        var excluded = RebalanceProjection.Excluded(choice);
        var all = await inventory.GetNodesAsync(datacenter, ct);
        var nodes = all.Where(n => !excluded.Contains(n.Name)).ToList();
        var online = nodes.Where(n => n is { Online: true, MemTotal: > 0 }).ToList();
        var memTotal = online.Sum(n => n.MemTotal);
        var average = memTotal == 0 ? 0 : (double)online.Sum(n => n.MemUsed) / memTotal;
        var loaded = online.Where(n => (double)n.MemUsed / n.MemTotal > average).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var sources = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu } && loaded.Contains(g.Node))
            .ToList();
        var byId = sources.ToDictionary(g => g.VmId);
        var reserve = settings.PlacementReserve(datacenter);
        // Never to a node in maintenance (HA or application): refusal added to each VM (NodeReceiveRules).
        var unavailable = await maintenances.UnavailableTargetsAsync(datacenter, "", ct);
        // Local disks: a storage is never chosen automatically; a node without their storage is refused, the VM goes elsewhere or stays.
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var candidates = (await CandidatesAsync(datacenter, sources, ct)).Select(c => Refuse(c, unavailable)).Select(c => WithoutArrival(c, nodes, storages)).ToList();
        var plan = RebalancePlanner.Plan(nodes.Select(n => new PlacementNode(n.Name, n.Online, n.MemUsed, n.MemTotal)),
            candidates.Select(c => new RebalanceCandidate(c, byId[c.VmId].Node)), reserve);

        var items = plan.Moves.Select(m => Item(byId[m.VmId], F(Messages.Tool_Item_OnNodeUsed, m.From, Entities.Services.DisplayFormat.Bytes(m.Mem)), $"→ {m.To}", argument: m.To))
            .ToList();
        var notes = new List<string>();
        // Unknown RAM (unreadable statistics): these nodes are left out of the computation; without them, "balanced" would mean nothing.
        if (plan.UnknownNodes.Count > 0)
            notes.Add(F(Messages.Tool_Rebalance_RamUnknown, ObjectList.Block(plan.UnknownNodes)));
        // The before → after gap is written under the nodes (plan): here only why the plan stops far from the goal.
        if (items.Count > 0 && !plan.Reached)
        {
            notes.Add(F(items.Count >= RebalancePlanner.MaxMoves ? Messages.Tool_Rebalance_StoppedMax : Messages.Tool_Rebalance_Stopped,
                Entities.Services.DisplayFormat.Percent(RebalancePlan.Spread(plan.After)), items.Count));
        }
        else if (plan.NothingToMove && plan.Blockers.Count > 0)
        {
            // A node far from the average without a plan names the VMs holding it back and the reason for each.
            var why = string.Join(Entities.Services.Words.Semicolon, plan.Blockers.Select(b => $"{byId[b.VmId].Name} : " + F(b.Kind switch
            {
                RebalanceBlockKind.LocalResources => Messages.Tool_Rebalance_BlockLocal,
                RebalanceBlockKind.Locked => Messages.Tool_Rebalance_BlockLocked,
                RebalanceBlockKind.Refused => Messages.Tool_Rebalance_BlockRefused,
                RebalanceBlockKind.NoGain => Messages.Tool_Rebalance_BlockNoGain,
                _ => Messages.Tool_Rebalance_BlockNoRoom
            }, b.Detail)));
            notes.Add(F(Messages.Tool_Rebalance_Blocked, plan.Blockers[0].Node, why));
        }
        else if (plan.NothingToMove)
            notes.Add(Messages.Tool_Rebalance_Balanced);
        notes.Add(F(Messages.Tool_Rebalance_Note, reserve));
        return Empty() with
        {
            Items = items,
            Notes = notes,
            // Excluded nodes stay displayed (RAM unchanged) so they can be reintegrated in one click.
            Projection = plan.Before.Keys.Select(n => new NodeProjectionDto(n, plan.Before[n], plan.After[n], nodes.First(x => x.Name == n).MemTotal))
                .Concat(all.Where(n => excluded.Contains(n.Name) && n is { Online: true, MemTotal: > 0 })
                    .Select(n => new NodeProjectionDto(n.Name, (double)n.MemUsed / n.MemTotal, (double)n.MemUsed / n.MemTotal, n.MemTotal, true)))
                .OrderBy(n => n.Node, StringComparer.Ordinal).ToList(),
            Moves = plan.Moves.Select(m => new ToolMoveDto(m.VmId, byId[m.VmId].Name, m.From, m.To, m.Mem, m.Freed)).ToList()
        };
    }

    /// <summary>Lecteur cloud-init IDE → SCSI.</summary>
    private async Task<ToolPreviewDto> PreviewCloudInitAsync(DatacenterRecord datacenter, CancellationToken ct, IReadOnlySet<int>? only = null,
        ToolGuestPerimeter? mine = null)
    {
        var configs = await ReadConfigsAsync(datacenter,
            g => !g.IsTemplate && g.Type == GuestType.Qemu && (only is null || only.Contains(g.VmId)) && ToolGuestPerimeter.Keeps(mine, g), ct);
        var items = new List<ToolItemDto>();
        foreach (var c in configs.Where(c => c.Config is not null))
        {
            var drive = c.Parsed!.Disks.FirstOrDefault(d => d.IsCloudInit && d.Key.StartsWith("ide", StringComparison.Ordinal));
            if (drive is null)
                continue;
            // All 31 SCSI slots taken: only this VM is "not applicable", never the whole preview in error.
            if (Enumerable.Range(0, 31).Select(i => $"scsi{i}").FirstOrDefault(k => !c.Config!.ContainsKey(k)) is not { } slot)
            {
                items.Add(Item(c.Guest, $"{drive.Key} (cloud-init, {drive.Storage})", "", applicable: false, reason: Messages.Tool_CloudInit_NoScsiSlot));
                continue;
            }

            items.Add(Item(c.Guest, $"{drive.Key} (cloud-init, {drive.Storage})", $"→ {slot}", argument: drive.Key,
                reason: c.Guest.IsRunning ? Messages.Tool_CloudInit_Restart : null));
        }

        return Empty() with { Items = items, Notes = [Messages.Tool_CloudInit_Note] };
    }

    // ============================================================================ rapports

    public async Task<IReadOnlyList<EvacuatedGuestDto>> EvacuatedAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var notes = await evacuations.PendingAllAsync(datacenter.Id, ct);
        if (notes.Count == 0)
            return [];
        var nodes = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Node);
        return EvacuatedRules.Away(notes.Select(n => new EvacuationNote(n.VmId, n.SourceNode, n.CreatedAt, n.CreatedBy)), nodes);
    }

    public async Task<CapacityReportDto> CapacityAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reserve = settings.PlacementReserve(datacenter);
        var reader = clients.CreateReader(datacenter);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        var running = guests.Where(g => g is { IsRunning: true, IsTemplate: false }).ToList();

        // Quorum, replications and configuration of the running VMs: what tells whether each one would restart elsewhere.
        var quorumTask = ClusterFacts.ReadQuorumAsync(reader, nodes, ct);
        var replication = await ClusterFacts.ReadReplicationAsync(reader, nodes, ct);
        var locality = await ClusterFacts.ReadLocalityAsync(reader, running, await inventory.GetStoragesAsync(datacenter, ct), replication, ct);
        var quorum = await quorumTask;

        // A single N+1 computation for the report, Health and the dashboard: basis (used or configured RAM) read from the Settings.
        var basis = CapacityCalculator.ParseBasis(settings.GetText(HealthSettings.CapacityBasis));
        var overcommit = new OvercommitThresholds(settings.GetDecimal(HealthSettings.CpuOvercommitWarning), settings.GetDecimal(HealthSettings.CpuOvercommitCritical),
            settings.GetDecimal(HealthSettings.RamOvercommitWarning), settings.GetDecimal(HealthSettings.RamOvercommitCritical));
        var (capacity, survives, findings) = CapacityCalculator.Compute(nodes, guests, reserve, new CapacityContext(locality, quorum), basis, overcommit);
        return new CapacityReportDto
        {
            Datacenter = datacenter.ToRef(),
            Nodes = capacity,
            ReservePercent = reserve,
            Basis = basis,
            RamSpreadThresholdPoints = (int)settings.GetInteger(HealthSettings.RamImbalancePoints),
            Overcommit = overcommit,
            SurvivesNodeLoss = survives,
            Verdict = CapacityCalculator.Worst(capacity),
            Quorum = quorum,
            GuestsRunning = running.Count,
            HaGuestsRunning = running.Count(CapacityCalculator.HaRestarts),
            Findings = findings
        };
    }

    public async Task<IReadOnlyList<NodeUpdatesDto>> UpdatesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        return await Task.WhenAll(nodes.Select(async node =>
        {
            if (!node.Online)
                return new NodeUpdatesDto { Node = node.Name, Online = false };
            try
            {
                var packagesTask = reader.GetAsync<List<PveAptPackage>>($"nodes/{node.Name}/apt/update", ct: ct);
                var statusTask = reader.GetAsync<JsonElement>($"nodes/{node.Name}/status", ct: ct);
                var versionsTask = ReadInstalledKernelAsync(reader, node.Name, ct);
                // Unreadable packages: the version and kernels (node state) stay displayed, with the reason.
                List<PveAptPackage> packages = [];
                LocalText? packagesError = null;
                try
                {
                    packages = (await packagesTask).OrderBy(p => p.Package, StringComparer.Ordinal).ToList();
                }
                catch (ApiException ex)
                {
                    packagesError = ex.Text;
                }

                var status = await statusTask;
                var running = KernelVersions.Running(status);
                var (installed, kernelError) = await versionsTask;
                return new NodeUpdatesDto
                {
                    Node = node.Name,
                    Online = true,
                    Error = packagesError?.ToString(),
                    ErrorTexts = packagesError?.InEachLanguage(),
                    RunningKernel = running,
                    // Version only ("pve-manager/9.0.10/…" → "9.0.10"), like the node page and the node list.
                    PveVersion = status.TryGetProperty("pveversion", out var pve) ? NodeParsers.ManagerVersion(PveJson.Text(pve)) : null,
                    Packages = packages.Select(p => new PackageUpdateDto { Package = p.Package, OldVersion = p.OldVersion, Version = p.Version, Title = p.Title,
                Security = UpdateTriage.IsSecurityOrigin(p.Origin) })
                        .ToList(),
                    // A restart is required as long as the running kernel is not the most recent installed one (including after the dist-upgrade).
                    RebootRequired = KernelVersions.RebootRequired(running, installed),
                    KernelUpdatePending = packages.Any(p => UpdatesAnalyzer.IsKernel(p.Package)),
                    InstalledKernel = installed,
                    KernelError = kernelError?.ToString(),
                    KernelErrorTexts = kernelError?.InEachLanguage(),
                    CephUpdate = packages.Any(p => UpdatesAnalyzer.IsCeph(p.Package))
                };
            }
            catch (ApiException ex)
            {
                return new NodeUpdatesDto { Node = node.Name, Online = true, Error = ex.Message, ErrorTexts = ex.Text.InEachLanguage() };
            }
        }));
    }

    public async Task<OperationResult> RefreshUpdatesAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.NodeName(node) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Detail = "apt update" };
        try
        {
            var upid = await clients.CreateWriter(datacenter, user).PostAsync($"nodes/{node}/apt/update", ct: ct);
            await audit.LogAsync(user, AuditActions.AptRefresh, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            return upid is null
                ? new OperationResult()
                : new OperationResult
                {
                    Upid = upid, Task = await tracker.TrackAsync(datacenter, upid, F(Messages.Task_AptRefresh, node), user)
                };
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.AptRefresh, AuditEntityTypes.Node, node, context.Failed(ex.Message));
            // Sys.Modify (recommended role on /) missing from an older token: Proxmox's refusal is turned into an explanation, the technical detail kept.
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 } forbidden)
            {
                throw new ProxmoxApiException(forbidden.Code, F(Messages.N3_Updates_NoSysModify, datacenter.Name),
                    forbidden.StatusCode, 403, forbidden.TechnicalDetails ?? forbidden.Message, datacenter.Name);
            }

            throw;
        }
    }

    /// <summary>Most recent installed kernel (apt/versions); a missing right or a version without this API endpoint gives the reason.</summary>
    private static async Task<(string? Installed, LocalText? Error)> ReadInstalledKernelAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return (KernelVersions.NewestInstalled(await reader.GetAsync<List<PveAptVersion>>($"nodes/{node}/apt/versions", ct: ct)), null);
        }
        catch (ApiException ex)
        {
            return (null, LocalText.Format(() => Messages.N3_Updates_KernelUnreadable, ex.Text));
        }
    }

    // ============================================================================ aides

    private static ToolPreviewDto Empty() => new() { Tool = "", Datacenter = new DatacenterRef("", "", DatacenterProtection.Production) };

    private static JobStep Step(ToolItemDto item, string what, Func<CancellationToken, Task<string?>> execute,
        Func<CancellationToken, Task>? onSuccess = null) =>
        new($"{item.Name} ({item.VmId}) : {what}", execute, onSuccess);

    private static ToolItemDto Item(GuestSummary g, string current, string proposed, bool applicable = true, string? reason = null, string? argument = null) =>
        new()
        {
            VmId = g.VmId,
            Type = g.Type,
            Name = g.Name,
            Node = g.Node,
            Status = g.Status,
            Current = current,
            Proposed = proposed,
            Applicable = applicable,
            Reason = reason,
            Argument = argument
        };

    private static ToolItemDto Unreadable(GuestSummary g, string? error) =>
        Item(g, "—", "—", applicable: false, reason: F(Messages.Tool_ConfigUnreadable, error));

    private static string RequireNode(string? node) =>
        ProxmoxValidator.NodeName(node) is { } error ? throw ApiException.Validation(error) : node!;

    /// <summary>HA identifier of a VM: vm:100, ct:200.</summary>
    private static string HaSid(GuestSummary guest) => (guest.Type == GuestType.Lxc ? "ct:" : "vm:") + guest.VmId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Configurations of the selected VMs, read a few at a time; an unreadable config does not stop the preview.</summary>
    private async Task<IReadOnlyList<(GuestSummary Guest, Dictionary<string, string>? Config, GuestConfig? Parsed, string? Error)>> ReadConfigsAsync(
        DatacenterRecord datacenter, Func<GuestSummary, bool> filter, CancellationToken ct)
    {
        var selected = (await inventory.GetGuestsAsync(datacenter, ct)).Where(filter).OrderBy(g => g.VmId).ToList();
        var reader = clients.CreateReader(datacenter);
        using var gate = new SemaphoreSlim(ReadParallelism);
        var results = await Task.WhenAll(selected.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var path = $"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/config";
                var config = PveJson.TextMap(await reader.GetAsync<JsonElement>(path, ct: ct));
                return (g, config, GuestConfigParser.Parse(g.Type, config), (string?)null);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Configuration de {Guest} ({VmId}) illisible pour un outil : {Message}", g.Name, g.VmId, ex.Message);
                return (g, (Dictionary<string, string>?)null, (GuestConfig?)null, ex.Message);
            }
            finally
            {
                gate.Release();
            }
        }));
        return results;
    }
}
