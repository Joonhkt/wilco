using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     VM to move when evacuating a node; <paramref name="LocalStorages" />: storages of its local disks,
///     <paramref name="Snapshots" />: snapshots that cover one of them (<see cref="MigrationStorageRules.Snapshots" />),
///     <paramref name="Locked" />: lock set by Proxmox ("backup", "migrate"…) that refused the reading of its migration constraints,
///     <paramref name="LocalBytes" />: bytes of its local disks per storage (return: space of the storage of the same name on the node),
///     <paramref name="SnapshotsStuck" />: they do not leave even stopped, <paramref name="KeepSnapshotsOn" />: nodes that already have them (replication).
/// </summary>
internal sealed record EvacuationCandidate(
    int VmId,
    bool Running,
    long MemUsed,
    long MemMax,
    IReadOnlySet<string>? AllowedNodes,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Refusals,
    IReadOnlyList<string> LocalResources,
    IReadOnlyList<string>? LocalStorages = null,
    IReadOnlyList<string>? Snapshots = null,
    string? Locked = null,
    long LocalDiskLargest = 0,
    long LocalDiskTotal = 0,
    bool Container = false,
    IReadOnlyList<string>? LocalCds = null,
    IReadOnlyDictionary<string, long>? LocalBytes = null,
    bool SnapshotsStuck = false,
    IReadOnlySet<string>? KeepSnapshotsOn = null)
{
    /// <summary>Its snapshots hold it back on the way to this node: to delete first, or it stays.</summary>
    public bool SnapshotsHold(string target, bool running) =>
        MigrationStorageRules.SnapshotsBlock(Snapshots ?? [], running, SnapshotsStuck) && KeepSnapshotsOn?.Contains(target) != true;
}

// NoRoom: held back for lack of room on the known hosts (greedy plan, biggest first), not for another reason.
internal sealed record EvacuationDecision(int VmId, string? Target, IReadOnlyList<string> Reasons, bool NoRoom = false);

/// <summary>
///     Evacuation plan of a node: each VM leaves for the node
///     with the most free RAM at the time of placing it, taking into account the VMs already placed, reserve included.
///     Counted RAM = actually used RAM; a stopped VM consumes nothing but must be able to go somewhere.
///     A node with unknown RAM (unreadable statistics, <see cref="PlacementNode.MemKnown" />) is never a target: if no
///     target has known RAM, the reason says so ("RAM of the target nodes unknown…") instead of "Not enough RAM".
/// </summary>
internal static class EvacuationPlanner
{
    /// <param name="sourceNode">Evacuated node.</param>
    /// <param name="nodes">Cluster nodes.</param>
    /// <param name="guests">VMs to place.</param>
    /// <param name="reservePercent">RAM kept free on each node.</param>
    /// <param name="unavailable">
    ///     Online nodes excluded from the targets, with the reason (in maintenance: they are going to stop, or HA removes its resources from them); the
    ///     reason is given for a VM that finds no room elsewhere.
    /// </param>
    /// <param name="forced">
    ///     VMs to move "anyway" (the person's choice: "Continue and move it anyway"): with no room under the reserve, they
    ///     go to the freest host, ignoring the reserve, as long as its physical RAM holds them.
    /// </param>
    public static IReadOnlyList<EvacuationDecision> Plan(string sourceNode, IEnumerable<PlacementNode> nodes, IEnumerable<EvacuationCandidate> guests,
        int reservePercent, IReadOnlyDictionary<string, string>? unavailable = null, IReadOnlySet<int>? forced = null)
    {
        var placement = nodes.ToList();
        var candidates = guests.ToList();
        // The reason of a VM held back by the reserve names the "Move anyway" host taken from the same cumulative computation: several VMs
        // targeting the same backup host, only those that still fit there name it, never a host without the button.
        return Place(sourceNode, placement, candidates, reservePercent, unavailable, forced,
            ForceTargets(sourceNode, placement, candidates, reservePercent, unavailable));
    }

