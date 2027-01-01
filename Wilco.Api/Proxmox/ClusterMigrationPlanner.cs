using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>A VM of the cluster for the migration plan: where it is, its RAM, HA, and its migration constraints (GET …/migrate).</summary>
internal sealed record ClusterPlanGuest(
    int VmId,
    string Name,
    GuestType Type,
    string Node,
    bool Running,
    long MemUsed,
    long MemMax,
    string? HaState,
    EvacuationCandidate Candidate,
    StoppedDiskMove? DiskMove = null);

/// <summary>
///     Stopped VM on a local disk with no storage of the same type on any node (nothing can receive it): the nodes that refuse it for that, the
///     size of its local disks and the shared storages of its node where they could go.
/// </summary>
internal sealed record StoppedDiskMove(IReadOnlyList<string> Nodes, long Needed, IReadOnlyList<StorageSummary> Shared);

/// <summary>Choices of the plan: reserve and thresholds, non-migratable VMs, powered-off VMs, variant, HA maintenance.</summary>
/// <param name="ReservePercent">RAM kept free on each target (100 − maintenance cap).</param>
/// <param name="WarningPercent">Health threshold: above it, the reserve is being eaten into (orange).</param>
/// <param name="DeleteSnapshots">The snapshots that block a migration (local disk) are deleted: the VM goes.</param>
/// <param name="NonMigratable">VMs that cannot go: refuse, or shut them down during the step.</param>
/// <param name="ShutdownVmIds">VMs shut down during their server's step ("Shut it down during step N").</param>
/// <param name="KeepMoved">Variant: VMs do not come back between two servers.</param>
/// <param name="HaMaintenance">
///     Each server goes into HA maintenance once emptied (evacuate, then HA): its VMs under HA go to the plan's target like the
///     others; HA only moves those that the plan leaves.
/// </param>
/// <param name="LocalDisks">VMs on a local disk, choice per VM: migrated with their disks, or left and shut down during the step.</param>
/// <param name="LocalDiskStorages">Stopped VM whose disk is moved to a shared storage: the chosen storage (missing: Ceph if the space is safe).</param>
/// <param name="StoppedStayVmIds">Stopped VMs and containers left on their server: they do not go (neither counted nor judged).</param>
/// <param name="MoveOnly">"Move only": the server does not restart, a VM left on its local disk stays on.</param>
/// <param name="LocalDiskMigrateMax">Default choice for a missing VM: migrated if its local disks total at most this (bytes), shut down beyond.</param>
/// <param name="SnapshotsSeen">Snapshots the person saw: only these are deleted, one taken since keeps its VM in place (null: not compared).</param>
/// <param name="DeleteSnapshotVmIds">VMs whose blocking snapshots are deleted, chosen one by one.</param>
internal sealed record ClusterPlanOptions(
    int ReservePercent,
    int WarningPercent,
    bool DeleteSnapshots = false,
    MaintenanceNonMigratable NonMigratable = MaintenanceNonMigratable.Cancel,
    IReadOnlyCollection<int>? ShutdownVmIds = null,
    bool KeepMoved = false,
    bool HaMaintenance = true,
    IReadOnlyDictionary<int, MaintenanceLocalDisks>? LocalDisks = null,
    long LocalDiskMigrateMax = long.MaxValue,
    bool MoveOnly = false,
    IReadOnlyDictionary<int, string>? LocalDiskStorages = null,
    IReadOnlyCollection<int>? StoppedStayVmIds = null,
    IReadOnlyDictionary<int, IReadOnlyList<string>>? SnapshotsSeen = null,
    IReadOnlyCollection<int>? DeleteSnapshotVmIds = null);

