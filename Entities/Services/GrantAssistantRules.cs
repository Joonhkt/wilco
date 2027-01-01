using Entities.Constants;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>A person or a group of people offered by "Give rights" ("Who?" step): its list key, what it is, its name and its detail.</summary>
public sealed record AssistantWho(string Key, PrincipalType Type, string Id, string Name, string Hint);

/// <summary>Where the wizard grants the role: existing object groups, or a VM pool to start from (the group is then created by the same action).</summary>
public enum AssistantWhere
{
    Groups,
    Pool
}

/// <summary>
///     Pure core of the "Give rights" wizard (Permissions): who, which role, where (groups or VM pool and what it needs), summary in
///     French. Reads nothing: the screen passes the lists already read and the API's suggestions (<see cref="AccessSuggestRules" />).
/// </summary>
public static class GrantAssistantRules
{
    /// <summary>List key of a person ("u:…") or of a group of people ("g:…").</summary>
    public static string WhoKey(PrincipalType type, string id) => (type == PrincipalType.Group ? "g:" : "u:") + id;

    /// <summary>
    ///     "Who?": the local accounts, the people who came through OpenID or the directory (with their login: a displayed name can be chosen by
    ///     its account), then the groups of people, each with its detail
    ///     ("local account", its source, "group of people, 6 members").
    /// </summary>
    public static IReadOnlyList<AssistantWho> Who(IEnumerable<UserDto> users, IEnumerable<ExternalPersonDto> people, IEnumerable<GroupDto> groups)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(groups);
        var list = new List<AssistantWho>();
        list.AddRange(users.Select(u => new AssistantWho(WhoKey(PrincipalType.User, u.Id), PrincipalType.User, u.Id, RightsListRules.WithLogin(u), T("compte local"))));
        var local = list.Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        list.AddRange(people.Where(p => !local.Contains(p.Id))
            .Select(p => new AssistantWho(WhoKey(PrincipalType.User, p.Id), PrincipalType.User, p.Id, RightsListRules.WithLogin(p.DisplayName, p.Login), p.SourceLabel)));
        list.AddRange(groups.Select(g => new AssistantWho(WhoKey(PrincipalType.Group, g.Id), PrincipalType.Group, g.Id, g.Name,
            T("groupe de personnes, {0}", Words.N(g.MemberIds.Count + g.PeopleCount, T("membre"), T("membres"))))));
        return list;
    }

    /// <summary>"What for?": the roles that can be granted on object groups (Blocked is not one of them), in the order received.</summary>
    public static IReadOnlyList<RoleDto> GrantableRoles(IReadOnlyList<RoleDto> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return [.. roles.Where(r => r.Id != Profiles.Bloque && RightsLabelRules.QuickScopes(r.Id, roles).Contains(ScopeType.Group))];
    }

    /// <summary>
    ///     Role ticked on opening: that of the quick row if it can be granted here, never an administration role (Infra admin carried over from
    ///     the quick row would be granted without being seen); it then has to be ticked by hand.
    /// </summary>
    public static string StartRole(string? roleId, IReadOnlyList<RoleDto> grantable, IReadOnlyCollection<AccessGrant>? caller = null)
    {
        ArgumentNullException.ThrowIfNull(grantable);
        // Role that the caller cannot grant (ceiling): not preselected, its radio button is greyed out.
        return grantable.FirstOrDefault(r => r.Id == roleId) is { } role
               && !AdminGrantRules.IsAdminRole(role.Id, new Dictionary<string, IReadOnlyList<string>> { [role.Id] = role.Functions })
               && GrantCeilingRules.Reason(caller, role.Id, role.Functions) is null
            ? role.Id
            : "";
    }

    /// <summary>A pool found by the search ("datacenter/pool"): its datacenter and its name; null if the identifier does not have this shape.</summary>
    public static (string DatacenterId, string Pool)? SplitPool(string poolId)
    {
        ArgumentNullException.ThrowIfNull(poolId);
        var slash = poolId.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < poolId.Length - 1 ? (poolId[..slash], poolId[(slash + 1)..]) : null;
    }

    /// <summary>The boxes ticked by default by the suggestions (the pool and what carries its name).</summary>
    public static IReadOnlySet<string> CheckedByDefault(SuggestionsDto suggestions)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        return suggestions.Items.Where(i => i.Checked).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The detail of a suggestion: "7 VM", "same name", "used by 5 VM", "mounted on 2 VM".</summary>
    public static string ItemHint(SuggestedObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Reason switch
        {
            SuggestReason.Pool => Words.N(item.UsedByVms, T("VM"), T("VM@@pluriel")),
            SuggestReason.SameName when item.UsedByVms == 0 => T("même nom"),
            SuggestReason.SameName => T("même nom, {0}", UsedBy(item)),
            _ => UsedBy(item)
        };
    }

    private static string UsedBy(SuggestedObject item) => item.Type == ObjectMemberType.Iso
        ? T("montée sur {0}", Words.N(item.UsedByVms, T("VM"), T("VM@@pluriel")))
        : T("utilisé par {0}", Words.N(item.UsedByVms, T("VM"), T("VM@@pluriel")));

    /// <summary>The members of the created group: the pool always, then the ticked suggestions.</summary>
    public static IReadOnlyList<ObjectGroupMemberDto> PoolGroupMembers(SuggestionsDto suggestions, IReadOnlySet<string> checkedIds)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        ArgumentNullException.ThrowIfNull(checkedIds);
        return [.. suggestions.Items.Where(i => i.Reason == SuggestReason.Pool || checkedIds.Contains(i.Id))
            .Select(i => new ObjectGroupMemberDto { Type = i.Type, Id = i.Id, Label = ObjectGroupViewRules.LabelOf(new ObjectSearchResultDto(i.Type, i.Id, i.Label, suggestions.DatacenterName)) })];
    }

    /// <summary>The name of the created group: empty or already taken (the API refuses two groups with the same name); null if it is fine.</summary>
    public static string? PoolGroupError(string name, IEnumerable<ObjectGroupDto> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            return T("Donnez un nom au groupe d'objets.");
        return existing.Any(g => string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            ? T("Un groupe d'objets « {0} » existe déjà : choisissez-le dans « Un groupe d'objets existant » ou changez le nom.", trimmed)
            : null;
    }

    /// <summary>Can the wizard grant: who, a role, and ticked groups or a pool with a group name?</summary>
    public static bool CanGive(string? who, string? role, AssistantWhere where, int groupsPicked, bool poolLoaded) =>
        !string.IsNullOrEmpty(who) && !string.IsNullOrEmpty(role) && (where == AssistantWhere.Groups ? groupsPicked > 0 : poolLoaded);

    /// <summary>
    ///     Objects that the person already reaches through their own rights (to be added to those of the granted role before
    ///     <see cref="NotSeen" />): their object groups expanded, a customer as is; "all" counts as a whole datacenter (nothing stays closed).
    /// </summary>
    public static IReadOnlyList<ObjectGroupMemberDto> HeldMembers(PrincipalType type, string id, IEnumerable<AssignmentDto> assignments,
        IReadOnlyDictionary<string, ObjectGroupDto> groups)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var held = new List<ObjectGroupMemberDto>();
        foreach (var a in assignments.Where(a => a.PrincipalType == type && string.Equals(a.PrincipalId, id, StringComparison.Ordinal)))
        {
            if (a.ScopeType == ScopeType.All)
                held.Add(new ObjectGroupMemberDto { Type = ObjectMemberType.Datacenter, Id = ObjectGroupRules.Wildcard });
            else if (a.ScopeType == ScopeType.Client && a.ScopeId is not null)
                held.Add(new ObjectGroupMemberDto { Type = ObjectMemberType.Client, Id = a.ScopeId });
            else if (a.ScopeType == ScopeType.Group && a.ScopeId is not null)
                held.AddRange(ObjectGroupRules.Expand(groups, a.ScopeId));
        }

        return held;
    }

    /// <summary>
    ///     What the person will not see, according to what the groups open (their expanded objects): "the nodes", "the other VMs", "PBS". A
    ///     whole datacenter or a customer opens too much to say "never": empty list. Rights already held: <see cref="HeldMembers" />.
    /// </summary>
    public static IReadOnlyList<string> NotSeen(IEnumerable<ObjectGroupMemberDto> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var types = members.Select(m => m.Type).ToHashSet();
        if (types.Overlaps([ObjectMemberType.Datacenter, ObjectMemberType.Client]))
            return [];
        var list = new List<string>();
        if (!types.Contains(ObjectMemberType.Node))
            list.Add(T("les nœuds"));
        list.Add(types.Overlaps([ObjectMemberType.Vm, ObjectMemberType.Pool, ObjectMemberType.DockerHost]) ? T("les autres VM") : T("les VM"));
        if (!types.Overlaps([ObjectMemberType.PbsServer, ObjectMemberType.Datastore]))
            list.Add("PBS");
        return list;
    }

    /// <summary>"Zoé Imbert will see neither the nodes, nor the other VMs, nor PBS."; empty when there is nothing closed to mention.</summary>
    public static string NotSeenSentence(string who, IReadOnlyList<string> notSeen)
    {
        ArgumentNullException.ThrowIfNull(notSeen);
        return notSeen.Count == 0 ? "" : T("{0} ne verra ni {1}.", who, string.Join(T(", ni "), notSeen));
    }

    /// <summary>
    ///     The summary, before "Give": "Zoé Imbert will have the Infra operator role on the object group dev: the dev pool, the dev storage…".
    ///     <paramref name="groupNames" />: the groups given; <paramref name="created" />: the objects of the created group (pool mode), listed.
    /// </summary>
    public static string Summary(string who, string roleName, IReadOnlyList<string> groupNames, IReadOnlyList<ObjectGroupMemberDto>? created)
    {
        ArgumentNullException.ThrowIfNull(groupNames);
        var groups = groupNames.Count == 1
            ? T("le groupe d'objets {0}", groupNames[0])
            : T("les groupes d'objets {0}", Words.List(groupNames, 4));
        var text = T("{0} aura le rôle {1} sur {2}", who, roleName, groups);
        if (created is { Count: > 0 })
            text += T(" : {0}", Words.List([.. created.Select(Phrase)], 8));
        return text + ".";
    }

    private static string Phrase(ObjectGroupMemberDto member)
    {
        var name = ObjectGroupViewRules.MemberName(member);
        return member.Type switch
        {
            ObjectMemberType.Pool => T("le pool {0}", name),
            ObjectMemberType.Storage => T("le stockage {0}", name),
            ObjectMemberType.Network => T("le réseau {0}", name),
            ObjectMemberType.Iso => T("l'ISO {0}", name),
            _ => $"{ObjectGroupViewRules.TypeName(member.Type)} {name}"
        };
    }
}