    // forceTargets: "Move anyway" host of each VM held back by the reserve, named in its reason; null: never named.
    private static List<EvacuationDecision> Place(string sourceNode, List<PlacementNode> nodes, List<EvacuationCandidate> guests,
        int reservePercent, IReadOnlyDictionary<string, string>? unavailable, IReadOnlySet<int>? forced, IReadOnlyDictionary<int, string>? forceTargets)
    {
        var online = nodes.Where(n => n.Online && n.Name != sourceNode).ToList();
        var excluded = online.Where(n => unavailable?.ContainsKey(n.Name) == true).Select(n => Words.Labeled(n.Name, unavailable![n.Name])).ToList();
        var targets = online.Where(n => unavailable?.ContainsKey(n.Name) != true).ToList();
        // Target with unknown RAM (unreadable statistics): never chosen, neither as full nor as empty; the reason says so.
        var blind = targets.Where(n => !n.MemKnown).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var free = targets
            .Where(n => n.MemKnown)
            .ToDictionary(n => n.Name, n => MemoryBudget.Usable(n.MemTotal, reservePercent) - n.MemUsed, StringComparer.Ordinal);
        // What the reserve keeps free on each host: a VM moved anyway may eat into it.
        var reserved = targets.Where(n => n.MemKnown).ToDictionary(n => n.Name, n => n.MemTotal - MemoryBudget.Usable(n.MemTotal, reservePercent), StringComparer.Ordinal);

        var decisions = new List<EvacuationDecision>();
        // Biggest first: they are the ones at risk of no longer finding room.
        foreach (var guest in guests.OrderByDescending(g => g.Running ? Need(g) : 0).ThenBy(g => g.VmId))
        {
            if (guest.LocalResources.Count > 0)
            {
                decisions.Add(new EvacuationDecision(guest.VmId, null,
                    [F(Messages.Error_Migration_LocalResources, ObjectList.Block(MaintenancePlanner.LocalResourceLabels(guest.LocalResources)))]));
                continue;
            }

            // Locked VM (backup in progress…): this is not a local resource. Unless "move anyway" is chosen (its migration will wait for
            // the lock in the job), it stays, with its own label.
            if (guest.Locked is { } lockName && forced?.Contains(guest.VmId) != true)
            {
                decisions.Add(new EvacuationDecision(guest.VmId, null, [F(Messages.Placement_VmLocked, lockName)]));
                continue;
            }

            var need = guest.Running ? Need(guest) : 0;
            var reasons = new List<string>(excluded);
            var eligible = targets.Select(n => n.Name)
                .Where(node =>
                {
                    if (guest.Refusals.TryGetValue(node, out var refusal) && refusal.Count > 0)
                    {
                        reasons.AddRange(refusal.Select(r => Words.Labeled(node, r)));
                        return false;
                    }

                    return guest.AllowedNodes is null || guest.AllowedNodes.Contains(node);
                })
                .ToList();

            var known = eligible.Where(free.ContainsKey).ToList();
            var unknown = eligible.Where(blind.Contains).ToList();
            // A stopped VM takes no RAM: it leaves without a room condition, to the freest node.
            var target = known.Where(node => !guest.Running || free[node] >= need).OrderByDescending(node => free[node] - need)
                .ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
            // Moved anyway: the freest host, ignoring the reserve, but never beyond its physical RAM.
            if (target is null && guest.Running && forced?.Contains(guest.VmId) == true)
            {
                target = known.Where(node => free[node] + reserved[node] >= need).OrderByDescending(node => free[node] - need)
                    .ThenBy(n => n, StringComparer.Ordinal).FirstOrDefault();
            }

            if (target is null)
            {
                if (known.Count > 0)
                {
                    // A single line for all the hosts that are too full: "8 GB fit on no node (free: 5.4 / 5.6 GB)"; a single
                    // possible host (return to its node): it is named, "1 GB does not fit on pve-demo1 (free: 0 B)".
                    var freeText = DisplayFormat.Amounts([.. known.Order(StringComparer.Ordinal).Select(node => Math.Max(0, free[node]))]).Replace(" + ", " / ", StringComparison.Ordinal);
                    // A running VM held back by the reserve alone: the host offered by "Move anyway" is named, never "no node" next to
                    // this button; without a button (backup host already taken by a VM before it), no host is named.
                    var beyondReserve = guest.Running ? forceTargets?.GetValueOrDefault(guest.VmId) : null;
                    // Verb agreement: "1 GB does not fit", "8 GB do not fit".
                    var one = DisplayFormat.AmountIsSingular(need);
                    reasons.Add(known.Count == 1 && unknown.Count == 0
                        ? F(one ? Messages.Placement_NoRoomOnNodeOne : Messages.Placement_NoRoomOnNode, DisplayFormat.Amount(need), known[0],
                            DisplayFormat.Amount(Math.Max(0, free[known[0]])))
                        : beyondReserve is not null
                            ? F(one ? Messages.Placement_NoRoomUnderReserveOne : Messages.Placement_NoRoomUnderReserve, DisplayFormat.Amount(need),
                                freeText, beyondReserve)
                            : F(one ? Messages.Placement_NoRoomAnywhereOne : Messages.Placement_NoRoomAnywhere, DisplayFormat.Amount(need), freeText));
                    if (unknown.Count > 0)
                        reasons.Add(F(Messages.Placement_SomeTargetsRamUnknown, ObjectList.Block(unknown)));
                }
                else if (unknown.Count > 0)
                    reasons.Add(Messages.Placement_TargetsRamUnknown);
                else if (reasons.Count == 0)
                    reasons.Add(Messages.Placement_NoTarget);
                decisions.Add(new EvacuationDecision(guest.VmId, null, reasons.Distinct().ToList(), known.Count > 0 && guest.Running));
                continue;
            }

            free[target] -= need;
            decisions.Add(new EvacuationDecision(guest.VmId, target, []));
        }

        return decisions;
    }

