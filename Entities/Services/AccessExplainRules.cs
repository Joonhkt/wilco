using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "What … has a right to", apart from the rights computation: per datacenter, in French, what a person or a group of people
///     sees and does, and why (the role, the object group with the chain of groups, the group of people). Pure: the API reads the data.
/// </summary>
public static class AccessExplainRules
{
    /// <summary>Key of the "all datacenters" section (role given on everything); "": objects of no datacenter (customers, PBS, lab).</summary>
    private const string AllKey = "*";

    private const int MaxFunctionsShown = 4;

    private sealed record Entry(string Section, ExplainReason Reason, ObjectMemberType? Type, string Label, IReadOnlyList<string> Functions);

    public static AccessExplanationDto Explain(ExplainInput input)
    {
        var assignments = input.Assignments.Select(a => a.Assignment).ToList();
        if (AccessRules.IsBlocked(assignments))
            return Result(input, true, [], [Messages.Explain_Never_Blocked]);

        var entries = new List<Entry>();
        foreach (var (assignment, via) in input.Assignments)
            Collect(input, assignment, via, entries);

        var sections = entries.GroupBy(e => e.Section)
            .Select(group => new ExplainSection(group.Key is AllKey or "" ? null : group.Key, SectionTitle(input, group.Key), Lines(input, group)))
            .OrderBy(s => s.DatacenterId is null ? (s.Title == Messages.Explain_Section_All ? 0 : 2) : 1)
            .ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return Result(input, false, sections, sections.Count == 0 ? [] : Never(input, entries));
    }

    private static AccessExplanationDto Result(ExplainInput input, bool blocked, IReadOnlyList<ExplainSection> sections, IReadOnlyList<string> never) => new()
    {
        PrincipalId = input.PrincipalId, DisplayName = input.DisplayName, IsGroup = input.IsGroup, Blocked = blocked,
        SeesNothing = sections.Count == 0, Sections = sections, Never = never,
        Summary = sections.Count == 0 ? string.Format(CultureInfo.CurrentCulture, blocked ? Messages.Explain_Summary_Blocked : Messages.Explain_Summary_Nothing, input.DisplayName) : ""
    };

    // ------------------------------------------------------------------------------------------- Collecte

    private static void Collect(ExplainInput input, AssignmentDto assignment, string? via, List<Entry> entries)
    {
        var declared = assignment.Profile == Profiles.AdminInfra
            ? Capabilities.All
            : input.Roles.GetValueOrDefault(assignment.Profile) ?? FunctionCatalog.LegacyFunctions(assignment.Profile) ?? [];
        var functions = FunctionCatalog.Expand(declared);
        var roleName = FunctionCatalog.RoleName(assignment.Profile, input.RoleNames.GetValueOrDefault(assignment.Profile) ?? assignment.Profile);
        if (assignment.ScopeType == ScopeType.Group)
        {
            if (assignment.ScopeId is null || !input.ObjectGroups.TryGetValue(assignment.ScopeId, out var group))
                return;
            foreach (var leaf in ObjectGroupRules.ExpandWithChains(input.ObjectGroups, assignment.ScopeId))
            foreach (var target in ObjectGroupRules.Targets(leaf.Member))
            {
                var opened = functions.Where(target.Kind.Opens).ToList();
                if (opened.Count == 0)
                    continue;
                var chain = leaf.Chain.Select(id => input.ObjectGroups.GetValueOrDefault(id)?.Name ?? id).ToList();
                var reason = new ExplainReason(assignment.Profile, roleName, group.Id, group.Name, chain, via);
                var memberLabel = leaf.Member.Label ?? leaf.Member.Id;
                // Deleted in Proxmox: reported as "not found", like in the group editor, never as present.
                entries.Add(new Entry(SectionOf(target.Scope, target.Id), reason, leaf.Member.Type,
                    leaf.Member.NotFound ? string.Format(CultureInfo.CurrentCulture, Messages.Explain_Object_NotFound, memberLabel) : memberLabel, opened));
            }

            return;
        }

        var legacy = functions.Where(f => FunctionCatalog.ValidOn(f, assignment.ScopeType)).ToList();
        if (legacy.Count == 0)
            return;
        var plain = new ExplainReason(assignment.Profile, roleName, null, null, [], via);
        var label = assignment.ScopeLabel ?? assignment.ScopeId ?? "";
        entries.Add(assignment.ScopeType switch
        {
            ScopeType.All => new Entry(AllKey, plain, null, "", legacy),
            // The lab belongs to no datacenter: placed outside datacenters, never under "All datacenters".
            ScopeType.Labo => new Entry("", plain, ObjectMemberType.LaboEnvironment, "", legacy),
            ScopeType.Datacenter => new Entry(assignment.ScopeId ?? "", plain, ObjectMemberType.Datacenter, label, legacy),
            ScopeType.Pool => new Entry(SectionOf(ScopeType.Pool, assignment.ScopeId), plain, ObjectMemberType.Pool, label, legacy),
            ScopeType.Vm => new Entry(SectionOf(ScopeType.Vm, assignment.ScopeId), plain, ObjectMemberType.Vm, label, legacy),
            _ => new Entry("", plain, ObjectMemberType.Client, label, legacy)
        });
    }

