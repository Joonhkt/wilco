using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Proxmox;

/// <summary>Candidate node, as seen in /cluster/resources.</summary>
internal sealed record PlacementNode(string Name, bool Online, long MemUsed, long MemTotal)
{
    /// <summary>
    ///     Node RAM known: an online node without total RAM is a node whose statistics Proxmox did not return (Sys.Audit right,
    ///     <see cref="Entities.Models.NodeSummary.StatsUnavailable" />). It is never counted as having 0 bytes nor as having room.
    /// </summary>
    public bool MemKnown => MemTotal > 0;
}

/// <summary>Constraints set by Proxmox (GET .../migrate): allowed nodes and refusal reasons.</summary>
internal sealed record PlacementConstraints(IReadOnlySet<string>? AllowedNodes, IReadOnlyDictionary<string, IReadOnlyList<string>> Refusals);

/// <summary>
///     Choice of a migration target:
///     <list type="bullet">
///         <item>RAM counted on the target = footprint of the VM on the host (<c>MemoryBudget.Need</c>: allocated RAM of a VM, used RAM of a container);</item>
///         <item>the target keeps <c>reservePercent</c> % of RAM free;</item>
///         <item>advised target = the one with the most free RAM after migration;</item>
///         <item>a node with unknown RAM (unreadable statistics) never holds it: dedicated reason, not "Not enough RAM".</item>
///     </list>
///     The CPU is not checked: overcommit is normal.
/// </summary>
internal static class PlacementCalculator
{
    public static IReadOnlyList<MigrationCandidate> Plan(
        string sourceNode,
        long guestMemUsed,
        long guestMemMax,
        bool running,
        IEnumerable<PlacementNode> nodes,
        PlacementConstraints constraints,
        int reservePercent,
        bool container = false)
    {
        // Cold, the VM takes no RAM on the target at migration time; live, its actually used
        // RAM (if unknown, its configured RAM).
        var needed = running ? MemoryBudget.Need(guestMemUsed, guestMemMax, container) : 0;

        var candidates = nodes
            .Where(n => !string.Equals(n.Name, sourceNode, StringComparison.Ordinal))
            .Select(node =>
            {
                var reasons = new List<string>();
                var allowed = node.Online;
                if (!node.Online)
                    reasons.Add(Messages.Placement_NodeOffline);

                if (constraints.Refusals.TryGetValue(node.Name, out var refusals) && refusals.Count > 0)
                {
                    allowed = false;
                    reasons.AddRange(refusals);
                }
                else if (constraints.AllowedNodes is { } allowedNodes && !allowedNodes.Contains(node.Name) && node.Online)
                {
                    allowed = false;
                    reasons.Add(Messages.Placement_NotAllowed);
                }

                // Running, it arrives on the target even if its read RAM is 0 (container barely started): the reserve counts anyway,
                // otherwise the verdict flips from one reading to the next ("possible" at 80.7 %, then "Not enough RAM").
                return MemoryBudget.Candidate(node, needed, running ? guestMemMax : null, wantsRoom: running, allowed, reasons, reservePercent);
            })
            .ToList();

        return MemoryBudget.Rank(candidates);
    }
}