    /// <summary>
    ///     RAM of the destination node, in %, once each VM "brought back anyway" has arrived ("Bring back anyway (89 %)"): the RAM already taken by
    ///     the VMs placed before it in the same plan counts, as in the announced free space; 0 if the node's total RAM is unknown.
    /// </summary>
    public static IReadOnlyDictionary<int, int> ForcePercents(PlacementNode node, IReadOnlyList<EvacuationCandidate> guests, int reservePercent)
    {
        var running = guests.Where(g => g.Running).Select(g => g.VmId).ToHashSet();
        var stuck = Plan("", [node], guests, reservePercent).Where(d => d.Target is null && running.Contains(d.VmId)).Select(d => d.VmId).ToHashSet();
        if (stuck.Count == 0)
            return new Dictionary<int, int>();
        var byId = guests.ToDictionary(g => g.VmId);
        var result = new Dictionary<int, int>();
        var used = node.MemUsed;
        // In plan order: each placed VM loads the node, those that stay do not load it.
        foreach (var decision in Plan("", [node], guests, reservePercent, forced: stuck))
        {
            if (decision.Target is null)
                continue;
            used += Need(byId[decision.VmId]);
            if (stuck.Contains(decision.VmId))
                result[decision.VmId] = node.MemTotal <= 0 ? 0 : (int)Math.Clamp(Math.Round(used * 100.0 / node.MemTotal), 0, 999);
        }

        return result;
    }

    private static long Need(EvacuationCandidate guest) => MemoryBudget.Need(guest.MemUsed, guest.MemMax, guest.Container);

    /// <summary>
    ///     Running VMs that stay for lack of room under the reserve (or locked), and the host where they would go if the person chooses "move
    ///     it anyway" (the freest, ignoring the reserve); a VM that cannot leave for another reason (local disk, refused
    ///     hosts) is not listed.
    /// </summary>
    public static IReadOnlyDictionary<int, string> ForceTargets(string sourceNode, IEnumerable<PlacementNode> nodes, IReadOnlyList<EvacuationCandidate> guests,
        int reservePercent, IReadOnlyDictionary<string, string>? unavailable = null)
    {
        var placement = nodes.ToList();
        var running = guests.Where(g => g.Running).ToDictionary(g => g.VmId);
        var candidates = guests.ToList();
        var stuck = Place(sourceNode, placement, candidates, reservePercent, unavailable, null, null).Where(d => d.Target is null && running.ContainsKey(d.VmId))
            .Select(d => d.VmId).ToHashSet();
        if (stuck.Count == 0)
            return new Dictionary<int, string>();
        return Place(sourceNode, placement, candidates, reservePercent, unavailable, stuck, null).Where(d => d.Target is not null && stuck.Contains(d.VmId))
            .ToDictionary(d => d.VmId, d => d.Target!);
    }

    /// <summary>
    ///     Online nodes (excluding the source) where no VM can go, and why: unavailable (in maintenance, excluded), or refused by
    ///     Proxmox for each VM that can migrate (missing storage, restricted HA group…), the first reason given. A node absent from the
    ///     result can receive (if it receives nothing, it is for room or a freer host).
    /// </summary>
    public static IReadOnlyDictionary<string, string> TargetRefusals(string sourceNode, IEnumerable<PlacementNode> nodes, IReadOnlyList<EvacuationCandidate> guests,
        IReadOnlyDictionary<string, string>? unavailable = null)
    {
        var movable = guests.Where(g => g.LocalResources.Count == 0).ToList();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in nodes.Where(n => n.Online && n.Name != sourceNode).Select(n => n.Name))
        {
            if (unavailable?.TryGetValue(node, out var reason) == true)
            {
                result[node] = reason;
                continue;
            }

            if (movable.Count == 0 || movable.Any(g => !(g.Refusals.TryGetValue(node, out var r) && r.Count > 0) && (g.AllowedNodes is null || g.AllowedNodes.Contains(node))))
                continue;
            result[node] = movable.Select(g => g.Refusals.TryGetValue(node, out var r) && r.Count > 0 ? r[0] : null).FirstOrDefault(r => r is not null)
                           ?? Messages.Placement_NoneAllowed;
        }

        return result;
    }
}

/// <summary>What the N+1 computation knows beyond the inventory: what ties each VM to its node, and the quorum.</summary>
/// <param name="Locality">By VMID (running VMs); a missing VM is assumed rehomable anywhere.</param>
/// <param name="Quorum">Cluster quorum, null if unknown (nothing is then claimed about it).</param>
internal sealed record CapacityContext(IReadOnlyDictionary<int, GuestLocality> Locality, QuorumDto? Quorum);

/// <summary>
///     Capacity report per node and test of losing a node (N+1). If a node goes down, its rehomable running
///     VMs must fit on the other online nodes, up to the threshold (100 % minus the reserve), based on the RAM actually
///     used by the receiving nodes, with a VM by VM placement (a VM cannot be cut in two: same logic as evacuation).
///     Calculation basis (<see cref="CapacityBasis" />): configured RAM (default, the worst case: each VM takes back all its memory on
///     restarting), or used RAM of the VMs (configured RAM for a VM whose used RAM Proxmox does not report). Both are computed,
///     the other basis is given as information when it concludes differently.
///     A VM with a local disk or a host device does not start again ("cannot be rehomed", counted apart); VMs under HA start again
///     on their own, the others have to be restarted by hand; without quorum after the loss, nothing starts again.
/// </summary>
internal static class CapacityCalculator
{
    private static readonly Dictionary<string, IReadOnlyList<string>> _NoRefusal = new(StringComparer.Ordinal);