/// <summary>
///     Migration plan for "The whole cluster", simulated before launch (pure core, tested): each server, in the chosen order, is emptied by
///     <see cref="EvacuationPlanner.Plan" /> (the rules of "Where the VMs go" and of the evacuation that will be launched: used RAM, freest
///     target, reserve kept), on the RAM left by the previous steps. By default each server gets its VMs back before the next one (RAM returns
///     to what it was before); variant <see cref="ClusterPlanOptions.KeepMoved" />: they stay where they went (a step that shuts down VMs
///     still brings them back: "Bring back" is forced so they can be started again).
///     Verdict: impossible at the first step where a running VM has no room or cannot leave (unless shut down, or moved by HA); reserve
///     breached when a target goes above the Health threshold; feasible otherwise.
/// </summary>
internal static class ClusterMigrationPlanner
{
    /// <param name="order">Servers to process, in order (a skipped server has no step).</param>
    /// <param name="nodes">Cluster nodes, today's RAM.</param>
    /// <param name="guests">VMs and containers of the cluster (templates excluded).</param>
    /// <param name="unavailable">Nodes that receive nothing for a given source (in maintenance, HA maintenance), with the reason.</param>
    /// <param name="options">Reserve, thresholds and choices.</param>
    /// <param name="haMaster">HA master (marked on its line).</param>
    /// <param name="groups">
    ///     "Zone by zone": servers shut down together (each group contiguous in <paramref name="order" />). Within a group, no server
    ///     receives the VMs of another and no VM comes back before the last one is emptied: the RAM of each step counts the whole group as
    ///     empty. Null, or groups of a single server: the previous plan, field for field.
    /// </param>
    public static ClusterPlanDto Plan(IReadOnlyList<string> order, IReadOnlyList<PlacementNode> nodes, IReadOnlyList<ClusterPlanGuest> guests,
        Func<string, IReadOnlyDictionary<string, string>> unavailable, ClusterPlanOptions options, string? haMaster = null,
        IReadOnlyList<IReadOnlyList<string>>? groups = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(unavailable);
        ArgumentNullException.ThrowIfNull(options);
        var ceiling = 100 - Math.Clamp(options.ReservePercent, 0, 100);
        var shutdown = (options.ShutdownVmIds ?? []).ToHashSet();
        var memory = nodes.ToDictionary(n => n.Name, n => n.MemUsed, StringComparer.Ordinal);
        var location = guests.ToDictionary(g => g.VmId, g => g.Node);
        var today = GuestMemory(guests, location);
        // Stopped VMs whose local disk first goes to a shared storage: they then migrate like the others.
        var moves = DiskMoves(guests, options);
        var steps = new List<ClusterPlanStepDto>();
        // VMs that came back to the previous step's server after its maintenance: they were not there, so "arriving";
        // after a group shut down together, those of each of its servers.
        var back = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
        // VMs that left a group shut down together, kept elsewhere until its last server: (VM, origin server).
        var held = new List<(Row Row, string Origin)>();

        foreach (var (source, index) in order.Select((n, i) => (n, i + 1)))
        {
            var placement = nodes.Select(n => new PlacementNode(n.Name, n.Online, Math.Max(0, memory[n.Name]), n.MemTotal)).ToList();
            var zone = groups?.FirstOrDefault(g => g.Count > 1 && g.Contains(source, StringComparer.Ordinal));
            var refused = zone is null ? unavailable(source) : WithPeers(unavailable(source), zone, source);
            var onNode = guests.Where(g => location[g.VmId] == source).OrderBy(g => g.VmId).ToList();
            onNode = [.. onNode.Select(g => AfterDiskMove(g, moves))];
            var decisions = EvacuationPlanner.Plan(source, placement, onNode.Select(g => Moved(g, source)), options.ReservePercent, refused)
                .ToDictionary(d => d.VmId);

            var rows = onNode.Select(g => Decide(g, decisions[g.VmId], shutdown, options, ceiling)).ToList();
            var leaving = rows.Where(r => r.Guest.Migratable && r.Guest.Target is not null).ToList();
            rows = ByHa(source, placement, rows, leaving, onNode, refused, options, ceiling);
            // Targets with unreadable RAM (Sys.Audit right): "no room" would be wrong, we don't know; never a computation on 0.
            var blind = placement.Where(n => n.Online && !n.MemKnown && n.Name != source).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
            rows = Unreadable(rows, blind);
            // RAM of a target after the step: the VMs leaving for it, and those HA will put there.
            var landing = rows.Where(r => r.Destination is not null).ToList();
            var added = landing.Where(r => r.Running).GroupBy(r => r.Destination!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Memory), StringComparer.Ordinal);
            var arriving = landing.GroupBy(r => r.Destination!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var stuck = rows.Where(r => r.Stuck is not null).ToList();

            var present = GuestMemory(guests, location);
            var loads = placement.Where(n => n.Online && n.Name != source).OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => new ClusterPlanLoadDto
            {
                Node = n.Name, MemUsed = n.MemUsed, MemTotal = n.MemTotal, MemAdded = added.GetValueOrDefault(n.Name),
                MemGuests = present.GetValueOrDefault(n.Name) - Returned(back, n.Name),
                MemReturned = Returned(back, n.Name),
                Returned = back.GetValueOrDefault(n.Name)?.Count ?? 0,
                ReturnedStopped = back.GetValueOrDefault(n.Name)?.Count(r => !r.Running) ?? 0,
                Arriving = arriving.GetValueOrDefault(n.Name)?.Count ?? 0,
                ArrivingStopped = arriving.GetValueOrDefault(n.Name)?.Count(r => !r.Running) ?? 0,
                ArrivingUnread = arriving.GetValueOrDefault(n.Name)?.Count(r => r.Running && r.Unread) ?? 0,
                ArrivingByHa = arriving.GetValueOrDefault(n.Name)?.Count(r => r.Guest.HaMoved) ?? 0,
                Unavailable = refused.GetValueOrDefault(n.Name) ?? (n.MemKnown ? null : Messages.Placement_NodeRamUnknown)
            }).ToList();
            var receiving = loads.Where(l => l is { MemAdded: > 0, MemTotal: > 0 }).ToList();
            var hot = receiving.Where(l => After(l) * 100 > options.WarningPercent).OrderByDescending(After).FirstOrDefault();
            // "At most": the most loaded node of the step, whether it receives RAM or not ("at most 0 %" when the VMs
            // leaving are stopped).
            var peak = loads.Where(l => l.MemTotal > 0).Select(After).DefaultIfEmpty(0).Max();
            var verdict = stuck.Count > 0 ? ClusterPlanVerdict.Impossible : hot is not null ? ClusterPlanVerdict.Reserve : ClusterPlanVerdict.Feasible;

            steps.Add(new ClusterPlanStepDto
            {
                Number = index, Node = source, Verdict = verdict,
                Reason = verdict switch
                {
                    ClusterPlanVerdict.Impossible => StuckReason(stuck, ceiling),
                    ClusterPlanVerdict.Reserve => F(Messages.ClusterPlan_Hot, hot!.Node, DisplayFormat.CompactPercent(After(hot)), options.WarningPercent),
                    _ => null
                },
                Loads = loads,
                Guests = [.. rows.Select(r => r.Guest)],
                RamUnreadable = stuck.Any(r => r.BlindRam),
                UnreadableNodes = stuck.Any(r => r.BlindRam) ? blind : [],
                Targets = Targets(loads, guests, location, stuck.Count > 0),
                ShutdownSuggestion = [.. stuck.Where(r => r.NoRoom).Select(r => r.Guest.VmId)],
                Leaving = leaving.Count + rows.Count(r => r.Guest.HaMoved),
                ShutDown = rows.Count(r => r.Guest.ShutdownChosen),
                Peak = peak
            });

            // Variant: the VMs stay where they went, HA included (wilco migrated them, leaving HA maintenance does not
            // recall them); a step that shuts down VMs brings them all back ("Bring back" forced). A VM that HA moved itself
            // (left by the plan) still comes back: leaving HA maintenance recalls it to its server.
            var retained = new HashSet<int>();
            if (options.KeepMoved && rows.All(r => !r.Guest.ShutdownChosen))
            {
                foreach (var row in leaving)
                {
                    retained.Add(row.Guest.VmId);
                    location[row.Guest.VmId] = row.Guest.Target!;
                    if (row.Running)
                    {
                        // Target: allocated RAM (cautious); source: only what the VM actually occupied there (the system, Ceph, ZFS stay).
                        memory[row.Guest.Target!] += row.Memory;
                        memory[source] -= row.Freed;
                    }
                }
            }

            // The other VMs that moved come back to this server: they will be "arriving" at the next step.
            var returning = landing.Where(r => !retained.Contains(r.Guest.VmId)).ToList();
            back = [];
            if (zone is not null && order.Skip(index).Any(n => zone.Contains(n, StringComparer.Ordinal)))
            {
                // Group shut down together, one of its servers is still to be emptied: nothing comes back, RAM stays where it went.
                foreach (var row in returning)
                {
                    held.Add((row, source));
                    location[row.Guest.VmId] = row.Destination!;
                    if (row.Running)
                    {
                        memory[row.Destination!] += row.Memory;
                        memory[source] -= row.Freed;
                    }
                }

                continue;
            }

            // Last server of the group: all its VMs kept elsewhere come back, each to its own server.
            foreach (var (row, origin) in held)
            {
                location[row.Guest.VmId] = origin;
                if (row.Running)
                {
                    memory[row.Destination!] -= row.Memory;
                    memory[origin] += row.Freed;
                }
            }

            foreach (var (row, origin) in held.Concat(returning.Select(r => (Row: r, Origin: source))))
            {
                if (!back.TryGetValue(origin, out var returned))
                    back[origin] = returned = [];
                returned.Add(row);
            }

            held.Clear();
        }

