using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the "What it changes" preview of a linked group: the effective permissions of a person
///     before and after (<see cref="AccessRules" />, the same computation as sign-in and "Test an account"), summed up as what they lose or
///     gain: a role first, otherwise a place (datacenter, lab, client, pool, VM).
/// </summary>
public static class LinkedGroupChangeRules
{
    /// <summary>
    ///     Before → after: blocked (the roles they lose), already blocked, no longer blocked; nothing changes if their functions × scopes
    ///     stay the same; otherwise the lost roles, failing that the lost places (failing that "some of their permissions"); otherwise the roles
    ///     gained, failing that the places gained. <paramref name="datacenters" />: the places to compare in
    ///     addition to those the permissions name; <paramref name="clientDatacenters" />: client code → its datacenter.
    /// </summary>
    public static (RightsChangeKind Kind, IReadOnlyList<string> Roles, IReadOnlyList<AccessPlace> Places) Compare(EffectiveAccessDto before, EffectiveAccessDto after,
        IReadOnlyList<AccessPlace> datacenters, IReadOnlyDictionary<string, string>? clientDatacenters = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var rolesBefore = RolesOf(before);
        var rolesAfter = RolesOf(after);
        if (after.Blocked)
            return before.Blocked ? (RightsChangeKind.AlreadyBlocked, [], []) : (RightsChangeKind.Blocked, rolesBefore, []);
        if (before.Blocked)
            return (RightsChangeKind.Unblocked, rolesAfter, []);

        // What counts is the functions × scopes: a removed role that another group also gives makes nothing be lost.
        var lost = Missing(before.Grants, after.Grants, clientDatacenters);
        var gained = Missing(after.Grants, before.Grants, clientDatacenters);
        if (!lost && !gained)
            return (RightsChangeKind.Same, [], []);
        var places = Candidates(before.Grants, after.Grants, datacenters, clientDatacenters);
        var placesBefore = places.Where(p => Covers(before.Grants, p)).ToList();
        var placesAfter = places.Where(p => Covers(after.Grants, p)).ToList();
        if (lost)
        {
            var lostRoles = rolesBefore.Except(rolesAfter, StringComparer.Ordinal).ToList();
            var lostPlaces = placesBefore.Except(placesAfter).ToList();
            return lostRoles.Count > 0 ? (RightsChangeKind.Loses, lostRoles, [])
                : lostPlaces.Count > 0 ? (RightsChangeKind.Loses, [], lostPlaces)
                : (RightsChangeKind.LosesSome, [], []);
        }

        var gainedRoles = rolesAfter.Except(rolesBefore, StringComparer.Ordinal).ToList();
        var gainedPlaces = placesAfter.Except(placesBefore).ToList();
        return gainedRoles.Count > 0 ? (RightsChangeKind.Gains, gainedRoles, [])
            : gainedPlaces.Count > 0 ? (RightsChangeKind.Gains, [], gainedPlaces)
            : (RightsChangeKind.GainsSome, [], []);
    }

    /// <summary>Is a function of <paramref name="from" /> no longer given, on its scope, by <paramref name="to" />?</summary>
    private static bool Missing(IReadOnlyCollection<AccessGrant> from, IReadOnlyCollection<AccessGrant> to, IReadOnlyDictionary<string, string>? clientDatacenters) =>
        from.Any(g => !AccessRules.Allows(to, g.Capability, g.ScopeType, g.ScopeId, g.ScopeType == ScopeType.Client
            ? clientDatacenters?.GetValueOrDefault(g.ScopeId ?? "")
            : AccessRules.DatacenterOf(g.ScopeType, g.ScopeId)));

    /// <summary>Is the new scope narrower ("all" → a datacenter, a client…): "only keeps … on …".</summary>
    public static bool Narrows(ScopeType from, ScopeType to) => from == ScopeType.All && to != ScopeType.All;

    /// <summary>
    ///     Does the current scope stay when this role is chosen? Blocked: "all" only; Infra admin: "all" or a datacenter;
    ///     otherwise the scope goes to "all".
    /// </summary>
    public static bool KeepsScope(string profile, ScopeType current) => Profiles.AllowsScope(profile, current);

    /// <summary>
    ///     Is the place covered by at least one function that applies to this kind of place ("all", its datacenter, itself)? Infra read-only
    ///     on "all" does not cover the lab: none of its functions is given there.
    /// </summary>
    public static bool Covers(IReadOnlyCollection<AccessGrant> grants, AccessPlace place)
    {
        ArgumentNullException.ThrowIfNull(grants);
        ArgumentNullException.ThrowIfNull(place);
        return grants.Select(g => g.Capability).Distinct(StringComparer.Ordinal)
            .Any(c => FunctionCatalog.ValidOn(c, place.ScopeType) && AccessRules.Allows(grants, c, place.ScopeType, place.ScopeId, place.DatacenterId));
    }

    private static List<string> RolesOf(EffectiveAccessDto access) => access.Profiles.Where(p => p != Profiles.Bloque).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The datacenters, the lab, then each finer scope that the permissions before or after name.</summary>
    private static List<AccessPlace> Candidates(IReadOnlyCollection<AccessGrant> before, IReadOnlyCollection<AccessGrant> after, IReadOnlyList<AccessPlace> datacenters,
        IReadOnlyDictionary<string, string>? clientDatacenters)
    {
        var places = new List<AccessPlace>(datacenters) { new(ScopeType.Labo, null, "") };
        var grants = before.Concat(after).ToList();
        foreach (var grant in grants.Where(g => g.ScopeType is ScopeType.Client or ScopeType.Pool or ScopeType.Vm))
        {
            var datacenter = grant.ScopeType == ScopeType.Client
                ? clientDatacenters?.GetValueOrDefault(grant.ScopeId ?? "")
                : AccessRules.DatacenterOf(grant.ScopeType, grant.ScopeId);
            places.Add(new AccessPlace(grant.ScopeType, grant.ScopeId, grant.ScopeLabel ?? grant.ScopeId ?? "", datacenter));
        }

        // Datacenter added by a permission on it alone, absent from the list (deleted since): compared anyway.
        foreach (var grant in grants.Where(g => g.ScopeType == ScopeType.Datacenter && datacenters.All(d => d.ScopeId != g.ScopeId)))
            places.Add(new AccessPlace(ScopeType.Datacenter, grant.ScopeId, grant.ScopeLabel ?? grant.ScopeId ?? "", grant.ScopeId));
        return places.DistinctBy(p => (p.ScopeType, p.ScopeId)).ToList();
    }
}