    /// <summary>HA states of a VM that HA would not restart (ignored, stopped, in error).</summary>
    private static readonly string[] _HaNoRestart = ["ignored", "disabled", "stopped", "error", "request_stop"];

    public static (IReadOnlyList<NodeCapacityDto> Nodes, bool SurvivesNodeLoss, IReadOnlyList<string> Findings) Compute(
        IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, int reservePercent, CapacityContext? context = null,
        CapacityBasis basis = CapacityBasis.Configured, OvercommitThresholds? overcommit = null)
    {
        var thresholds = overcommit ?? OvercommitThresholds.Default;
        var locality = context?.Locality ?? new Dictionary<int, GuestLocality>();
        var quorumLost = context?.Quorum?.NodeLossBreaksQuorum == true;
        var real = guests.Where(g => !g.IsTemplate).ToLookup(g => g.Node, StringComparer.Ordinal);
        var result = nodes.Select(node =>
        {
            var onNode = real[node.Name].ToList();
            var running = onNode.Where(g => g.IsRunning).ToList();
            var pinned = new List<CapacityGuestDto>();
            var movable = new List<(GuestSummary Guest, IReadOnlySet<string>? Only)>();
            foreach (var guest in running)
            {
                var place = locality.GetValueOrDefault(guest.VmId);
                if (place?.BlockerText is { } reason)
                {
                    pinned.Add(new CapacityGuestDto
                    {
                        VmId = guest.VmId, Name = guest.Name, MemMax = guest.MemTotal, MemUsed = guest.MemUsed, Reason = reason.ToString(),
                        ReasonTexts = reason.InEachLanguage()
                    });
                }
                else
                    movable.Add((guest, place?.RestartNodes));
            }

            var others = nodes.Where(n => n.Online && n.Name != node.Name).Select(n => new PlacementNode(n.Name, true, n.MemUsed, n.MemTotal)).ToList();
            // Used RAM: the placement falls back by itself on the configured RAM of a VM whose used RAM is 0 (not reported).
            var planUsed = EvacuationPlanner.Plan(node.Name, others,
                movable.Select(m => new EvacuationCandidate(m.Guest.VmId, true, UsedOrConfigured(m.Guest), UsedOrConfigured(m.Guest), m.Only, _NoRefusal, [])),
                reservePercent);
            var planConfigured = EvacuationPlanner.Plan(node.Name, others,
                movable.Select(m => new EvacuationCandidate(m.Guest.VmId, true, m.Guest.MemTotal, m.Guest.MemTotal, m.Only, _NoRefusal, [])), reservePercent);
            var fitsUsed = !node.Online || planUsed.All(d => d.Target is not null);
            var fitsConfigured = !node.Online || planConfigured.All(d => d.Target is not null);
            var ramFits = basis == CapacityBasis.Used ? fitsUsed : fitsConfigured;
            var byId = movable.ToDictionary(m => m.Guest.VmId, m => m.Guest);
            var plan = basis == CapacityBasis.Used ? planUsed : planConfigured;
            IReadOnlyList<CapacityGuestDto> unplaced = node.Online
                ? plan.Where(d => d.Target is null).Select(d => byId[d.VmId])
                    .Select(g => new CapacityGuestDto { VmId = g.VmId, Name = g.Name, MemMax = g.MemTotal, MemUsed = g.MemUsed, Reason = Messages.Sante_N1_NoRoom })
                    .ToList()
                : [];
            // Without quorum after the loss, nothing starts again: neither placement, nor restart by HA, nor by hand.
            var restarts = node.Online && !quorumLost;
            // Simulation of the loss (report): where each rehomable VM would start again, in placement order (biggest first).
            IReadOnlyList<CapacityPlacementDto> placements = restarts
                ? plan.Select(d => (Decision: d, Guest: byId[d.VmId]))
                    .Select(p => new CapacityPlacementDto
                    {
                        VmId = p.Guest.VmId, Name = p.Guest.Name, Mem = BasisMem(p.Guest, basis), Target = p.Decision.Target, Ha = HaRestarts(p.Guest)
                    })
                    .ToList()
                : [];
            var receivers = others.Select(n => new CapacityReceiverDto(n.Name, Math.Max(0, Threshold(n.MemTotal, reservePercent) - n.MemUsed))).ToList();
            var lossUsed = movable.Sum(m => UsedOrConfigured(m.Guest));
            var lossConfigured = movable.Sum(m => m.Guest.MemTotal);
            var unknownUsed = movable.Count(m => m.Guest is { MemUsed: <= 0, MemTotal: > 0 });
            var ha = quorumLost ? [] : movable.Select(m => m.Guest).Where(HaRestarts).ToList();
            var manual = quorumLost ? [] : movable.Select(m => m.Guest).Where(g => !HaRestarts(g)).ToList();
            var verdict = !node.Online ? NodeLossVerdict.Absorbed
                : quorumLost ? NodeLossVerdict.QuorumLost
                : !ramFits ? NodeLossVerdict.NotAbsorbed
                : pinned.Count > 0 ? NodeLossVerdict.Partial
                : NodeLossVerdict.Absorbed;
            return new NodeCapacityDto
            {
                Node = node.Name,
                Online = node.Online,
                Cores = node.CpuCores,
                MemTotal = node.MemTotal,
                MemUsed = node.MemUsed,
                MemPeak = node.MemPeak,
                GuestsRunning = running.Count,
                GuestsTotal = onNode.Count,
                VcpuRunning = running.Sum(g => g.CpuCores),
                VcpuAll = onNode.Sum(g => g.CpuCores),
                VramRunning = running.Sum(g => g.MemTotal),
                VramAll = onNode.Sum(g => g.MemTotal),
                LossToAbsorb = lossConfigured,
                LossUsedMem = lossUsed,
                UnknownUsedGuests = unknownUsed,
                LossVerdict = verdict,
                LossAbsorbable = verdict == NodeLossVerdict.Absorbed,
                RamFits = ramFits,
                RamFitsUsed = fitsUsed,
                RamFitsConfigured = fitsConfigured,
                Receivers = receivers,
                Unplaced = unplaced,
                Placements = placements,
                LossSummary = node.Online
                    ? LossSummary(node.Name, basis == CapacityBasis.Used ? lossUsed : lossConfigured, basis, movable.Count, unknownUsed, receivers, unplaced,
                        reservePercent, ramFits)
                    : "",
                BasisNote = node.Online ? BasisNote(node.Name, basis, fitsUsed, fitsConfigured, lossUsed, lossConfigured) : null,
                HaRestart = ha.Count,
                // Same basis as the computation (tooltip of the "Loss" column): used RAM, or configured.
                HaRestartMem = ha.Sum(g => BasisMem(g, basis)),
                ManualRestart = manual.Count,
                ManualRestartMem = manual.Sum(g => BasisMem(g, basis)),
                NotRelocatable = pinned
            };
        }).ToList();

        var online = result.Where(n => n.Online).ToList();
        var findings = new List<string>();
        var blind = nodes.Where(n => n is { Online: true, StatsUnavailable: true }).Select(n => n.Name).ToList();
        if (blind.Count > 0)
            findings.Add(F(Messages.Capacity_NodeStatsUnknown, ObjectList.Block(blind)));
        if (quorumLost)
        {
            findings.Add(context!.Quorum!.TwoNodesWithoutQDevice
                ? Messages.N3_Capacity_QuorumTwoNodes
                : F(Messages.N3_Capacity_QuorumOffline, context.Quorum.OnlineNodes, context.Quorum.Nodes));
        }
        else if (context?.Quorum is { NodeLossBreaksQuorum: null } unknown)
            findings.Add(F(Messages.N3_Capacity_QuorumUnknown, unknown.QDeviceError ?? "?"));

        foreach (var n in online)
        {
            if (!n.RamFits)
                findings.Add(n.LossSummary);
            if (n.BasisNote is { } note)
                findings.Add(note);
            if (n.NotRelocatable.Count > 0)
            {
                findings.Add(F(n.NotRelocatable.Count == 1 ? Messages.N3_Capacity_NotRelocatableOne : Messages.N3_Capacity_NotRelocatable, n.Node, n.NotRelocatable.Count,
                    string.Join(Words.Semicolon, n.NotRelocatable.Select(g => $"{g.Name} ({g.Reason})"))));
            }

            if (n.CpuOvercommit > thresholds.CpuWarning)
                findings.Add(F(Messages.Capacity_CpuOvercommit, n.Node, n.CpuOvercommit));
            if (n.RamOvercommit > thresholds.RamWarning)
                findings.Add(F(Messages.Capacity_RamOvercommit, n.Node, n.RamOvercommit));
        }

        // Quorum known but holding uncertain (unreadable QDevice on 2 nodes): nothing is claimed, the cluster is not "green".
        var quorumUnknown = context?.Quorum is { NodeLossBreaksQuorum: null };
        return (result, !quorumUnknown && online.All(n => n.LossVerdict == NodeLossVerdict.Absorbed), findings);
    }

