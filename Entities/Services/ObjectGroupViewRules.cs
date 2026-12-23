using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>An object the picker offers: the search result, and why it cannot be added (a group that closes a loop).</summary>
public sealed record ObjectCandidate(ObjectSearchResultDto Object, string? Refusal);

/// <summary>
///     Pure core of the Permissions › Objects screen: icon and label of the kinds, badges of a group's content, "given to", loop
///     refused before sending (with its reason), label of an added object, sentences of "Where is it used?" and of deletion.
/// </summary>
public static class ObjectGroupViewRules
{
    /// <summary>Bootstrap Icons icon of an object kind.</summary>
    public static string Icon(ObjectMemberType type) => type switch
    {
        ObjectMemberType.Group => "bi-folder2-open",
        ObjectMemberType.Datacenter => "bi-buildings",
        ObjectMemberType.Node => "bi-hdd-rack",
        ObjectMemberType.Vm or ObjectMemberType.DockerHost => "bi-pc-display",
        ObjectMemberType.Pool => "bi-collection",
        ObjectMemberType.Template => "bi-copy",
        ObjectMemberType.Iso => "bi-disc",
        ObjectMemberType.Storage => "bi-device-hdd",
        ObjectMemberType.Network => "bi-diagram-3",
        ObjectMemberType.PbsServer or ObjectMemberType.Datastore => "bi-archive",
        ObjectMemberType.FirewallProfile => "bi-shield-lock",
        ObjectMemberType.LaboEnvironment => "bi-flask",
        ObjectMemberType.Client => "bi-person-vcard",
        _ => "bi-box"
    };

    /// <summary>Kind in a filter or a badge: "Group", "VM pool", "Storage"… (capitalized).</summary>
    public static string TypeName(ObjectMemberType type) => type switch
    {
        ObjectMemberType.Group => T("Groupe"),
        ObjectMemberType.Datacenter => T("Datacenter"),
        ObjectMemberType.Node => T("Nœud"),
        ObjectMemberType.Vm => T("VM"),
        ObjectMemberType.Pool => T("Pool de VM"),
        ObjectMemberType.Template => T("Modèle"),
        ObjectMemberType.Iso => T("ISO"),
        ObjectMemberType.Storage => T("Stockage"),
        ObjectMemberType.Network => T("Réseau"),
        ObjectMemberType.PbsServer => T("Serveur PBS"),
        ObjectMemberType.Datastore => T("Datastore PBS"),
        ObjectMemberType.FirewallProfile => T("Pare-feu"),
        ObjectMemberType.DockerHost => T("Hôte Docker"),
        ObjectMemberType.LaboEnvironment => T("Labo"),
        ObjectMemberType.Client => T("Client"),
        _ => type.ToString()
    };

    /// <summary>Readable name of a member: its label, otherwise its identifier.</summary>
    public static string MemberName(ObjectGroupMemberDto member) => string.IsNullOrWhiteSpace(member.Label) ? member.Id : member.Label;

    /// <summary>The first members of a group (its groups first) for the list badges, and how many remain hidden.</summary>
    public static (IReadOnlyList<ObjectGroupMemberDto> Shown, int Hidden) Chips(ObjectGroupDto group, int max)
    {
        ArgumentNullException.ThrowIfNull(group);
        var members = group.Members.OrderBy(m => m.Type == ObjectMemberType.Group ? 0 : 1).ThenBy(m => m.Type).ToList();
        return members.Count <= max ? (members, 0) : (members.Take(max).ToList(), members.Count - max);
    }

    /// <summary>Saved label of an object added from the picker: "dev (Lyon)", its datacenter or node after the name.</summary>
    public static string LabelOf(ObjectSearchResultDto found) =>
        string.IsNullOrWhiteSpace(found.Detail) ? found.Label : found.Label.EndsWith(')') ? $"{found.Label} · {found.Detail}" : $"{found.Label} ({found.Detail})";

    public static ObjectGroupMemberDto ToMember(ObjectSearchResultDto found) => new() { Type = found.Type, Id = found.Id, Label = LabelOf(found) };