        var blocked = steps.FirstOrDefault(s => s.Verdict == ClusterPlanVerdict.Impossible);
        var reserve = steps.FirstOrDefault(s => s.Verdict == ClusterPlanVerdict.Reserve);
        var top = steps.SelectMany(s => s.Loads.Where(l => l.MemTotal > 0)).OrderByDescending(After).FirstOrDefault();
        return new ClusterPlanDto
        {
            LocalDiskGuests =
            [
                .. guests.Where(g => g.Candidate.LocalStorages is { Count: > 0 }).OrderByDescending(g => g.Candidate.LocalDiskTotal).ThenBy(g => g.VmId)
                    .Select(g => new ClusterLocalDiskGuestDto
                    {
                        VmId = g.VmId, Name = g.Name, Node = g.Node, Largest = g.Candidate.LocalDiskLargest, Total = g.Candidate.LocalDiskTotal,
                        Choice = moves.TryGetValue(g.VmId, out var move) ? (move.Storage is null ? MaintenanceLocalDisks.Shutdown : MaintenanceLocalDisks.MoveDisk)
                            : LocalChoice(g, options),
                        DiskTargets = move?.Targets ?? [], MoveStorage = move?.Storage, ReplacedStorage = move?.Replaced
                    })
            ],
            StoppedGuests =
            [
                .. guests.Where(g => !g.Running && g.Candidate.LocalStorages is not { Count: > 0 } && order.Contains(g.Node, StringComparer.Ordinal))
                    .OrderBy(g => g.Node, StringComparer.Ordinal).ThenBy(g => g.VmId)
                    .Select(g => new ClusterStoppedGuestDto
                    {
                        VmId = g.VmId, Name = g.Name, Node = g.Node, Stays = MaintenanceStoppedRules.Stays(false, g.VmId, options.StoppedStayVmIds)
                    })
            ],
            Verdict = blocked is not null ? ClusterPlanVerdict.Impossible : reserve is not null ? ClusterPlanVerdict.Reserve : ClusterPlanVerdict.Feasible,
            BlockedStep = blocked?.Number,
            Reason = blocked is not null
                ? F(Messages.ClusterPlan_Blocked, blocked.Number, blocked.Node, blocked.Reason)
                : reserve is not null ? F(Messages.ClusterPlan_ReserveAt, reserve.Reason, reserve.Number) : null,
            Peak = top is null ? 0 : After(top),
            PeakNode = top?.Node,
            Nodes =
            [
                .. nodes.Select(n => new ClusterPlanNodeDto
                {
                    Node = n.Name, MemUsed = n.MemUsed, MemGuests = today.GetValueOrDefault(n.Name), MemTotal = n.MemTotal, HaMaster = n.Name == haMaster
                })
            ],
            Steps = steps,
            CeilingPercent = ceiling,
            WarningPercent = options.WarningPercent,
            KeepMoved = options.KeepMoved
        };
    }

    /// <summary>
    ///     Why the step is impossible, each cause once: the VMs with no room under the ceiling in a single sentence ("a (8 GB) and
    ///     b (4 GB) fit on no node under the 80 % ceiling"), then the other, distinct reasons.
    /// </summary>
    /// <summary>RAM of the running VMs that came back to this server since the previous step.</summary>
    private static long Returned(Dictionary<string, List<Row>> back, string node) =>
        back.GetValueOrDefault(node)?.Where(r => r.Running).Sum(r => r.Memory) ?? 0;

    /// <summary>Nodes refused for a source of a group shut down together: the previous ones, plus the other servers of the group (they stop with it).</summary>
    private static Dictionary<string, string> WithPeers(IReadOnlyDictionary<string, string> refused, IReadOnlyList<string> zone, string source)
    {
        var merged = new Dictionary<string, string>(refused, StringComparer.Ordinal);
        foreach (var peer in zone.Where(n => n != source))
            merged.TryAdd(peer, Messages.Zone_Peer);
        return merged;
    }

    private static string StuckReason(IReadOnlyList<Row> stuck, int ceiling)
    {
        var noRoom = stuck.Where(r => r is { NoRoom: true, Stuck: not null }).ToList();
        var parts = new List<string>();
        if (noRoom.Count == 1)
            parts.Add(noRoom[0].Stuck!);
        else if (noRoom.Count > 1)
        {
            parts.Add(F(Messages.ClusterPlan_NoRoomMany,
                MaintenancePlanner.StuckNames(noRoom.Select(r => $"{r.Guest.Name} ({DisplayFormat.Bytes(r.Memory)})"), 3), ceiling));
        }

        parts.AddRange(stuck.Where(r => !(r is { NoRoom: true, Stuck: not null })).Select(r => r.Stuck!));
        return string.Join(Words.Semicolon, parts.Distinct());
    }

    /// <summary>RAM of a target after the step (0 to 1).</summary>
    public static double After(ClusterPlanLoadDto load) => DisplayFormat.Ratio(load.MemUsed + load.MemAdded, load.MemTotal);

    /// <summary>Used RAM of the running VMs of each node, where they are at this step.</summary>
    private static Dictionary<string, long> GuestMemory(IReadOnlyList<ClusterPlanGuest> guests, IReadOnlyDictionary<int, string> location) =>
        guests.Where(g => g.Running).GroupBy(g => location[g.VmId], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(x => MaintenancePlanner.ArrivalMemory(x.MemUsed, x.MemMax, x.Type == GuestType.Lxc)), StringComparer.Ordinal);

    /// <summary>
    ///     A VM that arrived from another server (variant): Proxmox does not list the node it is on among its allowed nodes; its origin
    ///     server becomes an allowed target again.
    /// </summary>
    private static EvacuationCandidate Moved(ClusterPlanGuest guest, string source) =>
        guest.Node == source || guest.Candidate.AllowedNodes is not { } allowed
            ? guest.Candidate
            : guest.Candidate with { AllowedNodes = allowed.Append(guest.Node).ToHashSet(StringComparer.Ordinal) };

    /// <summary>
    ///     Choices for the stopped VMs with a local disk and no compatible storage (<see cref="StoppedDiskMove" />), largest first: the shared
    ///     storage chosen for their disk, or none (left on their node).
    /// </summary>
    private static IReadOnlyDictionary<int, MaintenanceLocalDiskRules.MovePlan> DiskMoves(IReadOnlyList<ClusterPlanGuest> guests, ClusterPlanOptions options) =>
        MaintenanceLocalDiskRules.ResolveMoves(
            guests.Where(g => g.DiskMove is not null).OrderByDescending(g => g.DiskMove!.Needed).ThenBy(g => g.VmId)
                .Select(g => new MaintenanceLocalDiskRules.MoveCase(g.VmId, g.DiskMove!.Needed, g.DiskMove.Shared)),
            options.LocalDisks, options.LocalDiskStorages);

    /// <summary>
    ///     VM whose disk is first moved to a shared storage: at its step, it no longer has a local disk, and the nodes that refused it
    ///     because of its storage accept it.
    /// </summary>
    private static ClusterPlanGuest AfterDiskMove(ClusterPlanGuest guest, IReadOnlyDictionary<int, MaintenanceLocalDiskRules.MovePlan> moves)
    {
        if (guest.DiskMove is not { } move || !moves.TryGetValue(guest.VmId, out var plan) || plan.Storage is null)
            return guest;
        var candidate = guest.Candidate;
        return guest with
        {
            Candidate = candidate with
            {
                LocalStorages = [], LocalDiskLargest = 0, LocalDiskTotal = 0,
                Refusals = candidate.Refusals.Where(r => !move.Nodes.Contains(r.Key, StringComparer.Ordinal)).ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal),
                AllowedNodes = candidate.AllowedNodes?.Concat(move.Nodes).ToHashSet(StringComparer.Ordinal)
            }
        };
    }

    /// <summary>Choice for a VM on a local disk: the person's, otherwise the threshold default.</summary>
    private static MaintenanceLocalDisks LocalChoice(ClusterPlanGuest g, ClusterPlanOptions options) =>
        MaintenanceLocalDiskRules.Choice(g.VmId, g.Candidate.LocalDiskTotal, options.LocalDisks, options.LocalDiskMigrateMax);

    /// <summary>
    ///     A VM at its step; HaTarget: VM moved by HA with no room under the ceiling, the host where HA will put it (the freest), so that its
    ///     RAM is counted.
    /// </summary>
    private sealed record Row(MaintenanceGuestDto Guest, bool Running, long Memory, string? Stuck, bool NoRoom, string? HaTarget = null, bool Unread = false,
        bool BlindRam = false, long Used = -1)
    {
        /// <summary>RAM given back to the source when the VM leaves: its actually used RAM (at most the footprint), the footprint if unreadable.</summary>
        public long Freed => Used > 0 ? Math.Min(Used, Memory) : Memory;

        /// <summary>Node that receives the VM at this step (migrated, or put there by HA), null if it stays.</summary>
        public string? Destination => Guest.Migratable ? Guest.Target : HaTarget;
    }

    /// <summary>
    ///     Running VM with "no room" while some targets have unreadable RAM: we don't know, this is not "no room" (no shutdown
    ///     offered). Same reason for all, given once.
    /// </summary>
    private static List<Row> Unreadable(List<Row> rows, IReadOnlyList<string> blind)
    {
        if (blind.Count == 0)
            return rows;
        var why = F(Messages.ClusterPlan_RamUnreadable, ObjectList.Block(blind));
        return [.. rows.Select(r => r is { Stuck: not null, NoRoom: true } ? r with { Stuck = why, NoRoom = false, BlindRam = true } : r)];
    }

    /// <summary>
    ///     Running VMs that HA moves itself for lack of room under the ceiling (HA maintenance): HA still puts them on the freest host,
    ///     ignoring the ceiling, as long as its physical RAM holds them (after the VMs already placed); their RAM is counted there, otherwise
    ///     it would vanish from the plan (Lab). With no host able to hold them, they have no room.
    /// </summary>
    private static List<Row> ByHa(string source, IReadOnlyList<PlacementNode> placement, List<Row> rows, IReadOnlyList<Row> leaving,
        IReadOnlyList<ClusterPlanGuest> onNode, IReadOnlyDictionary<string, string> refused, ClusterPlanOptions options, int ceiling)
    {
        var ha = rows.Where(r => r is { Running: true, Guest.HaMoved: true }).Select(r => r.Guest.VmId).ToHashSet();
        if (ha.Count == 0)
            return rows;
        var placed = leaving.Where(r => r.Running).GroupBy(r => r.Guest.Target!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Memory), StringComparer.Ordinal);
        var after = placement.Select(n => n with { MemUsed = n.MemUsed + placed.GetValueOrDefault(n.Name) }).ToList();
        var decisions = EvacuationPlanner.Plan(source, after, onNode.Where(g => ha.Contains(g.VmId)).Select(g => Moved(g, source)), options.ReservePercent,
            refused, ha).ToDictionary(d => d.VmId);
        return
        [
            .. rows.Select(r => !decisions.TryGetValue(r.Guest.VmId, out var d) ? r
                : d.Target is { } target ? r with { HaTarget = target }
                : r with
                {
                    Guest = r.Guest with { HaMoved = false },
                    Stuck = F(Messages.ClusterPlan_NoRoom, r.Guest.Name, DisplayFormat.Bytes(r.Memory), ceiling), NoRoom = true
                })
        ];
    }

    /// <summary>
    ///     What becomes of a VM at its step, as the preview of a node describes it: leaves for its target (including under HA: evacuate, then
    ///     HA), shut down during the step, moved by HA (left by the plan), or blocked (no room, or cannot leave) while running.
    /// </summary>
    private static Row Decide(ClusterPlanGuest g, EvacuationDecision decision, IReadOnlySet<int> shutdown, ClusterPlanOptions options, int ceiling)
    {
        // Footprint on the host (allocated RAM of a VM, used RAM of a container), like the real maintenance (MemoryBudget.Need).
        var memory = MaintenancePlanner.ArrivalMemory(g.MemUsed, g.MemMax, g.Type == GuestType.Lxc);
        var ha = g.HaState is not (null or "ignored" or "error");
        var snapshots = g.Candidate.Snapshots ?? [];
        var snapshotsHold = decision.Target is { } to && g.Candidate.SnapshotsHold(to, g.Running);
        var deletion = MaintenanceSnapshotRules.Asked(options.DeleteSnapshots, options.DeleteSnapshotVmIds, g.VmId);
        var snapshotBlocked = snapshotsHold && !MaintenanceSnapshotRules.MayDelete(deletion, g.VmId, snapshots, options.SnapshotsSeen);
        // "Leave them and shut them down": a VM on a local disk stays on its server, shut down during the step if it is running (no question).
        var leftOnDisk = MaintenanceLocalDiskRules.Stays(g.Candidate.LocalStorages is { Count: > 0 }, g.Candidate.Locked is not null, LocalChoice(g, options));
        var stoppedStays = MaintenanceStoppedRules.Stays(g.Running, g.VmId, options.StoppedStayVmIds);
        var leaves = decision.Target is not null && !snapshotBlocked && !leftOnDisk && !stoppedStays && !(g.Running && shutdown.Contains(g.VmId));
        var local = g.Candidate.LocalResources.Count > 0 || g.Candidate.Locked is not null || snapshotBlocked;
        var haMoved = !leaves && ha && !local && !leftOnDisk && options.HaMaintenance;
        var reason = snapshotBlocked
            ? MaintenanceSnapshotRules.UnseenReason(deletion, g.VmId, snapshots, options.SnapshotsSeen)
              ?? F(Messages.Tool_Evacuate_Snapshots, ObjectList.Block(snapshots))
            // As the preview of a node says it: what is deleted so that the VM can leave.
            : leaves && snapshotsHold ? F(Messages.Maintenance_Snapshots_Deleted, ObjectList.Block(snapshots))
            : decision.Reasons.Count > 0 ? string.Join(Words.Semicolon, decision.Reasons)
            // A VM that does not leave always has its reason, unless it is stopped and left, or shut down at the person's request.
            : leaves || stoppedStays || (g.Running && shutdown.Contains(g.VmId)) ? null
            : leftOnDisk ? F(Messages.Maintenance_Reason_LeftOnLocalDisk, ObjectList.Block(g.Candidate.LocalStorages ?? []))
            : MaintenancePlanner.ReasonOrRaw(null, g.Candidate.LocalResources, g.Candidate.LocalStorages ?? [], g.Candidate.Locked is not null, snapshots);
        var kept = leftOnDisk && options.MoveOnly;
        var chosen = g.Running && !leaves && !haMoved && !kept
                                && (shutdown.Contains(g.VmId) || leftOnDisk || options.NonMigratable == MaintenanceNonMigratable.Shutdown);
        string? stuck = null;
        if (g.Running && !leaves && !haMoved && !chosen && !kept)
        {
            stuck = local
                ? F(Messages.ClusterPlan_CannotLeave, g.Name, reason)
                : F(Messages.ClusterPlan_NoRoom, g.Name, DisplayFormat.Bytes(memory), ceiling);
        }

        return new Row(new MaintenanceGuestDto
        {
            VmId = g.VmId, Name = g.Name, Type = g.Type, Status = g.Running ? "running" : "stopped", Ha = ha, Migratable = leaves,
            HaMoved = haMoved, Target = leaves ? decision.Target : null, Snapshots = snapshotsHold ? snapshots : [], DeleteSnapshots = leaves && snapshotsHold, MemTotal = memory,
            ShutdownChosen = chosen, Reason = reason
        }, g.Running, memory, stuck, stuck is not null && !local, Unread: g.Running && g.MemUsed <= 0, Used: g.MemUsed);
    }

    /// <summary>
    ///     Nodes of the step's "Where the VMs go" flow: those that receive (VMs already there at this step, arriving VMs, RAM), then, when
    ///     VMs stay for lack of room, those that receive nothing, greyed out, with their reason.
    /// </summary>
    private static IReadOnlyList<MaintenanceTargetDto> Targets(IReadOnlyList<ClusterPlanLoadDto> loads, IReadOnlyList<ClusterPlanGuest> guests,
        IReadOnlyDictionary<int, string> location, bool stuck)
    {
        var present = guests.ToLookup(g => location[g.VmId], StringComparer.Ordinal);
        return
        [
            .. loads.Where(l => l.Arriving > 0 || stuck).Select(l => new MaintenanceTargetDto
            {
                Node = l.Node,
                Running = present[l.Node].Count(g => g.Running),
                Stopped = present[l.Node].Count(g => !g.Running),
                Arriving = l.Arriving,
                MemUsed = l.MemUsed,
                MemAdded = l.MemAdded,
                MemTotal = l.MemTotal,
                Idle = l.Arriving == 0,
                IdleReason = l.Arriving == 0 ? l.Unavailable ?? Messages.Maintenance_Target_NoRoom : null
            })
        ];
    }

    /// <summary>
    ///     Destination storages to choose per target node of the plan: VMs with local disks that migrate (neither shut down nor with a disk
    ///     moved beforehand) to a node that does not have their storage; same computation as the maintenance of one node.
    /// </summary>
    public static IReadOnlyList<ArrivalChoiceDto> ArrivalChoices(ClusterPlanDto plan, IReadOnlyList<ClusterPlanGuest> guests, IReadOnlyList<StorageSummary> storages)
    {
        var byVm = guests.ToDictionary(g => g.VmId);
        var stay = plan.LocalDiskGuests.Where(g => g.Choice != MaintenanceLocalDisks.Migrate).Select(g => g.VmId).ToHashSet();
        return MigrationStorageRules.ArrivalChoices(plan.Steps.SelectMany(s => s.Guests)
            .Where(g => g is { Migratable: true, Target: not null } && !stay.Contains(g.VmId) && byVm.ContainsKey(g.VmId))
            .Select(g => new ArrivalMove(g.Target!, g.VmId, byVm[g.VmId].Running, byVm[g.VmId].Candidate.LocalStorages ?? [], byVm[g.VmId].Candidate.LocalDiskTotal)),
            storages);
    }
}