    /// <summary>Worst outcome of losing an online node.</summary>
    public static NodeLossVerdict Worst(IEnumerable<NodeCapacityDto> nodes) =>
        nodes.Where(n => n.Online).Select(n => n.LossVerdict).DefaultIfEmpty(NodeLossVerdict.Absorbed).Max();

    /// <summary>Would HA restart this VM elsewhere if its node went down? (managed by HA, and neither ignored, nor stopped, nor in error)</summary>
    public static bool HaRestarts(GuestSummary guest) => guest.HaState is { } state && !_HaNoRestart.Contains(state, StringComparer.Ordinal);

    /// <summary>Value of the "N+1 calculation basis" setting ("utilisee", "configuree"); any other value means configured RAM (the default).</summary>
    public static CapacityBasis ParseBasis(string? value) =>
        string.Equals(value, HealthSettings.CapacityBasisUsed, StringComparison.OrdinalIgnoreCase) ? CapacityBasis.Used : CapacityBasis.Configured;

    /// <summary>
    ///     "pve3: 332 GB used by its VMs; free up to 90 % on the others: 190 + 190 GB (pve1, pve2) → absorbed", with the VMs
    ///     with no room and the number of VMs whose used RAM is not known.
    /// </summary>
    internal static string LossSummary(string node, long loss, CapacityBasis basis, int guests, int unknownUsed, IReadOnlyList<CapacityReceiverDto> receivers,
        IReadOnlyList<CapacityGuestDto> unplaced, int reservePercent, bool fits)
    {
        if (guests == 0)
            return F(Messages.Sante_N1_Nothing, node);

        var free = receivers.Count == 0
            ? Messages.Sante_N1_NoReceiver
            : $"{Amounts(receivers.Select(r => r.Free).ToList())} ({string.Join(", ", receivers.Select(r => r.Node))})";
        var outcome = fits
            ? Messages.Sante_N1_Absorbed
            : unplaced.Count == 0
                ? Messages.Sante_N1_NotAbsorbed
                : F(Messages.Sante_N1_NotAbsorbedGuests,
                    string.Join(", ", unplaced.Select(g => $"{g.Name} ({Amounts([basis == CapacityBasis.Used ? MemoryBudget.GuestUsed(g.MemUsed, g.MemMax) : g.MemMax])})")));
        var text = F(basis == CapacityBasis.Used ? Messages.Sante_N1_SummaryUsed : Messages.Sante_N1_SummaryConfigured,
            node, Amounts([loss]), 100 - reservePercent, free, outcome);
        return basis == CapacityBasis.Used && unknownUsed > 0
            ? text + F(Messages.Sante_N1_UnknownUsed, unknownUsed)
            : text;
    }

