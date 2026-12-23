using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>A VM of a bulk migration: where it is, its RAM, and the constraints read from Proxmox (GET …/migrate).</summary>
internal sealed record BulkMigrationGuest(
    string Name,
    string Node,
    bool Running,
    long MemUsed,
    long MemMax,
    bool HaManaged,
    PlacementConstraints Constraints,
    IReadOnlyList<string> LocalResources,
    IReadOnlyList<string> LocalDisks,
    bool Container = false);

/// <summary>
///     Plan of a bulk migration (pure core, tested), same rules as <see cref="PlacementCalculator" /> for a single VM: for each node,
///     the VMs that would go (those already there stay, those with local resources do not go), the RAM after the arrival of all the running
///     ones (RAM actually used), the reserve kept free; a refusal from Proxmox for a single VM refuses the node and names the VM.
///     Recommended target: allowed, fits in RAM, the freest after migration.
/// </summary>
internal static class BulkMigrationPlanner
{
    public static BulkMigrationPlanDto Combine(IReadOnlyList<BulkMigrationGuest> guests, IEnumerable<PlacementNode> nodes, int reservePercent)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(nodes);
        var movable = guests.Where(g => g.LocalResources.Count == 0).ToList();

        var candidates = nodes.Select(node =>
        {
            var moving = movable.Where(g => !string.Equals(g.Node, node.Name, StringComparison.Ordinal)).ToList();
            var needed = moving.Where(g => g.Running).Sum(g => MemoryBudget.Need(g.MemUsed, g.MemMax, g.Container));
            var maxNeeded = moving.Where(g => g.Running).Sum(g => g.MemMax);
            var reasons = new List<string>();
            var allowed = node.Online && moving.Count > 0;
            if (!node.Online)
                reasons.Add(Messages.Placement_NodeOffline);
            if (moving.Count == 0)
                reasons.Add(Messages.Placement_AllAlreadyThere);

            // Reasons per VM; the one that all moved VMs share (node maintenance…) is said once, without a VM name.
            var perGuest = new List<(string Name, List<string> Reasons)>();
            foreach (var guest in moving.Where(_ => node.Online))
            {
                if (guest.Constraints.Refusals.TryGetValue(node.Name, out var refusals) && refusals.Count > 0)
                {
                    allowed = false;
                    perGuest.Add((guest.Name, [.. refusals]));
                }
                else if (guest.Constraints.AllowedNodes is { } allowedNodes && !allowedNodes.Contains(node.Name))
                {
                    allowed = false;
                    perGuest.Add((guest.Name, [Messages.Placement_NotAllowed]));
                }
            }

            var common = moving.Count > 1 && perGuest.Count == moving.Count
                ? perGuest[0].Reasons.Where(r => perGuest.All(p => p.Reasons.Contains(r))).Distinct(StringComparer.Ordinal).ToList()
                : [];
            reasons.AddRange(common);
            foreach (var (name, guestReasons) in perGuest)
            {
                var own = guestReasons.Where(r => !common.Contains(r, StringComparer.Ordinal)).ToList();
                if (own.Count > 0)
                    reasons.Add(F(Messages.Placement_GuestRefused, name, ObjectList.Block(own)));
            }

            return MemoryBudget.Candidate(node, needed, maxNeeded, wantsRoom: needed > 0, allowed, reasons, reservePercent) with { Moving = moving.Count };
        }).ToList();

        return new BulkMigrationPlanDto
        {
            SourceNodes = [.. guests.Select(g => g.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            GuestCount = guests.Count,
            RunningCount = guests.Count(g => g.Running),
            MemToAbsorb = movable.Where(g => g.Running).Sum(g => MemoryBudget.Need(g.MemUsed, g.MemMax, g.Container)),
            ReservePercent = reservePercent,
            Candidates = [.. MemoryBudget.Rank(candidates)],
            Blocked = [.. guests.Where(g => g.LocalResources.Count > 0).Select(g => $"{g.Name} ({string.Join(", ", g.LocalResources)})")],
            LocalDisks = [.. movable.Where(g => g.LocalDisks.Count > 0).Select(g => $"{g.Name} ({string.Join(", ", g.LocalDisks)})")],
            HaManaged = movable.Count(g => g.HaManaged)
        };
    }
}
