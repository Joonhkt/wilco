using System.Globalization;
using Entities.Constants;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of the labels and display tests of the Permissions page (roles, scopes, spaces, admin removal requests, password):
///     nothing is decided here, these are the same computations as before, moved out of the page to be tested.
/// </summary>
public static class RightsLabelRules
{
    /// <summary>
    ///     Capabilities that open a set of roles (<c>[Authorize(Roles = …)]</c> of a refused page): their labels, in catalog
    ///     order, to ask an administrator for; empty for a set with no capability. With <paramref name="held" />, capabilities already held are left out.
    /// </summary>
    public static IReadOnlyList<string> FunctionsToAsk(string? roleSet, Func<string, bool>? held = null) =>
        roleSet is null
            ? []
            : [.. roleSet.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(UserRoles.FunctionOf).OfType<string>().Distinct(StringComparer.Ordinal)
                .Where(id => held is null || !held(id))
                .Select(FunctionCatalog.Find).OfType<FunctionDto>()
                .OrderBy(f => FunctionCatalog.Rank(f.Id)).Select(f => f.Label)];

    /// <summary>Order of the scopes in the selector.</summary>
    private static readonly ScopeType[] _ScopeOrder = [ScopeType.All, ScopeType.Datacenter, ScopeType.Pool, ScopeType.Vm, ScopeType.Client, ScopeType.Labo];