    /// <summary>
    ///     Quantities in the same unit, given by the largest: [190 GiB, 190 GiB] → "190 + 190 Go", [332 GiB] → "332 Go";
    ///     a decimal only below 10 ("2,5 Go").
    /// </summary>
    internal static string Amounts(IReadOnlyList<long> values) => DisplayFormat.Amounts(values);

    /// <summary>RAM of a node usable before the threshold: 100 % minus the reserve (same computation as placement).</summary>
    private static long Threshold(long memTotal, int reservePercent) => MemoryBudget.Usable(memTotal, reservePercent);

    /// <summary>Used RAM reported by Proxmox, otherwise (0: unknown) the configured RAM.</summary>
    private static long UsedOrConfigured(GuestSummary guest) => MemoryBudget.GuestUsed(guest.MemUsed, guest.MemTotal);

    /// <summary>RAM of a VM in the N+1 calculation basis: used (configured if unknown), or configured.</summary>
    private static long BasisMem(GuestSummary guest, CapacityBasis basis) => basis == CapacityBasis.Used ? UsedOrConfigured(guest) : guest.MemTotal;

    /// <summary>The other calculation basis concludes differently: the used RAM fits, not the configured RAM (the risk, or the margin).</summary>
    internal static string? BasisNote(string node, CapacityBasis basis, bool fitsUsed, bool fitsConfigured, long lossUsed, long lossConfigured)
    {
        if (!fitsUsed || fitsConfigured)
            return null;
        return basis == CapacityBasis.Used
            ? F(Messages.Sante_N1_ConfiguredNote, Amounts([lossConfigured]), node)
            : F(Messages.Sante_N1_UsedNote, Amounts([lossUsed]), node);
    }
}

/// <summary>Heuristic for fixing the OS type: Linux VM declared "other" or without a type.</summary>
internal static partial class OsTypeHeuristics
{
    [GeneratedRegex("(ubuntu|debian|centos|redhat|rhel|fedora|suse|arch|mint|kali|alpine|rocky|alma|oracle|linux|docker|k8s|kube)",
        RegexOptions.IgnoreCase)]
    private static partial Regex LinuxName();

    public static bool NeedsReview(string? osType) => string.IsNullOrEmpty(osType) || osType == "other";

    /// <summary>Reason that designates the VM as Linux, or null.</summary>
    public static string? LinuxHint(string name, IReadOnlyDictionary<string, string> config)
    {
        if (LinuxName().Match(name) is { Success: true } match)
            return F(Messages.OsType_HintName, match.Value);
        if (config.Values.Any(v => v.Contains("cloudinit", StringComparison.OrdinalIgnoreCase)))
            return Messages.OsType_HintCloudInit;
        return config.Values.Any(v => v.Contains("format=qcow2", StringComparison.OrdinalIgnoreCase)) ? Messages.OsType_HintQcow2 : null;
    }
}

/// <summary>Pool as seen by the PG computation.</summary>
/// <param name="Name">Pool name.</param>
/// <param name="Size">Replicas (size; k+m in erasure coding).</param>
/// <param name="PgNum">Current pg_num.</param>
/// <param name="BytesUsed">Raw usage, replication included (bytes_used of ceph df).</param>
/// <param name="TargetRatio">target_size_ratio (null or 0: no ratio).</param>
/// <param name="TargetBytes">target_size_bytes (data before replication), ignored when a ratio is set.</param>
/// <param name="RawUsedRate">Replication factor: size, or (k+m)/k in erasure coding; 0 if unknown.</param>
/// <param name="Rule">Name of the pool's CRUSH rule.</param>
internal sealed record CephPgPool(string Name, int Size, int PgNum, long BytesUsed, double? TargetRatio = null, long? TargetBytes = null,
    double RawUsedRate = 0, string? Rule = null);

