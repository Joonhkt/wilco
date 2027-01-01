using Entities.Services;
namespace Wilco.Api.Proxmox;

/// <summary>VM candidate for a rebalancing, on its current node.</summary>
internal sealed record RebalanceCandidate(EvacuationCandidate Guest, string Node);

/// <summary>Proposed migration: the VM leaves <see cref="From" /> for <see cref="To" />, and takes <see cref="Mem" /> bytes of used RAM there and
///     frees <see cref="Freed" /> bytes on the node it leaves (what it uses there, at most its footprint).</summary>
internal sealed record RebalanceMove(int VmId, string From, string To, long Mem, long Freed);

/// <summary>Reason why a VM of the most loaded node does not move (<see cref="RebalanceBlocker" />).</summary>
internal enum RebalanceBlockKind { LocalResources, Locked, Refused, NoRoom, NoGain }

/// <summary>VM of the most loaded node that cannot leave, and why; <paramref name="Detail" />: local resources or lock.</summary>
internal sealed record RebalanceBlocker(int VmId, string Node, RebalanceBlockKind Kind, string Detail = "");

/// <summary>Rebalancing plan: migrations in order, and RAM rate per node before / after.</summary>
internal sealed record RebalancePlan(
    IReadOnlyList<RebalanceMove> Moves,
    IReadOnlyDictionary<string, double> Before,
    IReadOnlyDictionary<string, double> After)
{
    /// <summary>RAM gap between the most loaded node and the least loaded one (fraction).</summary>
    public static double Spread(IReadOnlyDictionary<string, double> ratios) => ratios.Count == 0 ? 0 : ratios.Values.Max() - ratios.Values.Min();

    /// <summary>Online nodes left out of the rebalancing: their RAM is unknown (unreadable statistics, Sys.Audit right).</summary>
    public IReadOnlyList<string> UnknownNodes { get; init; } = [];

    /// <summary>Empty plan while the goal is not reached: the biggest VMs of the most loaded node and what holds them back.</summary>
    public IReadOnlyList<RebalanceBlocker> Blockers { get; init; } = [];

    /// <summary>Goal reached (each node less than 5 points from the average); otherwise the plan stops for lack of a useful migration, or at the cap.</summary>
    public bool Reached { get; init; }

    /// <summary>
    ///     "Nothing to move" to say: no migration, and at least two nodes compared (a single known node next to nodes with unknown
    ///     RAM says nothing about the balance). Never above a plan that migrates.
    /// </summary>
    public bool NothingToMove => Moves.Count == 0 && (UnknownNodes.Count == 0 || Before.Count > 1);
}

/// <summary>
///     Rebalancing of the RAM of a cluster (same placement rule as the scripts: actually used RAM, reserve kept free
///     on the target). Greedy: at each step, the migration that most reduces the gap between the most loaded node and the least
///     loaded one; stops when each node is less than <see cref="Tolerance" /> from the average, when nothing improves any more, or after
///     <c>maxMoves</c> migrations. Only running VMs move (a stopped VM weighs nothing on RAM). A node with unknown RAM
///     (unreadable statistics) stays out of the computation, neither source nor target: it is listed in <see cref="RebalancePlan.UnknownNodes" />.
/// </summary>
internal static class RebalancePlanner
{
    /// <summary>Migrations of a plan, at most ("at most 10" in the tool's note).</summary>
    public const int MaxMoves = 10;

    /// <summary>Tolerated gap from the average (5 points of RAM).</summary>
    public const double Tolerance = 0.05;

    /// <summary>Minimum gain of a migration (1 point of gap): below, it is not worth its cost.</summary>
    private const double MinGain = 0.01;

