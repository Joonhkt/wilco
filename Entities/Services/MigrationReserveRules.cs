using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "Migrate anyway": a node refused by the RAM reserve alone, but where the VM fits in the actual RAM, can be chosen;
///     the migration only starts with the box ticked (never by default), for this single migration.
/// </summary>
public static class MigrationReserveRules
{
    /// <summary>Refused by the reserve alone: allowed by Proxmox, under 100% of actual RAM after arrival.</summary>
    public static bool CanOverride(MigrationCandidate candidate) =>
        candidate is { Allowed: true, Fits: false, FitsWithoutReserve: true };

    /// <summary>The node can be ticked in the plan: it fits under the reserve, or only exceeds because of it.</summary>
    public static bool Selectable(MigrationCandidate candidate) => candidate is { Allowed: true, Fits: true } || CanOverride(candidate);

    /// <summary>
    ///     Target of a plan just read: the one already chosen (<paramref name="chosen" />, null at the opening) while it can still be ticked,
    ///     otherwise the recommended one; <c>Lost</c>: the choice is no longer possible, the window says so.
    /// </summary>
    public static (string? Target, bool Lost) TargetOf(IReadOnlyList<MigrationCandidate> candidates, string? chosen)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return chosen is not null && candidates.Any(c => c.Node == chosen && Selectable(c))
            ? (chosen, false)
            : (candidates.FirstOrDefault(c => c.Recommended)?.Node, chosen is not null);
    }

    /// <summary>The migration to this node can start: it fits, or the "Migrate anyway" box is ticked and only the reserve refuses.</summary>
    public static bool CanSubmit(MigrationCandidate? candidate, bool overrideChecked) =>
        candidate is { Allowed: true, Fits: true } || (overrideChecked && candidate is not null && CanOverride(candidate));

    /// <summary>Cap displayed in the box ("beyond 80%"): 100 minus the reserve kept free.</summary>
    public static int Ceiling(int reservePercent) => 100 - Math.Clamp(reservePercent, 0, 100);
}