/// <summary>OSD as seen by the PG computation: CRUSH buckets from the root to the host, device class, in/out, raw size.</summary>
internal sealed record CephPgOsd(int Id, IReadOnlyList<string> Buckets, string? DeviceClass, bool In, long Total);

/// <summary>Advised PGs for a pool.</summary>
/// <param name="Osds">OSDs counted (those of the CRUSH rule, preferably "in").</param>
/// <param name="Share">Share of data retained among the pools of the same OSDs.</param>
/// <param name="Recommended">Recommended pg_num (0: no recommendation).</param>
/// <param name="Advice">Gap between pg_num and the recommendation.</param>
/// <param name="Steps">Large increase: pg_num values to apply one after the other, up to the recommendation.</param>
/// <param name="BackfillBytes">Order of magnitude of the raw data copied to reach the recommendation.</param>
/// <param name="DeviceClass">Device class of the rule (null: all classes).</param>
/// <param name="ByRule">False if the CRUSH rule could not be resolved: all OSDs are counted.</param>
internal sealed record CephPgResult(int Osds, double Share, int Recommended, CephPgAdvice Advice, IReadOnlyList<int> Steps, long BackfillBytes,
    string? DeviceClass, bool ByRule);

/// <summary>
///     Recommended PGs per pool (PGcalc formula): ~100 PGs per OSD of the pool's CRUSH rule, split between the pools
///     of those OSDs according to their share of data, divided by replication, rounded to a power of 2, 16 minimum.
///     <list type="bullet">
///         <item>Share of data: usage of each pool among those of the same OSDs. As soon as a pool has a target ratio
///         (target_size_ratio), the others keep their actual usage (share of raw capacity, like the Ceph autoscaler) and the
///         pools with a ratio split the rest in proportion to their ratio, never less than their own usage.</item>
///         <item>OSDs counted by CRUSH rule (bucket and device class of "step take"), not all classes combined.</item>
///         <item>Increase by a factor of 4 or more: significant backfill, to be done in steps (double, wait for HEALTH_OK, start again).</item>
///     </list>
/// </summary>
internal static class CephPgCalculator
{
    public const int TargetPgPerOsd = 100;

    /// <summary>Minimum per pool, even empty or without a share of data (announced by the documentation).</summary>
    public const int MinPgPerPool = 16;

    /// <summary>From this increase factor on (two doublings), proceed in steps.</summary>
    public const int StrongIncreaseFactor = 4;

    private const int MaxPgPerPool = 32768;

    /// <summary>Recommended PGs: (OSD × 100 × share) / replicas, nearest power of 2, 16 minimum; 0 without OSDs or without replication.</summary>
    public static int Recommended(int osds, int size, double dataShare)
    {
        if (osds <= 0 || size <= 0)
            return 0;
        var raw = TargetPgPerOsd * osds * Math.Max(0, dataShare) / size;
        var power = Math.Pow(2, Math.Round(Math.Log2(Math.Max(raw, 1))));
        return (int)Math.Clamp(power, MinPgPerPool, MaxPgPerPool);
    }

    /// <summary>
    ///     Data shares of pools that share the same OSDs. Without a target ratio: share of usage (equal shares if everything is empty).
    ///     With ratio(s): the pools without a ratio keep their actual usage (share of raw capacity); those with a ratio split the
    ///     rest in proportion to their ratio, without going below their own usage.
    /// </summary>
    /// <param name="pools">Target ratio and raw usage of each pool.</param>
    /// <param name="capacity">Raw capacity of the pools' OSDs (0 if unknown: the total usage is used as the base).</param>
    public static IReadOnlyList<double> Shares(IReadOnlyList<(double? TargetRatio, long Used)> pools, long capacity)
    {
        if (pools.Count == 0)
            return [];
        var used = pools.Sum(p => (double)Math.Max(0, p.Used));
        var ratios = pools.Sum(p => p.TargetRatio is { } ratio and > 0 ? ratio : 0);
        if (ratios <= 0)
            return used > 0 ? pools.Select(p => Math.Max(0, p.Used) / used).ToList() : pools.Select(_ => 1.0 / pools.Count).ToList();

        var basis = capacity > 0 ? capacity : Math.Max(used, 1);
        var actual = pools.Select(p => Math.Clamp(Math.Max(0, p.Used) / basis, 0, 1)).ToList();
        var rest = Math.Max(0, 1 - pools.Select((p, i) => p.TargetRatio is > 0 ? 0 : actual[i]).Sum());
        return pools.Select((p, i) => p.TargetRatio is { } ratio and > 0 ? Math.Max(actual[i], rest * ratio / ratios) : actual[i]).ToList();
    }