    private static string SectionOf(ScopeType scope, string? id) => AccessRules.DatacenterOf(scope, id) ?? "";

    // ------------------------------------------------------------------------------------------- Rows

    private static string SectionTitle(ExplainInput input, string key) =>
        key == AllKey ? Messages.Explain_Section_All : key == "" ? Messages.Explain_Section_Other : input.Datacenters.GetValueOrDefault(key) ?? key;

    private static List<ExplainLine> Lines(ExplainInput input, IEnumerable<Entry> entries) =>
        entries.GroupBy(e => (e.Reason.RoleId, e.Reason.ObjectGroupId, Chain: string.Join('\u001f', e.Reason.Chain), e.Reason.PeopleGroupName, e.Type))
            .Select(group => Line(input, group.First().Reason, group.Key.Type, [.. group.Select(e => e.Label).Where(l => l.Length > 0).Distinct(StringComparer.Ordinal)],
                [.. group.SelectMany(e => e.Functions).Distinct(StringComparer.Ordinal).OrderBy(FunctionCatalog.Rank)]))
            .OrderBy(l => FunctionCatalog.Rank(l.Functions[0])).ThenBy(l => l.Text, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static ExplainLine Line(ExplainInput input, ExplainReason reason, ObjectMemberType? type, IReadOnlyList<string> objects, IReadOnlyList<string> functions)
    {
        var what = string.Join(", ", objects.Select(o => ObjectPhrase(type, o)));
        if (objects.Count == 0)
            what = ObjectPhrase(type, "");
        var text = type is ObjectMemberType.Storage or ObjectMemberType.Network or ObjectMemberType.Iso
            ? string.Format(CultureInfo.CurrentCulture, Messages.Explain_Line_Use, what)
            : type == ObjectMemberType.Template && functions.Contains(Capabilities.VmCreate, StringComparer.Ordinal)
                ? string.Format(CultureInfo.CurrentCulture, Messages.Explain_Line_Clone, what)
                : string.Format(CultureInfo.CurrentCulture, Messages.Explain_Line, FunctionsText(functions), what);
        return new ExplainLine(text, Why(input.IsGroup, input.DisplayName, reason), functions, objects, reason);
    }

    private static string FunctionsText(IReadOnlyList<string> functions)
    {
        var labels = functions.Select(f => FunctionCatalog.Find(f)?.Label ?? f).ToList();
        return labels.Count <= MaxFunctionsShown
            ? string.Join(", ", labels)
            : string.Format(CultureInfo.CurrentCulture, Messages.Explain_Functions_Many, string.Join(", ", labels.Take(MaxFunctionsShown - 1)), labels.Count - MaxFunctionsShown + 1);
    }

    private static string ObjectPhrase(ObjectMemberType? type, string label)
    {
        var format = type switch
        {
            null => Messages.Explain_Object_All,
            ObjectMemberType.Datacenter => Messages.Explain_Object_Datacenter,
            ObjectMemberType.Node => Messages.Explain_Object_Node,
            ObjectMemberType.Vm or ObjectMemberType.DockerHost => Messages.Explain_Object_Vm,
            ObjectMemberType.Pool => Messages.Explain_Object_Pool,
            ObjectMemberType.Template => Messages.Explain_Object_Template,
            ObjectMemberType.Iso => Messages.Explain_Object_Iso,
            ObjectMemberType.Storage => Messages.Explain_Object_Storage,
            ObjectMemberType.Network => Messages.Explain_Object_Network,
            ObjectMemberType.PbsServer => Messages.Explain_Object_Pbs,
            ObjectMemberType.Datastore => Messages.Explain_Object_Datastore,
            ObjectMemberType.FirewallProfile => Messages.Explain_Object_FirewallProfile,
            ObjectMemberType.LaboEnvironment => Messages.Explain_Object_Labo,
            ObjectMemberType.Client => Messages.Explain_Object_Client,
            _ => "{0}"
        };
        return string.Format(CultureInfo.CurrentCulture, format, label);
    }

    /// <summary>"Infra operator on the object group equipe-lyon, which contains web-acme, given to the group Équipe Lyon".</summary>
    private static string Why(bool isGroup, string displayName, ExplainReason reason)
    {
        var culture = CultureInfo.CurrentCulture;
        var text = reason.ObjectGroupName is null
            ? string.Format(culture, Messages.Explain_Why_Role, reason.RoleName)
            : string.Format(culture, Messages.Explain_Why_Group, reason.RoleName, reason.ObjectGroupName);
        if (reason.Chain.Count > 1)
            text += string.Format(culture, Messages.Explain_Why_Contains, string.Join(" › ", reason.Chain.Skip(1)));
        return text + (reason.PeopleGroupName is not null ? string.Format(culture, Messages.Explain_Why_ViaGroup, reason.PeopleGroupName)
            : isGroup ? Messages.Explain_Why_ToGroup
            : string.Format(culture, Messages.Explain_Why_ToPerson, displayName));
    }

    // ------------------------------------------------------------------------------------------- "Never"

    private static List<string> Never(ExplainInput input, IReadOnlyList<Entry> entries)
    {
        var never = new List<string>();
        var culture = CultureInfo.CurrentCulture;
        if (entries.Any(e => e.Section == AllKey && e.Type is null))
            return never;
        var whole = entries.Where(e => e.Type == ObjectMemberType.Datacenter).Select(e => e.Section).ToHashSet(StringComparer.Ordinal);
        var touched = entries.Select(e => e.Section).Where(s => s is not (AllKey or "")).Distinct(StringComparer.Ordinal).ToList();
        foreach (var dc in touched.Where(d => !whole.Contains(d)).OrderBy(d => SectionTitle(input, d), StringComparer.CurrentCultureIgnoreCase))
        {
            var seesNodes = entries.Any(e => e.Section == dc && e.Type == ObjectMemberType.Node);
            never.Add(string.Format(culture, seesNodes ? Messages.Explain_Never_OtherVms : Messages.Explain_Never_NodesAndVms, SectionTitle(input, dc)));
        }

        var others = input.Datacenters.Where(d => !touched.Contains(d.Key, StringComparer.Ordinal)).Select(d => d.Value).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (others.Count > 0 && !entries.Any(e => e.Section == AllKey && e.Type is not ObjectMemberType.LaboEnvironment))
            never.Add(string.Format(culture, Messages.Explain_Never_Datacenters, string.Join(", ", others)));
        if (!entries.Any(e => e.Functions.Contains(Capabilities.Pbs)))
            never.Add(Messages.Explain_Never_Pbs);
        if (!entries.Any(e => e.Functions.Contains(Capabilities.RightsManage)))
            never.Add(Messages.Explain_Never_Rights);
        return never;
    }

    /// <summary>
    ///     What stays closed, on one line: the items after the first lose their sentence-initial capital ("The other VMs of Labo;
    ///     the rights and accounts"), except an acronym ("PBS").
    /// </summary>
    public static string NeverText(IEnumerable<string> never) =>
        string.Join(Words.Semicolon, never.Select((item, index) =>
            index == 0 || item.Length < 2 || !char.IsUpper(item[0]) || char.IsUpper(item[1]) ? item : char.ToLower(item[0], CultureInfo.CurrentCulture) + item[1..]));
}