    public static RebalancePlan Plan(IEnumerable<PlacementNode> nodes, IEnumerable<RebalanceCandidate> guests, int reservePercent, int maxMoves = MaxMoves)
    {
        var all = nodes.ToList();
        var online = all.Where(n => n is { Online: true, MemKnown: true }).ToList();
        var used = online.ToDictionary(n => n.Name, n => n.MemUsed, StringComparer.Ordinal);
        var total = online.ToDictionary(n => n.Name, n => n.MemTotal, StringComparer.Ordinal);
        var location = guests.Where(g => g.Guest is { Running: true, MemMax: > 0, LocalResources.Count: 0, Locked: null } && used.ContainsKey(g.Node))
            .ToDictionary(g => g.Guest.VmId, g => (g.Guest, Node: g.Node));
        var before = Ratios(used, total);
        var moves = new List<RebalanceMove>();
        var moved = new HashSet<int>();
        var average = total.Values.Sum() == 0 ? 0 : (double)used.Values.Sum() / total.Values.Sum();
        bool Balanced(Dictionary<string, double> r) => r.Count == 0 || (r.Values.Max() - average <= Tolerance && average - r.Values.Min() <= Tolerance);

        while (moves.Count < maxMoves && online.Count > 1)
        {
            var ratios = Ratios(used, total);
            if (Balanced(ratios))
                break;

            var spread = RebalancePlan.Spread(ratios);
            (RebalanceMove Move, double Gain)? best = null;
            foreach (var (vmId, (guest, from)) in location.Where(l => !moved.Contains(l.Key) && ratios[l.Value.Node] > average))
            {
                foreach (var to in total.Keys.Where(n => n != from && Allowed(guest, n)))
                {
                    // Footprint on the host (allocated RAM), not the used RAM seen from the guest: the target receives the whole QEMU process.
                    var mem = GuestHostMemoryRules.Footprint(true, guest.MemUsed, guest.MemMax, container: guest.Container);
                    if (used[to] + mem > MemoryBudget.Usable(total[to], reservePercent))
                        continue;

                    // Source: only the RAM the VM actually occupies there (at most the footprint), never below 0.
                    var freed = Math.Min(mem, guest.MemUsed > 0 ? guest.MemUsed : mem);
                    var fromBefore = used[from];
                    used[from] = Math.Max(0, fromBefore - freed);
                    used[to] += mem;
                    var gain = spread - RebalancePlan.Spread(Ratios(used, total));
                    used[from] = fromBefore;
                    used[to] -= mem;

                    // At equal gain, the smallest VM: shorter migration.
                    if (best is null || gain > best.Value.Gain + 1e-9 || (Math.Abs(gain - best.Value.Gain) < 1e-9 && mem < best.Value.Move.Mem))
                        best = (new RebalanceMove(vmId, from, to, mem, freed), gain);
                }
            }

            if (best is not { Gain: >= MinGain } chosen)
                break;

            used[chosen.Move.From] = Math.Max(0, used[chosen.Move.From] - chosen.Move.Freed);
            used[chosen.Move.To] += chosen.Move.Mem;
            moved.Add(chosen.Move.VmId);
            moves.Add(chosen.Move);
        }

        var after = Ratios(used, total);
        var reached = Balanced(after);
        return new RebalancePlan(moves, before, after)
        {
            Reached = reached,
            Blockers = moves.Count == 0 && !reached && online.Count > 1 ? Blocking(after, used, total, guests, reservePercent) : [],
            UnknownNodes = all.Where(n => n is { Online: true, MemKnown: false }).Select(n => n.Name).ToList()
        };
    }

    /// <summary>Up to 3 running VMs of the most loaded node, biggest first, with the reason that holds them back.</summary>
    private static List<RebalanceBlocker> Blocking(Dictionary<string, double> ratios, Dictionary<string, long> used, Dictionary<string, long> total,
        IEnumerable<RebalanceCandidate> guests, int reservePercent)
    {
        var top = ratios.MaxBy(r => r.Value).Key;
        var result = new List<RebalanceBlocker>();
        foreach (var (guest, node) in guests.Where(g => g.Node == top && g.Guest.Running).OrderByDescending(g => g.Guest.MemMax).Select(g => (g.Guest, g.Node)).Take(3))
        {
            if (guest.LocalResources.Count > 0)
                result.Add(new RebalanceBlocker(guest.VmId, node, RebalanceBlockKind.LocalResources, string.Join(", ", guest.LocalResources)));
            else if (guest.Locked is not null)
                result.Add(new RebalanceBlocker(guest.VmId, node, RebalanceBlockKind.Locked, guest.Locked));
            else
            {
                var targets = total.Keys.Where(n => n != node).ToList();
                var mem = GuestHostMemoryRules.Footprint(true, guest.MemUsed, guest.MemMax, container: guest.Container);
                // Room on a node that accepts it: only the gain is missing (below MinGain).
                var kind = targets.Count > 0 && targets.All(n => !Allowed(guest, n)) ? RebalanceBlockKind.Refused
                    : targets.Any(n => Allowed(guest, n) && used[n] + mem <= MemoryBudget.Usable(total[n], reservePercent)) ? RebalanceBlockKind.NoGain
                    : RebalanceBlockKind.NoRoom;
                result.Add(new RebalanceBlocker(guest.VmId, node, kind));
            }
        }

        return result;
    }

    private static bool Allowed(EvacuationCandidate guest, string node) =>
        (guest.AllowedNodes is null || guest.AllowedNodes.Contains(node)) && !(guest.Refusals.TryGetValue(node, out var refusal) && refusal.Count > 0);

    private static Dictionary<string, double> Ratios(Dictionary<string, long> used, Dictionary<string, long> total) =>
        used.ToDictionary(u => u.Key, u => (double)u.Value / total[u.Key], StringComparer.Ordinal);
}
