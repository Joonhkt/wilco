using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the "Grant a role" quick row (Permissions): a right is a role on "All" or on object groups (a customer or the Lab for
///     roles that only have that). Each ticked box makes one assignment; "All" excludes the others, which it would contain. Datacenter,
///     pool, VM, storage and network are no longer choices: they go through a group.
/// </summary>
public static class GrantScopeRules
{
    /// <summary>Key of "All" in the checklist.</summary>
    public const string All = "*";

    /// <summary>Key of the Lab in the checklist.</summary>
    public const string Labo = "labo";

    public static string GroupKey(string groupId) => "group:" + groupId;

    public static string ClientKey(string code) => "client:" + code;

    /// <summary>Scopes that the quick row offers for a role: "all", object groups, customer, Lab (the others are skipped).</summary>
    public static IReadOnlyList<ScopeType> Offered(IEnumerable<ScopeType> roleScopes)
    {
        ArgumentNullException.ThrowIfNull(roleScopes);
        var scopes = roleScopes.ToHashSet();
        return [.. new[] { ScopeType.All, ScopeType.Group, ScopeType.Client, ScopeType.Labo }.Where(scopes.Contains)];
    }

    /// <summary>
    ///     Ticks after a click: "All" contains the groups, so ticking it unticks the rest, and ticking anything else unticks it; a click that
    ///     unticks everything leaves the list empty (nothing to give).
    /// </summary>
    public static IReadOnlySet<string> Normalize(IReadOnlySet<string> previous, IReadOnlySet<string> updated)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(updated);
        if (!updated.Contains(All))
            return updated;
        if (previous.Contains(All))
            return new HashSet<string>(updated.Where(k => k != All), StringComparer.Ordinal);
        return new HashSet<string>([All], StringComparer.Ordinal);
    }

    /// <summary>
    ///     One assignment per ticked box, except those the person or group already has for this role (the API refuses duplicates); unknown
    ///     groups and customers are ignored. The scope label is the name of the group or customer.
    /// </summary>
    public static IReadOnlyList<AssignmentRequest> Requests(PrincipalType type, string principalId, string profile, IEnumerable<string> keys,
        IReadOnlyList<ObjectGroupDto> groups, IReadOnlyList<ClientChoiceDto> clients, IEnumerable<AssignmentDto> existing)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(existing);
        var have = existing.Where(a => a.PrincipalType == type && a.PrincipalId == principalId && a.Profile == profile)
            .Select(a => (a.ScopeType, Id: a.ScopeType is ScopeType.All or ScopeType.Labo ? null : a.ScopeId)).ToHashSet();
        var list = new List<AssignmentRequest>();
        foreach (var key in keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var request = key switch
            {
                All => Build(ScopeType.All, null, null),
                Labo => Build(ScopeType.Labo, null, null),
                _ when key.StartsWith("group:", StringComparison.Ordinal) && groups.FirstOrDefault(g => g.Id == key[6..]) is { } group =>
                    Build(ScopeType.Group, group.Id, group.Name),
                _ when key.StartsWith("client:", StringComparison.Ordinal) && clients.FirstOrDefault(c => c.Code == key[7..]) is { } client =>
                    Build(ScopeType.Client, client.Code, client.Name),
                _ => null
            };
            if (request is not null && !have.Contains((request.ScopeType, request.ScopeId)))
                list.Add(request);
        }

        return list;

        AssignmentRequest Build(ScopeType scope, string? id, string? label) => new()
        {
            PrincipalType = type, PrincipalId = principalId, Profile = profile, ScopeType = scope, ScopeId = id, ScopeLabel = label
        };
    }

    /// <summary>
    ///     The existing assignments of a role (those of the same name for the same person), grouped: one role, all its scopes. Roles are
    ///     ordered by their first assignment.
    /// </summary>
    public static IReadOnlyList<IGrouping<string, AssignmentDto>> ByRole(IEnumerable<AssignmentDto> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        return [.. assignments.GroupBy(a => a.Profile, StringComparer.Ordinal)];
    }
}