    /// <summary>What confirming an admin request does, for its window: who loses the admin and who gets it, both when there are both.</summary>
    public static string AdminChange(AdminRevocationDto request, string asker)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.LoserNames.Length == 0)
            return T("Demandé par {0}. C'est fait tout de suite : {1} reçoit l'admin.", asker, request.GainerNames);
        var loses = T("Demandé par {0}. C'est fait tout de suite : {1} perd l'admin.", asker, request.LoserNames);
        return request.GainerNames.Length == 0 ? loses : loses + "\n" + T("Reçoit l'admin : {0}", request.GainerNames);
    }

    /// <summary>Who loses or gets admin, under the pending action (nothing for a role removal, which already says it).</summary>
    public static string RevocationWho(AdminRevocationDto request) => request switch
    {
        { Gesture: AdminGesture.PasswordReset } => T("Mot de passe remis à qui confirme") + " · ",
        { LoserNames: "", GainerNames.Length: > 0 } => T("Reçoit l'admin : {0}", request.GainerNames) + " · ",
        { Gesture: AdminGesture.RoleRevoke } => "",
        { GainerNames.Length: > 0 } => T("Perd l'admin : {0}", request.LoserNames) + " · " + T("Reçoit l'admin : {0}", request.GainerNames) + " · ",
        _ => T("Perd l'admin : {0}", request.LoserNames) + " · "
    };

    /// <summary>Closed request, opened through the mail link: what became of it; cancelled or refused, the link does nothing.</summary>
    public static string RevocationOutcome(AdminRevocationDto request) => request switch
    {
        { TargetGone: true } => T("Demande annulée : {0} n'existe plus, rien n'a changé", request.PrincipalName),
        { Status: AdminRevocationStatus.Cancelled } => T("Demande annulée par {0}, rien n'a changé", request.DecidedByName ?? request.RequestedByName),
        { Status: AdminRevocationStatus.Refused } => T("Demande annulée : refusée par {0}, rien n'a changé", request.DecidedByName ?? ""),
        _ => DecidedOutcome(request)
    };

    public static string DecidedOutcome(AdminRevocationDto request) => request.Gesture != AdminGesture.RoleRevoke
        ? request.Status switch
        {
            AdminRevocationStatus.Confirmed => T("{0} : confirmé par {1}", request.Summary, request.DecidedByName ?? ""),
            _ => T("Demande expirée, rien n'a changé : {0}", request.Summary)
        }
        : request.Status switch
    {
        AdminRevocationStatus.Confirmed => T("Retrait de {0} à {1} confirmé par {2}", FunctionCatalog.RoleNameFromStored(request.RoleName), request.PrincipalName, request.DecidedByName ?? ""),
        _ => T("Demande expirée : {1} garde {0}", FunctionCatalog.RoleNameFromStored(request.RoleName), request.PrincipalName)
    };

    public static string PasswordLabel(UserDto user) => user switch
    {
        { HasPassword: false } => T("sans mot de passe"),
        { MustChangePassword: true } => T("mot de passe provisoire"),
        { PasswordChangedAt: { } changed } => T("mot de passe changé par la personne le ") + DisplayFormat.DateTime(changed),
        _ => T("mot de passe jamais changé par la personne")
    };

    public static IReadOnlyList<string> LinkedGroupIds(ExternalPersonDto person) =>
        person.Groups.Where(g => g.LinkedGroupId is not null).Select(g => g.LinkedGroupId!).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Name of a role: the one given by the API (<paramref name="names" />), otherwise that of a built-in role, otherwise its identifier.</summary>
    public static string RoleLabel(string roleId, IReadOnlyDictionary<string, string> names) =>
        names.TryGetValue(roleId, out var name) ? FunctionCatalog.RoleName(roleId, name) : ProfileLabel(roleId);

    /// <summary>Original name of a built-in role, otherwise the identifier (custom role whose name is not known here).</summary>
    public static string ProfileLabel(string profile) => FunctionCatalog.BuiltIn(profile)?.Name ?? profile;

    /// <summary>Label of a catalog capability.</summary>
    public static string CapabilityLabel(string capability) => FunctionCatalog.Find(capability)?.Label ?? capability;

    /// <summary>
    ///     "all, a datacenter, a pool, a VM": the scopes of a capability, lowercase in the middle of the sentence; the choice list
    ///     of the Permissions page keeps the capitals of <see cref="ScopeTypeLabel" />.
    /// </summary>
    public static string ScopesText(FunctionDto function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return string.Join(", ", function.Scopes.Select(s => ScopeTypeLabel(s) is { Length: > 0 } label
            ? char.ToLower(label[0], CultureInfo.CurrentCulture) + label[1..]
            : ""));
    }

    /// <summary>
    ///     Most common scopes of a group of capabilities, said once in the group header (otherwise "On: all, a
    ///     datacenter, a pool, a VM" would be repeated on each capability); each capability that differs states them again. Empty for a group with no capability.
    /// </summary>
    public static string UsualScopes(IReadOnlyCollection<FunctionDto> group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.Select(ScopesText).GroupBy(t => t, StringComparer.Ordinal).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
    }

    public static string ScopeTypeLabel(ScopeType scope) => scope switch
    {
        ScopeType.All => T("Tout"),
        ScopeType.Datacenter => T("Un datacenter"),
        ScopeType.Client => T("Un client"),
        ScopeType.Pool => T("Un pool"),
        ScopeType.Vm => T("Une VM"),
        ScopeType.Labo => T("Le labo"),
        ScopeType.Group => T("Groupes d'objets"),
        _ => scope.ToString()
    };

    public static string SpaceLabel(string space) => space switch
    {
        Spaces.Infrastructure => T("Infrastructure"),
        Spaces.Labo => T("Labo"),
        Spaces.Clients => T("Clients"),
        _ => space
    };

    public static string ScopeText(AssignmentDto assignment) => assignment.ScopeType switch
    {
        ScopeType.All => T("tout"),
        ScopeType.Labo => T("labo"),
        ScopeType.Datacenter => "datacenter · " + (assignment.ScopeLabel ?? assignment.ScopeId),
        ScopeType.Client => T("client · {0}", assignment.ScopeLabel ?? assignment.ScopeId),
        ScopeType.Pool => assignment.ScopeLabel ?? "pool " + assignment.ScopeId,
        ScopeType.Vm => assignment.ScopeLabel ?? "VM " + assignment.ScopeId,
        ScopeType.Group => T("groupe d'objets · {0}", assignment.ScopeLabel ?? assignment.ScopeId),
        _ => assignment.ScopeId ?? ""
    };

    public static string GrantScopeText(AccessGrant grant) => grant.ScopeType switch
    {
        ScopeType.All => T("tout"),
        ScopeType.Labo => T("labo"),
        _ => grant.ScopeLabel ?? grant.ScopeId ?? ""
    };

    /// <summary>Where a group comes from: local, or the provider of the linked group (Entra ID, Active Directory…).</summary>
    public static string GroupSource(GroupDto group) => group.SourceLabel is { Length: > 0 } source ? source : T("local");

    /// <summary>Icon of a scope type (table badge, list of the add banner).</summary>
    public static string ScopeIcon(ScopeType scope) => scope switch
    {
        ScopeType.Datacenter => "bi-buildings",
        ScopeType.Pool => "bi-collection",
        ScopeType.Vm => "bi-pc-display",
        ScopeType.Client => "bi-person-vcard",
        ScopeType.Labo => "bi-flask",
        ScopeType.Group => "bi-folder2-open",
        _ => "bi-globe2"
    };

    /// <summary>Text of the scope badge: the name alone, the icon tells the type (the full text is in the tooltip).</summary>
    public static string ScopeChip(AssignmentDto assignment) => assignment.ScopeType switch
    {
        ScopeType.All => T("tout"),
        ScopeType.Labo => T("labo"),
        ScopeType.Pool => assignment.ScopeLabel ?? "pool " + assignment.ScopeId,
        ScopeType.Vm => assignment.ScopeLabel ?? "VM " + assignment.ScopeId,
        _ => assignment.ScopeLabel ?? assignment.ScopeId ?? ""
    };

    /// <summary>Spaces of the application (and management): seen or not by the person.</summary>
    public static IEnumerable<(string Label, string Icon, bool On)> SpacesOf(EffectiveAccessDto access) =>
    [
        (T("Infrastructure"), "bi-hdd-network-fill", access.Spaces.Contains(Spaces.Infrastructure)),
        (T("Labo"), "bi-flask", access.Spaces.Contains(Spaces.Labo)),
        (T("Clients"), "bi-people-fill", access.Spaces.Contains(Spaces.Clients)),
        (T("Pilotage"), "bi-graph-up-arrow", access.Grants.Any(g => g.Capability == Capabilities.Pilotage))
    ];

    private static readonly Dictionary<string, int> _CapabilityRanks =
        FunctionCatalog.All.Select((f, i) => (f.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);

    /// <summary>Order of the capability catalog (the one of the role editor).</summary>
    public static int CapabilityRank(string capability) => _CapabilityRanks.GetValueOrDefault(capability, int.MaxValue);

    /// <summary>Scopes where the role gives at least one capability (Infra admin: all or a datacenter; Blocked: all).</summary>
    public static IReadOnlyList<ScopeType> ScopesFor(string roleId, IReadOnlyList<RoleDto> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        // What the quick row offers (all, object groups, client, lab): GrantScopeRules.Offered.
        if (Profiles.LockedScopes(roleId) is { } locked)
            return [.. _ScopeOrder.Where(locked.Contains)];
        var scopes = roles.FirstOrDefault(r => r.Id == roleId) is { } role ? FunctionCatalog.ScopesOf(role.Functions) : [];
        return scopes.Count == 0 ? [ScopeType.All] : [.. _ScopeOrder.Where(scopes.Contains)];
    }

    /// <summary>
    ///     Scopes of the quick row "Grant a role": "all", object groups, client or lab, depending on what the role gives
    ///     (Infra admin: all or the automatic groups of the datacenters; Blocked: all); "all" alone for an unknown role.
    /// </summary>
    public static IReadOnlyList<ScopeType> QuickScopes(string roleId, IReadOnlyList<RoleDto> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var scopes = Profiles.LockedScopes(roleId) ?? (roles.FirstOrDefault(r => r.Id == roleId) is { } role ? FunctionCatalog.ScopesOf(role.Functions) : []);
        return GrantScopeRules.Offered(scopes) is { Count: > 0 } offered ? offered : [ScopeType.All];
    }

    /// <summary>Blocked, granted to the person or to one of their groups: the red badge of the list, which overrides their other roles.</summary>
    public static bool IsBlocked(string id, IReadOnlyList<string> groupIds, IReadOnlyList<AssignmentDto> assignments)
    {
        ArgumentNullException.ThrowIfNull(groupIds);
        ArgumentNullException.ThrowIfNull(assignments);
        return assignments.Any(a => a.Profile == Profiles.Bloque
                                    && ((a.PrincipalType == PrincipalType.User && a.PrincipalId == id) || (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId))));
    }

    /// <summary>A role granted to the person or to one of their linked groups.</summary>
    public static bool HasRights(ExternalPersonDto person, IReadOnlyList<AssignmentDto> assignments)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(assignments);
        var groups = LinkedGroupIds(person);
        return assignments.Any(a => (a.PrincipalType == PrincipalType.User && a.PrincipalId == person.Id)
                                    || (a.PrincipalType == PrincipalType.Group && groups.Contains(a.PrincipalId)));
    }

    /// <summary>Roles of the row, without Blocked (it has its red badge): two at most, then "+N", or "no role".</summary>
    public static string RolesSummary(IReadOnlyList<AssignmentDto> assignments, PrincipalType type, string id, IReadOnlyList<string> groupIds, Func<string, string> roleLabel)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(groupIds);
        ArgumentNullException.ThrowIfNull(roleLabel);
        var roles = assignments.Where(a => a.Profile != Profiles.Bloque
                                           && ((a.PrincipalType == type && a.PrincipalId == id) || (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId))))
            .Select(a => roleLabel(a.Profile)).Distinct().ToList();
        return roles.Count switch
        {
            0 => T("aucun rôle"),
            <= 2 => string.Join(" · ", roles),
            _ => $"{roles[0]} · +{roles.Count - 1}"
        };
    }

    /// <summary>Names of all the roles granted to the row (directly or through a group), Blocked included: what the list search reads.</summary>
    public static IReadOnlyList<string> RoleNames(IReadOnlyList<AssignmentDto> assignments, PrincipalType type, string id, IReadOnlyList<string> groupIds, Func<string, string> roleLabel)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(groupIds);
        ArgumentNullException.ThrowIfNull(roleLabel);
        return [.. assignments.Where(a => (a.PrincipalType == type && a.PrincipalId == id) || (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId)))
            .Select(a => roleLabel(a.Profile)).Distinct()];
    }

    /// <summary>
    ///     "Same roles as": the direct assignments of a person (neither their groups, nor anything else), redone for the new one;
    ///     each goes through the API again like a manual entry (permissions revalidated, admin role confirmed by another admin).
    /// </summary>
    public static IReadOnlyList<AssignmentRequest> CopyRoles(IReadOnlyList<AssignmentDto> assignments, string fromUserId, string toUserId)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        return [.. assignments.Where(a => a.PrincipalType == PrincipalType.User && a.PrincipalId == fromUserId)
            .Select(a => new AssignmentRequest
            {
                PrincipalType = PrincipalType.User, PrincipalId = toUserId, Profile = a.Profile, ScopeType = a.ScopeType, ScopeId = a.ScopeId, ScopeLabel = a.ScopeLabel
            })];
    }
}
