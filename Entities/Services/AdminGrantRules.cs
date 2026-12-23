using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Administration role held by a person ("New administrator" notification): the role, its scope, and the person
///     who holds it (direct assignment, local group or linked directory group).
/// </summary>
public sealed record AdminGrant(string PersonId, string PersonName, string Role, ScopeType ScopeType, string? ScopeId, string? ScopeLabel)
{
    /// <summary>Same admin role on the same scope for the same person: only one, whatever the path (direct or group).</summary>
    public string Key => $"{PersonId}|{Role}|{ScopeType}|{ScopeId}";
}

/// <summary>
///     Does this change bring in a new administrator? (They must appear in the notifications.) Administration
///     role = Infra admin, or any role that gives "Permissions and accounts", on everything or on a single scope (datacenter…). A gain =
///     an admin role on a scope that a person did not hold before; through a role given, joining a group, a directory group
///     linked or re-read, a role extended. A disabled account and the Blocked role do not count: it is the role received that notifies, once
///     (re-enabling the account or removing Blocked does not notify again). Saving again without a change does not notify.
/// </summary>
public static class AdminGrantRules
{
    /// <summary>Is the role an administration role? (Infra admin always, otherwise if it gives "Permissions and accounts".)</summary>
    public static bool IsAdminRole(string role, IReadOnlyDictionary<string, IReadOnlyList<string>> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        return role == Profiles.AdminInfra || FunctionCatalog.Expand(functions.GetValueOrDefault(role) ?? []).Contains(Capabilities.RightsManage);
    }

    /// <summary>The administration roles held in this state, one per person, role and scope.</summary>
    public static IReadOnlyList<AdminGrant> Grants(AdminSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var admin = state.Assignments.Where(a => IsAdminRole(a.Profile, state.RoleFunctions)).ToList();
        if (admin.Count == 0)
            return [];
        var grants = new List<AdminGrant>();
        foreach (var person in state.People)
        {
            var keys = person.GroupKeys.Select(k => k.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            var groups = person.GroupIds.ToHashSet(StringComparer.Ordinal);
            groups.UnionWith(state.GroupLinks.Where(l => l.Value is not null && keys.Contains(l.Value.ToLowerInvariant())).Select(l => l.Key));
            grants.AddRange(admin.Where(a => a.PrincipalType == PrincipalType.User ? a.PrincipalId == person.Id : groups.Contains(a.PrincipalId))
                .Select(a => new AdminGrant(person.Id, person.Name, a.Profile, a.ScopeType, a.ScopeId, a.ScopeLabel)));
        }

        return [.. grants.DistinctBy(g => g.Key, StringComparer.Ordinal)];
    }

    /// <summary>The administration roles held after the change and not before (empty: nobody becomes admin).</summary>
    public static IReadOnlyList<AdminGrant> Gains(AdminSnapshot before, AdminSnapshot after)
    {
        var had = Grants(before).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. Grants(after).Where(g => !had.Contains(g.Key))];
    }

    /// <summary>Readable scope: "everything", "datacenter · Paris DC1", "client · ACME"…</summary>
    public static string ScopeText(AdminGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return RightsLabelRules.ScopeText(new AssignmentDto
        {
            PrincipalId = grant.PersonId, Profile = grant.Role, ScopeType = grant.ScopeType, ScopeId = grant.ScopeId, ScopeLabel = grant.ScopeLabel
        });
    }
}
