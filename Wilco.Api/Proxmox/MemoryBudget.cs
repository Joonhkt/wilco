using Entities.Models;
using Entities.Services;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     RAM budget of a node, common to placing a VM, bulk migration, rebalancing, evacuation and N-1 Health (pure
///     core, tested): usable RAM before the reserve, RAM to absorb, choice of the candidate.
/// </summary>
internal static class MemoryBudget
{
    /// <summary>Usable RAM of the node: its total minus the reserve kept free (<paramref name="reservePercent" /> %).</summary>
    public static long Usable(long memTotal, int reservePercent) => (long)(memTotal * (1 - reservePercent / 100.0));

    /// <summary>
    ///     RAM to absorb for a running VM: its footprint on the host (<see cref="GuestHostMemoryRules" />: the allocated RAM,
    ///     not the used RAM seen from the guest), the used one if the allocated one is unknown.
    /// </summary>
    public static long Need(long used, long max, bool container = false) => GuestHostMemoryRules.Footprint(true, used, max, container: container);

    /// <summary>
    ///     Used RAM seen from the guest, the configured one if unknown (0): only the "used" base of N-1 Health, as
    ///     information next to the configured base (footprint on the host); never to place a VM.
    /// </summary>
    public static long GuestUsed(long used, long max) => used > 0 ? used : max;

    /// <summary>
    ///     A candidate node: RAM after the arrival of <paramref name="needed" />, room under the reserve, RAM reason (unknown, insufficient,
    ///     overcommit) added to <paramref name="reasons" />. <paramref name="wantsRoom" />: there is something to put there;
    ///     <paramref name="maxNeeded" />: configured RAM of what arrives there running, null if nothing arrives running (no overcommit).
    /// </summary>
    public static MigrationCandidate Candidate(PlacementNode node, long needed, long? maxNeeded, bool wantsRoom, bool allowed, List<string> reasons,
        int reservePercent)
    {
        var after = node.MemUsed + needed;
        // Nothing to put there: the reserve does not refuse the node (a stopped VM takes no RAM there).
        var fits = node.MemKnown && (!wantsRoom || after <= Usable(node.MemTotal, reservePercent));
        if (node.Online && !node.MemKnown)
            reasons.Add(Messages.Placement_NodeRamUnknown);
        else if (node.Online && wantsRoom && !fits)
            reasons.Add(F(Messages.Placement_NotEnoughRam, reservePercent));
        else if (node.Online && wantsRoom && maxNeeded is { } max && node.MemUsed + max > node.MemTotal)
            reasons.Add(Messages.Placement_Overcommit);

        return new MigrationCandidate
        {
            Node = node.Name,
            Online = node.Online,
            Allowed = allowed,
            Fits = fits,
            FitsWithoutReserve = node.MemKnown && (!wantsRoom || after <= node.MemTotal),
            MemUsed = node.MemUsed,
            MemTotal = node.MemTotal,
            MemUsageAfter = node.MemTotal > 0 ? Math.Min(1, (double)after / node.MemTotal) : 1,
            MemUnknown = node.Online && !node.MemKnown,
            Reasons = reasons
        };
    }

    /// <summary>
    ///     Ranked candidates: the advised one (allowed, fits in RAM, processor compatible live before the others, freest after
    ///     migration, then by name) first, then those that are suitable, from freest to least free.
    /// </summary>
    public static IReadOnlyList<MigrationCandidate> Rank(IReadOnlyList<MigrationCandidate> candidates)
    {
        var best = candidates
            .Where(c => c is { Allowed: true, Fits: true })
            .OrderBy(c => c.CpuDiffers)
            .ThenBy(c => c.MemUsageAfter)
            .ThenBy(c => c.Node, StringComparer.Ordinal)
            .FirstOrDefault();

        return candidates
            .Select(c => c with { Recommended = c == best })
            .OrderByDescending(c => c.Recommended)
            .ThenByDescending(c => c is { Allowed: true, Fits: true })
            .ThenBy(c => c.MemUsageAfter)
            .ThenBy(c => c.Node, StringComparer.Ordinal)
            .ToList();
    }
}