    /// <summary>
    ///     Advised PGs for each pool (same order). Pools are grouped by the OSDs of their CRUSH rule; without an OSD tree or without
    ///     rules, all pools share all OSDs (clusterOsds, clusterCapacity).
    /// </summary>
    public static IReadOnlyList<CephPgResult> Compute(IReadOnlyList<CephPgPool> pools, IReadOnlyList<CephPgOsd>? osds, IReadOnlyList<CephCrushRule>? rules,
        long clusterCapacity, int clusterOsds)
    {
        var targets = pools.Select(p => Target(p, osds, rules)).ToList();
        var results = new CephPgResult[pools.Count];
        foreach (var group in Enumerable.Range(0, pools.Count).GroupBy(i => targets[i].Key, StringComparer.Ordinal))
        {
            var indexes = group.ToList();
            var set = targets[indexes[0]].Osds;
            // "in" OSDs (those that hold data); all of them if none is.
            var members = set?.Any(o => o.In) == true ? set.Where(o => o.In).ToList() : set;
            var count = members?.Count ?? clusterOsds;
            var capacity = members?.Sum(o => o.Total) is { } total and > 0 ? total : clusterCapacity;
            var shares = Shares(indexes.Select(i => (pools[i].TargetRatio, Used(pools[i]))).ToList(), capacity);
            for (var k = 0; k < indexes.Count; k++)
            {
                var pool = pools[indexes[k]];
                var recommended = Recommended(count, pool.Size, shares[k]);
                var advice = Advise(pool.PgNum, recommended);
                results[indexes[k]] = new CephPgResult(count, shares[k], recommended, advice,
                    advice == CephPgAdvice.StrongIncrease ? Steps(pool.PgNum, recommended) : [], BackfillBytes(pool.PgNum, recommended, pool.BytesUsed),
                    targets[indexes[k]].DeviceClass, targets[indexes[k]].ByRule);
            }
        }

        return results;
    }

    /// <summary>Gap by a factor of 2 or more reported; increase by a factor of 4 or more: large (steps).</summary>
    public static CephPgAdvice Advise(int current, int recommended)
    {
        if (recommended <= 0)
            return CephPgAdvice.Unknown;
        if (current <= 0)
            return CephPgAdvice.Increase;
        if (recommended >= (long)current * StrongIncreaseFactor)
            return CephPgAdvice.StrongIncrease;
        if (recommended >= (long)current * 2)
            return CephPgAdvice.Increase;
        return (long)recommended * 2 <= current ? CephPgAdvice.Decrease : CephPgAdvice.Ok;
    }

    /// <summary>Steps of an increase: next power of 2, then we double up to the recommendation (included).</summary>
    public static IReadOnlyList<int> Steps(int current, int recommended)
    {
        if (current <= 0 || recommended <= current)
            return [];
        var steps = new List<int>();
        var next = 1;
        while (next <= current)
            next *= 2;
        for (; next < recommended; next *= 2)
            steps.Add(next);
        steps.Add(recommended);
        return steps;
    }

    /// <summary>
    ///     Data copied if pg_num goes from current to recommended: the PGs created (or merged) change OSDs, that is about
    ///     (1 - smaller / larger) of the raw data of the pool. Order of magnitude, to judge the duration of the backfill.
    /// </summary>
    public static long BackfillBytes(int current, int recommended, long bytesUsed)
    {
        if (current <= 0 || recommended <= 0 || current == recommended || bytesUsed <= 0)
            return 0;
        var (low, high) = current < recommended ? (current, recommended) : (recommended, current);
        return (long)(bytesUsed * (1 - (double)low / high));
    }

    /// <summary>Usage retained: raw, or target_size_bytes × replication if larger (without a ratio), like the Ceph autoscaler.</summary>
    private static long Used(CephPgPool pool) =>
        pool.TargetRatio is not > 0 && pool.TargetBytes is { } target and > 0 && pool.RawUsedRate > 0
            ? Math.Max(pool.BytesUsed, (long)(target * pool.RawUsedRate))
            : pool.BytesUsed;

    /// <summary>OSDs of a pool: those targeted by its CRUSH rule (bucket of "step take" among their ancestors, class), otherwise all.</summary>
    private static (string Key, IReadOnlyList<CephPgOsd>? Osds, string? DeviceClass, bool ByRule) Target(CephPgPool pool, IReadOnlyList<CephPgOsd>? osds,
        IReadOnlyList<CephCrushRule>? rules)
    {
        var rule = pool.Rule is null ? null : rules?.FirstOrDefault(r => r.Name == pool.Rule);
        if (osds is null || rule is null || rule.Takes.Count == 0)
            return ("*", osds, null, false);
        var set = osds.Where(o => rule.Takes.Any(t => o.Buckets.Contains(t.Bucket) && (t.DeviceClass is null || t.DeviceClass == o.DeviceClass))).ToList();
        var classes = rule.Takes.Select(t => t.DeviceClass).Distinct().ToList();
        return (string.Join(',', set.Select(o => o.Id).Order()), set, classes.Count == 1 ? classes[0] : null, true);
    }
}

/// <summary>Analysis of apt packages (phase 1 of maintenance).</summary>
internal static class UpdatesAnalyzer
{
    public static bool IsKernel(string package) => Entities.Services.PackageListRules.IsKernel(package);

    public static bool IsCeph(string package) =>
        package.StartsWith("ceph", StringComparison.Ordinal) || package.Contains("rados", StringComparison.Ordinal) ||
        package.Contains("rbd", StringComparison.Ordinal) || package.Contains("rgw", StringComparison.Ordinal);
}