    /// <summary>
    ///     Picker results for the current group: members already there and itself removed; a group that would close a loop is kept, with
    ///     the reason ("dev already contains tests, which contains dev"), so the person reads it instead of looking for it in vain.
    ///     A built-in group never contains a group: no group is offered.
    /// </summary>
    public static IReadOnlyList<ObjectCandidate> Candidates(IEnumerable<ObjectSearchResultDto> found, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        string? editedId, string editedName, IReadOnlyCollection<ObjectGroupMemberDto> members)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(members);
        var already = members.Select(m => (m.Type, m.Id)).ToHashSet();
        // Group being edited, as it would be saved: used to find the loop (a new group has no identifier yet).
        const string draft = "\0draft";
        var id = editedId ?? draft;
        var edited = new ObjectGroupDto { Id = id, Name = editedName, Members = [.. members] };
        string Name(string groupId) => groupId == id ? editedName : groups.GetValueOrDefault(groupId)?.Name ?? groupId;
        var list = new List<ObjectCandidate>();
        foreach (var item in found)
        {
            if (already.Contains((item.Type, item.Id)) || (item.Type == ObjectMemberType.Group && item.Id == editedId))
                continue;
            if (item.Type != ObjectMemberType.Group)
            {
                list.Add(new ObjectCandidate(item, null));
                continue;
            }

            var withIt = edited with { Members = [.. members, new ObjectGroupMemberDto { Type = ObjectMemberType.Group, Id = item.Id, Label = item.Label }] };
            var cycle = ObjectGroupRules.FindCycle(groups, withIt);
            list.Add(new ObjectCandidate(item, cycle is null ? null : ObjectGroupRules.CycleMessage(cycle, Name)));
        }

        return list;
    }

    /// <summary>
    ///     "Given to" of a group: the groups of people by name, then the number of people and keys ("Équipe Support, 2 people, 1 key");
    ///     empty if nobody has it.
    /// </summary>
    public static string GivenText(IEnumerable<ObjectHolderDto> holders)
    {
        ArgumentNullException.ThrowIfNull(holders);
        var list = holders.ToList();
        var parts = new List<string>();
        parts.AddRange(list.Where(h => h.Kind == ObjectHolderKind.PeopleGroup).Select(h => h.Name).Distinct(StringComparer.Ordinal));
        var people = list.Where(h => h.Kind == ObjectHolderKind.Person).Select(h => h.Id).Distinct(StringComparer.Ordinal).Count();
        if (people > 0)
            parts.Add(Words.N(people, T("personne"), T("personnes")));
        var keys = list.Where(h => h.Kind == ObjectHolderKind.Key).Select(h => h.Id).Distinct(StringComparer.Ordinal).Count();
        if (keys > 0)
            parts.Add(Words.N(keys, T("clé"), T("clés")));
        return string.Join(", ", parts);
    }

    /// <summary>Who holds the group, named: "Zoé Imbert (Infra operator)", "the group Équipe Lyon (Infra read)", "the key ci-deploy-dev, of Zoé Imbert".</summary>
    public static string HolderText(ObjectHolderDto holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        return holder.Kind switch
        {
            ObjectHolderKind.Key => T("la clé {0}", holder.Name) + (string.IsNullOrEmpty(holder.Owner) ? "" : T(" de {0}", holder.Owner)),
            ObjectHolderKind.PeopleGroup => T("le groupe {0}", holder.Name) + RoleSuffix(holder),
            _ => holder.Name + RoleSuffix(holder)
        };
    }

    /// <summary>Who holds the group, in one sentence: "Zoé Imbert (Infra operator), the group Équipe Lyon (Infra read) and the key ci-deploy-dev".</summary>
    public static string HoldersSentence(IReadOnlyList<ObjectHolderDto> holders)
    {
        ArgumentNullException.ThrowIfNull(holders);
        return Words.List([.. holders.Select(HolderText).Distinct(StringComparer.Ordinal)], int.MaxValue);
    }

    private static string RoleSuffix(ObjectHolderDto holder) => string.IsNullOrEmpty(holder.Role) ? "" : $" ({FunctionCatalog.RoleNameFromStored(holder.Role)})";

    /// <summary>
    ///     Chain of a group that contains the object: "équipe-lyon, through dev" (the group, then those through which it contains it); a
    ///     single one: its name.
    /// </summary>
    public static string ChainText(ObjectUsageGroupDto group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.Chain.Count <= 1 ? group.Name : T("{0}, par {1}", group.Name, string.Join(", ", group.Chain.Skip(1)));
    }

    /// <summary>
    ///     What explains that a person, a group or a key reaches the object: "Infra operator on dev"; through a parent group:
    ///     "Infra read on équipe-lyon, which contains dev"; a key: "narrowed to dev".
    /// </summary>
    public static string HolderReason(ObjectHolderDto holder, ObjectUsageDto usage)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ArgumentNullException.ThrowIfNull(usage);
        var chain = usage.Groups.FirstOrDefault(g => g.Id == holder.ViaGroupId)?.Chain ?? [];
        var inner = chain.Count > 1 ? chain[1] : null;
        if (holder.Kind == ObjectHolderKind.Key)
            return inner is null ? T("resserrée à {0}", holder.ViaGroupName) : T("resserrée à {0}, qui contient {1}", holder.ViaGroupName, inner);
        var role = string.IsNullOrEmpty(holder.Role) ? "" : FunctionCatalog.RoleNameFromStored(holder.Role) + " ";
        return inner is null ? T("{0}sur {1}", role, holder.ViaGroupName) : T("{0}sur {1}, qui contient {2}", role, holder.ViaGroupName, inner);
    }
}
