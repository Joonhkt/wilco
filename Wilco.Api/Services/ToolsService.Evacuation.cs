using Entities.Constants;
using Entities.Settings;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Evacuate and Reintegrate a node: previews, VM placement, HA maintenance first, summary and migration constraints.</summary>
internal sealed partial class ToolsService
{
    public async Task<ToolPreviewDto> PreviewEvacuationAsync(string datacenterId, string node, IReadOnlyCollection<string> excluded, bool reuseReads,
        CancellationToken ct, IReadOnlyCollection<int>? moveAnyway = null)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var preview = await PreviewEvacuationAsync(datacenter, node, true, false, excluded, ct, reuseReads, moveAnyway);
        return preview with { Tool = ToolIds.Evacuate, Datacenter = datacenter.ToRef() };
    }

    private async Task<ToolJob> ApplyEvacuateAsync(DatacenterRecord datacenter, ToolApplyRequest request, HashSet<int> selected, AppUser user,
        CancellationToken ct)
    {
        var node = RequireNode(request.Choice);
        var preview = WithoutArrival(await PreviewEvacuationAsync(datacenter, node, includeStopped: true, request.HaMaintenance, null, ct));
        var items = Retained(preview, selected);
        var title = F(Messages.Tool_Evacuate_Title, node);
        // Like the maintenance wizard: a VM that HA is already moving (HA maintenance) is waited for, a VM already gone is
        // not migrated a second time; the VM is noted for the return with the node where it really is.
        var silent = new System.Collections.Concurrent.ConcurrentBag<string>();
        var same = await moves.ConfirmAsync(datacenter, [.. items.Select(i => i.VmId)], ct);
        IReadOnlyList<JobStep> steps = items
            .Select(i => moves.Move(datacenter, user, node, i.VmId, $"{i.Name} ({i.VmId}) {node} → {i.Argument}", i.Argument!, evacuate: true, silent: silent,
                sameGuest: same(i.VmId)))
            .ToList();
        // HA maintenance requested: after the migrations (evacuate, then HA: HA only moves what remains), alone, then the wait
        // for it to finish. Summary: a selected VM still running on the node (failed migration, VM come back) is reported, never a silent
        // "OK". Nothing selected: no job ("nothing to do" refusal, as before).
        var ha = HaMaintenanceHead(datacenter, user, ToolIds.Evacuate, node, request.HaMaintenance, preview, await ssh.IsReadyAsync(ct));
        // Stopped VMs and containers not ticked ("Leave on the node"): one line names them; the "empty node?" check only looks at running VMs.
        var kept = preview.Items.Where(i => i.Applicable && !GuestStatuses.HoldsMemory(i.Status) && !selected.Contains(i.VmId)).Select(i => $"{i.Name} ({i.VmId})").ToList();
        if (steps.Count > 0 && kept.Count > 0)
            steps = [.. steps, HaMaintenanceSteps.Info(Messages.Maintenance_Stopped_Label, MaintenanceStoppedRules.Line(node, kept))];
        steps = steps.Count > 0 ? [.. steps, .. ha, EvacuationCheck(datacenter, node, items.Select(i => i.VmId).ToHashSet(), silent)] : ha;
        return new ToolJob(title, steps);
    }

    private async Task<ToolJob> ApplyReturnAsync(DatacenterRecord datacenter, ToolApplyRequest request, HashSet<int> selected, AppUser user,
        CancellationToken ct)
    {
        var node = RequireNode(request.Choice);
        var preview = await PreviewReturnAsync(datacenter, node, ct);
        var items = Retained(preview, selected);
        var title = F(Messages.Tool_Return_Title, node);
        // A VM that HA is already bringing back (end of HA maintenance) is waited for, a VM already back is not migrated a second time.
        // Evacuated local disks: sent back to their original storage once the VMs are back (like "Bring back").
        var pending = (await evacuations.PendingAsync(datacenter.Id, node, ct)).ToDictionary(p => p.VmId);
        var same = await moves.ConfirmAsync(datacenter, [.. items.Select(i => i.VmId)], ct);
        IReadOnlyList<JobStep> steps =
        [
            .. items.Select(i => moves.Move(datacenter, user, node, i.VmId, $"{i.Name} ({i.VmId}) {i.Node} → {node}", node, evacuate: false, sameGuest: same(i.VmId))),
            .. items.Where(i => pending.ContainsKey(i.VmId))
                .SelectMany(i => pending[i.VmId].Disks.Select(d => moves.ReturnDisk(datacenter, user, node, pending[i.VmId], i.Name, d)))
        ];
        // Rerun when everything is already back: not an error, a job that says so.
        if (steps.Count == 0)
            steps = [NothingToReturn(node)];
        // Exit from HA maintenance requested: first, alone (HA then brings its VMs back, their steps wait for this return).
        steps = [.. HaMaintenanceHead(datacenter, user, ToolIds.ReturnGuests, node, request.HaMaintenance, preview, await ssh.IsReadyAsync(ct)), .. steps];
        return new ToolJob(title, steps);
    }

    /// <summary>
    ///     Summary of the evacuation: a VM asked to be moved and still running on the node makes the job end "with
    ///     warning"; the VMs deliberately left (not ticked, not migratable) are only reported; otherwise "empty node".
    /// </summary>
    private JobStep EvacuationCheck(DatacenterRecord datacenter, string node, IReadOnlySet<int> retained,
        System.Collections.Concurrent.ConcurrentBag<string>? silent = null) =>
        new(F(Messages.Maintenance_EvacuationCheck_Label, node), async (context, token) =>
        {
            static string Names(IEnumerable<GuestSummary> guests) => string.Join(", ", guests.Select(g => $"{g.Name} ({g.VmId})"));
            inventory.Invalidate(datacenter.Id);
            var left = (await inventory.GetGuestsAsync(datacenter, token)).Where(g => g.Node == node && g is { IsStopped: false, IsTemplate: false })
                .OrderBy(g => g.VmId).ToList();
            var stuck = left.Where(g => retained.Contains(g.VmId)).ToList();
            // Migrated VMs that do not answer: named in the summary, even if the node is empty; the job ends "with warning".
            var quiet = silent is { IsEmpty: false } bag
                ? F(Messages.Maintenance_EvacuationCheck_Silent, bag.Count, ObjectList.Block(bag.Order(StringComparer.CurrentCultureIgnoreCase)))
                : null;
            string Joined(string text) => quiet is null ? text : $"{text} {quiet}";
            if (stuck.Count > 0)
                context.Warn(Joined(MaintenanceCountTexts.StillRunning(stuck.Count, node, Names(stuck))));
            else if (quiet is not null)
                context.Warn(left.Count > 0 ? Joined(F(Messages.Maintenance_EvacuationCheck_LeftUnselected, left.Count, node, Names(left))) : quiet);
            else if (left.Count > 0)
                await context.ReportAsync(F(Messages.Maintenance_EvacuationCheck_LeftUnselected, left.Count, node, Names(left)));
            else
                await context.ReportAsync(F(Messages.Maintenance_EvacuationCheck_Empty, node));
            return null;
        }) { Closing = true };

    /// <summary>Reintegration rerun while everything is back: a step that says so (job OK), instead of a refusal.</summary>
    private static JobStep NothingToReturn(string node) =>
        new(Messages.Maintenance_NothingToReturn_Label, async (context, _) =>
        {
            await context.ReportAsync(F(Messages.Maintenance_NothingToReturn, node));
            return null;
        });

    /// <summary>
    ///     "HA maintenance" step of Evacuate (after the migrations, followed by the wait until HA has finished draining the node) and of
    ///     Reintegrate (first, before the returns), on the preview recomputed at launch: the same manual actions as "Put in maintenance" and
    ///     "Exit maintenance" in the wizard (<see cref="HaMaintenanceSteps" />), or a step that says why there is nothing to do.
    ///     Precondition: run alone.
    /// </summary>
    private IReadOnlyList<JobStep> HaMaintenanceHead(DatacenterRecord datacenter, AppUser user, string tool, string node, bool requested, ToolPreviewDto preview,
        bool sshReady)
    {
        string F(string format) => string.Format(CultureInfo.CurrentCulture, format, node);
        // With the application's SSH key, the command is run through it; otherwise (or if it fails), guided manual action.
        var kind = ToolHaMaintenance.Step(tool, requested, preview.NodeHaMaintenance, preview.NodeHaManaged);
        var exited = false;
        Task Exited(CancellationToken _)
        {
            exited = true;
            return Task.CompletedTask;
        }

        JobStep? step = kind switch
        {
            ToolHaStep.Enable when sshReady => HaMaintenanceSteps.Ssh(ssh, waiter, settings, clients, datacenter, user, node, enable: true),
            ToolHaStep.Disable when sshReady => HaMaintenanceSteps.Ssh(ssh, waiter, settings, clients, datacenter, user, node, enable: false, Exited),
            ToolHaStep.Enable => HaMaintenanceSteps.Enable(node, HaMaintenanceSteps.Detector(clients, datacenter, node, maintenance: true)),
            ToolHaStep.Disable => HaMaintenanceSteps.Disable(node, HaMaintenanceSteps.Detector(clients, datacenter, node, maintenance: false), Exited),
            ToolHaStep.AlreadyOn => HaMaintenanceSteps.Info(F(Messages.Maintenance_Step_HaEnable), F(Messages.Tool_HaStep_AlreadyOn)),
            ToolHaStep.NotNeeded => HaMaintenanceSteps.NotNeeded(node),
            ToolHaStep.NotInMaintenance => HaMaintenanceSteps.Info(F(Messages.Maintenance_Step_HaDisable), F(Messages.Tool_HaStep_NotInMaintenance)),
            _ => null
        };
        if (step is null)
            return [];
        // Reintegrate: leave HA maintenance, then HA must see the node online before the returns, which wilco drives itself.
        return tool == ToolIds.Evacuate && kind is ToolHaStep.Enable or ToolHaStep.AlreadyOn
            ? [step with { Guard = true }, HaMaintenanceSteps.Emptied(waiter, settings, inventory, datacenter, node)]
            : kind == ToolHaStep.Disable
                ? [step with { Guard = true }, HaMaintenanceSteps.Ready(waiter, settings, clients, datacenter, node, () => exited)]
                : [step with { Guard = true }];
    }

    /// <summary>Drain a node before maintenance: placement by RAM, reserve included.</summary>
    private async Task<ToolPreviewDto> PreviewEvacuationAsync(DatacenterRecord datacenter, string? node, bool includeStopped, bool haMaintenance,
        IReadOnlyCollection<string>? excluded, CancellationToken ct, bool reuseReads = false, IReadOnlyCollection<int>? moveAnyway = null)
    {
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var haNodes = await ClusterFacts.ReadHaMaintenanceNodesAsync(clients.CreateReader(datacenter), ct);
        var choices = nodes.Where(n => n.Online).Select(n => n.Name).ToList();
        // Hints of step 2: running VMs out of the total, RAM, HA maintenance.
        var hints = nodes.Where(n => n.Online).ToDictionary(n => n.Name, n =>
        {
            var hosted = all.Where(g => g.Node == n.Name && !g.IsTemplate).ToList();
            return ToolChoiceHints.Evacuate(hosted.Count(g => g.IsRunning), hosted.Count, n.MemUsed, n.MemTotal, haNodes.Contains(n.Name));
        }, StringComparer.Ordinal);
        if (string.IsNullOrEmpty(node))
            return Empty() with { Choices = choices, ChoiceHints = hints, Notes = [Messages.Tool_Evacuate_ChooseNode] };

        var nodeHaMaintenance = haNodes.Contains(node);
        // HA moves its own VMs (node already in HA maintenance): their step waits for its migration. HA maintenance requested: it
        // comes after the migrations, wilco also moves the VMs under HA to the plan's targets.
        var haMoves = nodeHaMaintenance;
        var onNode = all
            .Where(g => g.Node == node && !g.IsTemplate && (g.HoldsMemory || includeStopped))
            .ToList();
        // Migration constraints (one read per VM): kept for a while for the maintenance preview, read again otherwise.
        var key = $"{datacenter.Id}|{node}|{string.Join(',', onNode.Select(g => g.VmId))}";
        if (!reuseReads)
            _Candidates.Invalidate(key);
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(MaintenanceSettings.PreviewReuseSeconds)));
        // Keys made of the list of VMs: the old ones (VMs added, gone) forgotten once expired.
        _Candidates.Sweep();
        var candidates = await _Candidates.GetOrAddAsync(key, keep, token => CandidatesAsync(datacenter, onNode, token), ct);
        // HA groups and rules: a restricted group excludes targets, a preferred node without nofailback calls its VMs back.
        var haManaged = onNode.Any(g => g.HaState is not null);
        var affinity = haManaged
            ? await ClusterFacts.ReadHaAffinityAsync(clients.CreateReader(datacenter), ct)
            : new Dictionary<string, HaAffinity>(StringComparer.Ordinal);
        var sids = onNode.ToDictionary(g => g.VmId, HaSid);
        candidates = candidates.Select(c => affinity.TryGetValue(sids[c.VmId], out var a) ? Restrict(c, a, nodes) : c).ToList();
        // Evacuation (maintenance included): for the duration of the work, the receiving hosts may exceed the Health threshold.
        var reserve = settings.MaintenanceReserve(datacenter);
        // Never to a node in maintenance (application or HA): it is going to stop, or HA removes its resources from it.
        // Nodes the person excluded from the plan (maintenance wizard): like a node in maintenance, they receive nothing.
        var unavailable = MaintenancePlanner.WithExcluded(await maintenances.UnavailableTargetsAsync(datacenter, node, ct), excluded, node);
        var placement = nodes.Select(n => new PlacementNode(n.Name, n.Online, n.MemUsed, n.MemTotal)).ToList();
        var plan = EvacuationPlanner.Plan(node, placement, candidates, reserve, unavailable, moveAnyway?.ToHashSet()).ToDictionary(d => d.VmId);
        // VM with no room under the reserve: the host "move it anyway" would send it to (the person chooses in the wizard).
        var forceTargets = EvacuationPlanner.ForceTargets(node, placement, candidates, reserve, unavailable);
        var targetRefusals = EvacuationPlanner.TargetRefusals(node, placement, candidates, unavailable);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var byVm = candidates.ToDictionary(c => c.VmId);

        var items = onNode.OrderBy(g => g.VmId)
            .Select(g => EvacuationItem(g, plan[g.VmId], byVm, storages, node, haMoves, haMaintenance, affinity, sids[g.VmId]))
            .Select(i => forceTargets.TryGetValue(i.VmId, out var force) && !i.Applicable ? i with { ForceTarget = force } : i)
            // Local disks and lock: maintenance of all nodes applies the "VMs on local disk" choice without asking.
            .Select(i => i with
            {
                LocalStorages = byVm[i.VmId].LocalStorages ?? [], Locked = byVm[i.VmId].Locked is not null, LocalResources = byVm[i.VmId].LocalResources,
                LocalCds = byVm[i.VmId].LocalCds ?? [], LocalDiskBytes = byVm[i.VmId].LocalDiskTotal
            })
            .ToList();

        var notes = new List<string> { F(Messages.Tool_Evacuate_Note, reserve) };
        if (nodeHaMaintenance)
            notes.Add(F(Messages.Tool_Evacuate_HaAlready, node));
        else if (haMaintenance && haManaged)
            notes.Add(F(Messages.Tool_Evacuate_HaFirst, node));
        else if (haManaged)
            notes.Add(F(Messages.N3_Evacuate_HaMaintenance, node));
        return Empty() with
        {
            Items = items, Choices = choices, ChoiceHints = hints, Notes = notes, NodeHaMaintenance = nodeHaMaintenance, TargetRefusals = targetRefusals,
            ArrivalChoices = ArrivalChoices(items, byVm, storages),
            // Stopped VMs included: HA maintenance applies to all those HA manages.
            NodeHaManaged = all.Any(g => g.Node == node && !g.IsTemplate && g.HaState is not null)
        };
    }

    /// <summary>
    ///     Target nodes receiving VMs with local disks whose storage they lack: possible storages with room for all those disks
    ///     (stopped VM: of the same type as its own). The person chooses in the launch window.
    /// </summary>
    internal static IReadOnlyList<ArrivalChoiceDto> ArrivalChoices(IReadOnlyList<ToolItemDto> items, IReadOnlyDictionary<int, EvacuationCandidate> byVm,
        IReadOnlyList<StorageSummary> storages) =>
        MigrationStorageRules.ArrivalChoices(items.Where(i => i.Argument is not null).Select(i => new ArrivalMove(i.Argument!, i.VmId,
            GuestStatuses.HoldsMemory(i.Status), i.LocalStorages, byVm.TryGetValue(i.VmId, out var c) ? c.LocalDiskTotal : 0)), storages);

    /// <summary>
    ///     "Evacuate" tool: its window has no choice of destination storage; a VM with local disks whose storage is missing on its target is
    ///     removed from the plan, with the reason (node maintenance, on the other hand, has it chosen).
    /// </summary>
    internal static ToolPreviewDto WithoutArrival(ToolPreviewDto preview)
    {
        var waiting = preview.ArrivalChoices.SelectMany(a => a.VmIds).ToHashSet();
        return waiting.Count == 0 ? preview : preview with
        {
            ArrivalChoices = [],
            Items = [.. preview.Items.Select(i => waiting.Contains(i.VmId)
                ? i with { Applicable = false, Preselected = false, Proposed = Messages.Tool_Item_StaysPut, Reason = Messages.Tool_Evacuate_ChooseArrival }
                : i)]
        };
    }

    /// <summary>Row of a VM in the evacuation preview: its target and its remarks, or why it stays where it is.</summary>
    private static ToolItemDto EvacuationItem(GuestSummary g, EvacuationDecision decision, IReadOnlyDictionary<int, EvacuationCandidate> byVm,
        IReadOnlyList<StorageSummary> storages, string node, bool haMoves, bool haMaintenance, IReadOnlyDictionary<string, HaAffinity> affinity, string sid)
    {
        var used = g.HoldsMemory ? F(Messages.Tool_Item_Used, Entities.Services.DisplayFormat.Bytes(g.MemUsed)) : Messages.Tool_Item_Stopped;
        if (decision.Target is not { } target)
            return Item(g, used, Messages.Tool_Item_StaysPut, applicable: false, reason: string.Join(Words.Semicolon, decision.Reasons)) with { NoRoom = decision.NoRoom };

        // A snapshot on a local disk blocks a running VM, which can leave if maintenance deletes it first (target kept in Argument). Stopped, or
        // already replicated to the target, it goes with it.
        var candidate = byVm[g.VmId];
        var snapshots = candidate.Snapshots ?? [];
        if (candidate.SnapshotsHold(target, g.HoldsMemory))
        {
            return Item(g, used, Messages.Tool_Item_StaysPut, applicable: false, argument: target,
                reason: F(Messages.Tool_Evacuate_Snapshots, ObjectList.Block(snapshots))) with
            {
                Snapshots = g.HoldsMemory ? snapshots : []
            };
        }

        var reasons = new List<string>();
        // Stopped VM: only storages of the same type as its own (MigrationStorageRules), so no Ceph for a ZFS disk.
        // Local storage absent from the target: chosen by the person at launch, never automatically.
        if (candidate.LocalStorages is { Count: > 0 } local && MigrationStorageRules.Missing(target, local, storages).Count > 0)
            reasons.Add(F(Messages.Tool_Evacuate_SharedStorage, target));
        if (g is { Type: GuestType.Lxc, IsRunning: true })
            reasons.Add(Messages.Tool_Evacuate_LxcRestart);
        // In HA maintenance, HA moves it itself and only brings it back at the end: ticked by default, its step waits for its migration.
        if (haMoves && g.HaState is not null)
            reasons.Add(Messages.Tool_Evacuate_HaMoves);
        // Otherwise HA would bring it straight back to this node: not ticked by default, HA maintenance is the right way; if requested, it follows
        // the migrations and moves what HA brought back: ticked.
        var returns = !haMoves && affinity.TryGetValue(sid, out var preferred) && HaAffinityRules.ReturnsTo(preferred, node, target);
        if (returns)
            reasons.Add(F(Messages.N3_Evacuate_Failback, affinity[sid].Label, node));
        return Item(g, used, $"→ {target}", argument: target, reason: reasons.Count == 0 ? null : string.Join(Words.Semicolon, reasons))
            with { Preselected = !returns || haMaintenance };
    }

    /// <summary>Bring the evacuated VMs back to their node.</summary>
    /// <inheritdoc />
    public async Task<ToolPreviewDto> PreviewReturnAsync(string datacenterId, string node, IReadOnlyCollection<int> returnAnyway, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var preview = await PreviewReturnAsync(datacenter, node, ct, returnAnyway);
        return preview with { Tool = ToolIds.ReturnGuests, Datacenter = datacenter.ToRef() };
    }

    /// <param name="datacenter">Datacenter.</param>
    /// <param name="node">Node getting its VMs back.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="returnAnyway">VMs brought back "anyway" (the person's choice): reserve ignored, never beyond the node's physical RAM.</param>
    private async Task<ToolPreviewDto> PreviewReturnAsync(DatacenterRecord datacenter, string? node, CancellationToken ct, IReadOnlyCollection<int>? returnAnyway = null)
    {
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var choices = nodes.Select(n => n.Name).ToList();
        var all = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId);
        var haNodes = await ClusterFacts.ReadHaMaintenanceNodesAsync(clients.CreateReader(datacenter), ct);
        // Per node, the evacuated VMs that have not come back yet (a VM deleted or already back is no longer awaited). Number taken over by
        // another VM since the evacuation: never offered; its return is only forgotten on proof (creation
        // dates), never on a changed name. The identity (one read per VM) is only read again for the chosen node; the others are counted.
        var awayByNode = new Dictionary<string, List<GuestSummary>>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            var gone = new List<GuestSummary>();
            foreach (var p in await evacuations.PendingAsync(datacenter.Id, n.Name, ct))
            {
                if (!all.TryGetValue(p.VmId, out var g) || g.Node == n.Name)
                    continue;
                if (n.Name != node)
                {
                    gone.Add(g);
                    continue;
                }

                var (same, provedOther) = await moves.IdentityAsync(datacenter, p, g, ct);
                if (same)
                    gone.Add(g);
                else if (provedOther)
                    await evacuations.ForgetAsync(datacenter.Id, p.VmId, ct, throughId: p.Id);
            }

            awayByNode[n.Name] = gone;
        }

        var hints = nodes.ToDictionary(n => n.Name, n => ToolChoiceHints.Return(awayByNode[n.Name].Count, n.Online, haNodes.Contains(n.Name)),
            StringComparer.Ordinal);
        if (string.IsNullOrEmpty(node))
            return Empty() with { Choices = choices, ChoiceHints = hints, Notes = [Messages.Tool_Return_ChooseNode] };

        var away = awayByNode.GetValueOrDefault(node) ?? [];
        var candidates = await CandidatesAsync(datacenter, away, ct);
        var reserve = settings.PlacementReserve(datacenter);
        var target = nodes.FirstOrDefault(n => n.Name == node);
        var placement = target is null ? null : new PlacementNode(target.Name, target.Online, target.MemUsed, target.MemTotal);
        // Node back without KVM: no VM would start there; the return is held back, with the reason given.
        IReadOnlyDictionary<string, string>? noKvm = (await maintenances.NoKvmNodesAsync(datacenter, ct)).Contains(node)
            ? new Dictionary<string, string>(StringComparer.Ordinal) { [node] = NodeKvmRules.Reason }
            : null;
        var plan = placement is null
            ? new Dictionary<int, EvacuationDecision>()
            : EvacuationPlanner.Plan("", [placement], candidates, reserve, noKvm, returnAnyway?.ToHashSet()).ToDictionary(d => d.VmId);
        // Refused by the reserve alone: "Bring back anyway" offered, with the node's RAM on arrival (like "Migrate anyway").
        var forceTargets = placement is null ? new Dictionary<int, string>() : EvacuationPlanner.ForceTargets("", [placement], candidates, reserve, noKvm);
        var percents = placement is null ? new Dictionary<int, int>() : EvacuationPlanner.ForcePercents(placement, candidates, reserve);

        // Local disks: the node's storage of the same name must take them, VM after VM, like the RAM.
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var noRoom = EvacuationDiskRules.ReturnRoom(candidates.Where(c => plan.TryGetValue(c.VmId, out var d) && d.Target is not null)
            .Select(c => (c.VmId, c.LocalBytes ?? new Dictionary<string, long>())), node, storages);
        var items = away.Select(g => noRoom.TryGetValue(g.VmId, out var missing)
                ? Item(g, F(Messages.Tool_Item_OnNode, g.Node), Messages.Tool_Item_StaysWhere, applicable: false,
                    reason: F(Messages.Tool_Return_NoRoom, missing.Storage, DisplayFormat.Bytes(missing.Free),
                        DisplayFormat.Bytes(missing.Needed)))
                : plan.TryGetValue(g.VmId, out var d) && d.Target is not null
                ? Item(g, F(Messages.Tool_Item_OnNode, g.Node), $"→ {node}", argument: node)
                : Item(g, F(Messages.Tool_Item_OnNode, g.Node), Messages.Tool_Item_StaysWhere, applicable: false,
                    reason: plan.TryGetValue(g.VmId, out var refused) ? string.Join(Words.Semicolon, refused.Reasons) : Messages.Placement_NodeOffline) with
                {
                    ForceTarget = forceTargets.ContainsKey(g.VmId) ? node : null,
                    ForcePercent = forceTargets.ContainsKey(g.VmId) && percents.TryGetValue(g.VmId, out var percent) ? percent : null
                })
            .ToList();
        var nodeHaMaintenance = haNodes.Contains(node);
        return Empty() with
        {
            Items = items, Choices = choices, ChoiceHints = hints, NodeHaMaintenance = nodeHaMaintenance,
            NodeHaManaged = all.Values.Any(g => g.HaState is not null && away.Any(a => a.VmId == g.VmId)),
            Notes = nodeHaMaintenance
                ? [Messages.Tool_Return_Note, F(Messages.Tool_Return_HaMaintenance, node)]
                : [Messages.Tool_Return_Note]
        };
    }

    /// <summary>Restricted HA group or strict rule: only its nodes remain targets, the others are refused with the reason.</summary>
    /// <summary>Adds to a VM's refusals the nodes that cannot receive anything (maintenance), with their reason.</summary>
    private static EvacuationCandidate Refuse(EvacuationCandidate candidate, IReadOnlyDictionary<string, string> unavailable)
    {
        if (unavailable.Count == 0)
            return candidate;
        var refusals = new Dictionary<string, IReadOnlyList<string>>(candidate.Refusals, StringComparer.Ordinal);
        foreach (var (node, reason) in unavailable)
            refusals[node] = [.. refusals.GetValueOrDefault(node) ?? [], reason];
        return candidate with { Refusals = refusals };
    }

    /// <summary>Rebalance: refuses each node missing a local storage of the VM (its destination storage would have to be chosen).</summary>
    internal static EvacuationCandidate WithoutArrival(EvacuationCandidate candidate, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<StorageSummary> storages)
    {
        if (candidate.LocalStorages is not { Count: > 0 } local)
            return candidate;
        var refusals = new Dictionary<string, IReadOnlyList<string>>(candidate.Refusals, StringComparer.Ordinal);
        foreach (var node in nodes.Select(n => n.Name))
        {
            if (MigrationStorageRules.Missing(node, local, storages) is { Count: > 0 } missing)
                refusals[node] = [.. refusals.GetValueOrDefault(node) ?? [], F(Messages.Tool_Rebalance_ArrivalMissing, ObjectList.Block(missing))];
        }
        return candidate with { Refusals = refusals };
    }

    private static EvacuationCandidate Restrict(EvacuationCandidate candidate, HaAffinity affinity, IReadOnlyList<NodeSummary> nodes)
    {
        if (HaAffinityRules.AllowedNodes(affinity) is not { } allowed)
            return candidate;
        var reason = F(Messages.N3_Evacuate_OutsideGroup, affinity.Label);
        var refusals = new Dictionary<string, IReadOnlyList<string>>(candidate.Refusals, StringComparer.Ordinal);
        foreach (var node in nodes.Where(n => !allowed.Contains(n.Name)))
            refusals[node.Name] = [.. refusals.GetValueOrDefault(node.Name) ?? [], reason];
        return candidate with { Refusals = refusals };
    }

    /// <summary>Migration constraints of each VM (GET .../migrate) or container (its configuration), read a few at a time.</summary>
    private async Task<IReadOnlyList<EvacuationCandidate>> CandidatesAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> selected, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var nodeNames = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToList();
        // The replications of all, read once; unreadable: nothing is known of the copies, Proxmox decides at launch.
        var sources = selected.Select(g => g.Node).ToHashSet(StringComparer.Ordinal);
        var replication = await ClusterFacts.ReadReplicationAsync(reader, [.. (await inventory.GetNodesAsync(datacenter, ct)).Where(n => sources.Contains(n.Name))], ct);
        using var gate = new SemaphoreSlim(ReadParallelism);
        return await Task.WhenAll(selected.Select(async g =>
        {
            IReadOnlySet<string>? allowed = null;
            var refusals = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            IReadOnlyList<string> local = [];
            string? locked = null;
            IReadOnlyList<string> localStorages = [];
            IReadOnlyList<string> snapshots = [];
            IReadOnlyList<string> cds = [];
            List<long> sizes = [];
            IReadOnlyDictionary<string, long>? bytes = null;
            var stuck = false;
            IReadOnlyList<PveLocalDisk> disks = [];
            await gate.WaitAsync(ct);
            try
            {
                if (g.Type == GuestType.Lxc)
                {
                    (disks, local) = await ProxmoxMoveRules.ReadContainerAsync(reader, $"nodes/{g.Node}/lxc/{g.VmId}", g.Node, storages, ct);
                    // A container always stops to move: only the snapshots its storage cannot send hold it back.
                    stuck = MigrationStorageRules.SnapshotsStuck(disks, g.Node, storages);
                    snapshots = stuck ? MigrationStorageRules.Snapshots(disks) : [];
                }
                else
                {
                    var pre = await reader.GetAsync<PveMigratePrecondition>($"nodes/{g.Node}/qemu/{g.VmId}/migrate", ct: ct);
                    (allowed, var constraintRefusals) = GuestOperationsService.Constraints(pre, storages, nodeNames);
                    foreach (var (node, reasons) in constraintRefusals)
                        refusals[node] = reasons;
                    local = pre.LocalResources ?? [];
                    localStorages = MigrationStorageRules.LocalStorageIds(pre.LocalDisks);
                    snapshots = MigrationStorageRules.Snapshots(pre.LocalDisks);
                    stuck = MigrationStorageRules.SnapshotsStuck(pre.LocalDisks, g.Node, storages);
                    disks = pre.LocalDisks ?? [];
                    cds = MigrationStorageRules.LocalCds(pre.LocalDisks);
                    var copied = (pre.LocalDisks ?? []).Where(d => d.Cdrom != 1 && d.IsVmState != 1 && d.IsUnused != 1).ToList();
                    sizes = [.. copied.Select(d => d.Size ?? 0)];
                    bytes = copied.Where(d => d.VolId is { } v && v.Contains(':', StringComparison.Ordinal))
                        .GroupBy(d => d.VolId![..d.VolId!.IndexOf(':', StringComparison.Ordinal)], StringComparer.Ordinal)
                        .ToDictionary(x => x.Key, x => x.Sum(d => d.Size ?? 0), StringComparer.Ordinal);
                }
            }
            catch (ApiException ex)
            {
                // Lock set by Proxmox (backup running…): reported as such, not as an attached local resource.
                if (GuestLockRules.LockedByProxmox(ex.Message) is { } lockName)
                    locked = lockName;
                else
                    local = [ex.Message];
            }
            finally
            {
                gate.Release();
            }

            // The same check as the window of a single VM (ProxmoxMoveRules): nodes closed to it, and those where its snapshots already are.
            var move = new MoveFacts(g.Type, g.VmId, g.Node, g.HoldsMemory, disks, storages,
                replication.Error is null ? [.. replication.Jobs.Where(j => j.Guest == g.VmId)] : null, replication.Error?.ToString(), g.HaState is not null);
            foreach (var node in nodeNames.Where(n => n != g.Node))
            {
                foreach (var reason in ProxmoxMoveRules.Closed(move, node))
                    refusals[node] = [.. refusals.GetValueOrDefault(node) ?? [], MoveTexts.Sentence(reason)];
            }

            return new EvacuationCandidate(g.VmId, g.HoldsMemory, g.MemUsed, g.MemTotal, allowed, refusals, local, localStorages, snapshots, locked,
                sizes.Count == 0 ? 0 : sizes.Max(), sizes.Sum(), g.Type == GuestType.Lxc, cds, bytes,
                stuck, nodeNames.Where(n => ProxmoxMoveRules.KeepsSnapshots(move, n)).ToHashSet(StringComparer.Ordinal));
        }));
    }
}
