using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>What "Save" does to the Infra admin assignment of a person or group: scopes to give, assignments to remove.</summary>
/// <param name="Add">Scopes to give (<see cref="AdminScopeRules.Global" /> or a datacenter identifier).</param>
/// <param name="Remove">Existing assignments to remove.</param>
public sealed record AdminScopeChange(IReadOnlyList<string> Add, IReadOnlyList<AssignmentDto> Remove)
{
    public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;
}

/// <summary>
///     Pure core of the Infra admin assignment (Rights page): the datacenter checklist, with the global scope on the first row,
///     which is a separate choice. "Check all" ticks the DATACENTERS, never the global one: "everything" gives Rights, Settings,
///     Certificates…, a datacenter never does.
/// </summary>
public static class AdminScopeRules
{
    /// <summary>Key of the global scope ("everything") in the checklist; no datacenter identifier uses it.</summary>
    public const string Global = "*";

    /// <summary>Scopes already given (Infra admin of this person or group): global or datacenters, other scopes are ignored.</summary>
    public static IReadOnlySet<string> Current(IEnumerable<AssignmentDto> assignments, PrincipalType type, string principalId)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        return assignments
            .Where(a => a.Profile == Profiles.AdminInfra && a.PrincipalType == type && a.PrincipalId == principalId)
            .Select(KeyOf)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    ///     Ticks after a click: the global scope contains the datacenters, so ticking it unticks the datacenters; with it, no datacenter can
    ///     be ticked (the list grays them out, this guarantees it).
    /// </summary>
    /// <param name="previous">Ticked before the click.</param>
    /// <param name="updated">Ticked after the click.</param>
    public static IReadOnlySet<string> Normalize(IReadOnlySet<string> previous, IReadOnlySet<string> updated)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(updated);
        if (!updated.Contains(Global))
            return updated;

        // Global just ticked: it alone. Global already ticked: other clicks are ignored.
        return previous.Contains(Global) ? new HashSet<string>(previous, StringComparer.Ordinal) : new HashSet<string>([Global], StringComparer.Ordinal);
    }

    /// <summary>Difference between the existing Infra admin assignments and the ticked list: to give, to remove.</summary>
    /// <param name="existing">Infra admin assignments of the person or group (other roles and scopes are ignored).</param>
    /// <param name="wanted">Ticked (<see cref="Global" /> or datacenter identifiers).</param>
    public static AdminScopeChange Diff(IEnumerable<AssignmentDto> existing, IReadOnlySet<string> wanted)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(wanted);
        // Global ticked: it alone counts, even if datacenters are left over in the list.
        var target = wanted.Contains(Global) ? new HashSet<string>([Global], StringComparer.Ordinal) : wanted;
        var current = existing.Select(a => (Key: KeyOf(a), Assignment: a)).Where(p => p.Key is not null).ToList();
        var have = current.Select(p => p.Key!).ToHashSet(StringComparer.Ordinal);
        var add = target.Where(k => !have.Contains(k)).Order(StringComparer.Ordinal).ToList();
        var remove = current.Where(p => !target.Contains(p.Key!)).Select(p => p.Assignment).ToList();
        return new AdminScopeChange(add, remove);
    }

    /// <summary>
    ///     The batch removes the signed-in admin's own Infra admin on "everything": refused before anything is granted, like the API, so as not
    ///     to leave a datacenter given when the removal fails. Direct: always refused. Through one of their groups: refused if they have
    ///     no other Infra admin on "everything" left (direct or through another group), like EnsureKeepsOwnAdminAsync.
    /// </summary>
    /// <param name="change">Difference of the batch.</param>
    /// <param name="selfId">Signed-in account ("user:&lt;id&gt;").</param>
    /// <param name="selfGroupIds">Groups the signed-in account is a member of.</param>
    /// <param name="all">All the assignments known to the page.</param>
    public static bool RemovesOwnGlobal(AdminScopeChange change, string? selfId, IReadOnlyCollection<string>? selfGroupIds = null,
        IEnumerable<AssignmentDto>? all = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (selfId is null)
            return false;

        var groups = selfGroupIds ?? [];
        bool Mine(AssignmentDto a) => a is { Profile: Profiles.AdminInfra, ScopeType: ScopeType.All }
                                      && ((a.PrincipalType == PrincipalType.User && selfId == "user:" + a.PrincipalId)
                                          || (a.PrincipalType == PrincipalType.Group && groups.Contains(a.PrincipalId)));
        var removed = change.Remove.Where(Mine).ToList();
        if (removed.Any(a => a.PrincipalType == PrincipalType.User))
            return true;
        if (removed.Count == 0)
            return false;

        var removedIds = removed.Select(a => a.Id).ToHashSet();
        return !(all ?? []).Any(a => Mine(a) && !removedIds.Contains(a.Id));
    }

    /// <summary>
    ///     Assignment request for a ticked scope: "everything" for the global one, otherwise the datacenter's built-in group ("Datacenter
    ///     Paris", with the datacenter name as label).
    /// </summary>
    public static AssignmentRequest Request(PrincipalType type, string principalId, string key, string? datacenterName) => key == Global
        ? new AssignmentRequest { PrincipalType = type, PrincipalId = principalId, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All }
        : new AssignmentRequest
        {
            PrincipalType = type, PrincipalId = principalId, Profile = Profiles.AdminInfra, ScopeType = ScopeType.Group,
            ScopeId = ObjectGroupRules.BuiltInId(key), ScopeLabel = datacenterName ?? key
        };

    /// <summary>
    ///     Key of an assignment in the list: global or datacenter (given as the built-in group, or the old way through the datacenter itself);
    ///     null for another scope (another object group cannot be ticked here).
    /// </summary>
    private static string? KeyOf(AssignmentDto a) => a.ScopeType switch
    {
        ScopeType.All => Global,
        ScopeType.Datacenter when !string.IsNullOrEmpty(a.ScopeId) => a.ScopeId,
        ScopeType.Group when !string.IsNullOrEmpty(a.ScopeId) => ObjectGroupRules.BuiltInDatacenter(a.ScopeId),
        _ => null
    };
}
