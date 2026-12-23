using System.Globalization;
using System.Text.Json.Serialization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Item of GET /cluster/ha/resources, with what matters for placement (group on PVE 8, failback on PVE 9).</summary>
internal sealed record PveHaResourceEntry
{
    public string Sid { get; init; } = "";
    public string? Group { get; init; }

    /// <summary>PVE 9: the resource returns on its own to its preferred node (1 by default).</summary>
    public int? Failback { get; init; }
}

/// <summary>Item of GET /cluster/ha/groups (PVE 8): "nodes" = "pve1:2,pve2:1".</summary>
internal sealed record PveHaGroup
{
    public string Group { get; init; } = "";
    public string? Nodes { get; init; }
    public int? Restricted { get; init; }
    public int? Nofailback { get; init; }
}

/// <summary>Item of GET /cluster/ha/rules (PVE 9): node affinity rule ("node-affinity") or rule between resources.</summary>
internal sealed record PveHaRule
{
    public string Rule { get; init; } = "";
    public string? Type { get; init; }

    /// <summary>"vm:101,vm:105".</summary>
    public string? Resources { get; init; }

    public string? Nodes { get; init; }
    public int? Strict { get; init; }

    [JsonPropertyName("disable")]
    public int? Disabled { get; init; }

    /// <summary>Rule between resources: "positive" or "negative".</summary>
    public string? Affinity { get; init; }

    public string? Comment { get; init; }
}

/// <summary>Node preference of an HA resource: priorities, restriction (restricted group, strict rule), automatic failback.</summary>
/// <param name="Label">"HA group 'prod'" or "HA rule 'x'", ready to display.</param>
/// <param name="Priorities">Priority of each listed node (higher = preferred).</param>
/// <param name="Restricted">The resource can only run on the listed nodes.</param>
/// <param name="Failback">It returns on its own to the preferred node as soon as it is available.</param>
internal sealed record HaAffinity(string Label, IReadOnlyDictionary<string, int> Priorities, bool Restricted, bool Failback);

/// <summary>
///     HA groups (PVE 8) and node affinity rules (PVE 9) (pure core, tested): where HA lets a VM go, and whether it will bring it back
///     on its own. A VM evacuated to a lower priority node returns to the preferred node without "nofailback": the node must
///     then be put in HA maintenance.
/// </summary>
internal static class HaAffinityRules
{
    /// <summary>"pve1:2,pve2:1,pve3" → pve1 = 2, pve2 = 1, pve3 = 0 (missing priority: 0, like Proxmox).</summary>
    public static IReadOnlyDictionary<string, int> ParseNodes(string? nodes)
    {
        var priorities = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in (nodes ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split(':', 2);
            priorities[parts[0]] = parts.Length == 2 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority) ? priority : 0;
        }

        return priorities;
    }

    /// <summary>Affinity of each HA resource (by SID): its group, or the active node affinity rule that lists it.</summary>
    public static IReadOnlyDictionary<string, HaAffinity> Resolve(IReadOnlyList<PveHaResourceEntry> resources, IReadOnlyList<PveHaGroup> groups,
        IReadOnlyList<PveHaRule> rules)
    {
        var byGroup = groups.GroupBy(g => g.Group, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var nodeRules = rules.Where(r => r.Type == "node-affinity" && r.Disabled != 1)
            .Select(r => (Rule: r, Sids: (r.Resources ?? "").Split(',', StringSplitOptions.TrimEntries))).ToList();
        var result = new Dictionary<string, HaAffinity>(StringComparer.Ordinal);
        foreach (var resource in resources)
        {
            if (resource.Group is { Length: > 0 } name && byGroup.TryGetValue(name, out var group))
            {
                result[resource.Sid] = new HaAffinity(F(Messages.N3_Ha_GroupLabel, group.Group), ParseNodes(group.Nodes),
                    group.Restricted == 1, group.Nofailback != 1);
                continue;
            }

            var rule = nodeRules.FirstOrDefault(r => r.Sids.Contains(resource.Sid, StringComparer.Ordinal)).Rule;
            if (rule is not null)
            {
                result[resource.Sid] = new HaAffinity(F(Messages.N3_Ha_RuleLabel, rule.Rule), ParseNodes(rule.Nodes),
                    rule.Strict == 1, resource.Failback != 0);
            }
        }

        return result;
    }

    /// <summary>
    ///     Would the VM, moved from <paramref name="source" /> to <paramref name="target" />, return there on its own? Yes if automatic
    ///     failback is active and the source has a higher priority than the target (an unlisted node comes after all the others).
    /// </summary>
    public static bool ReturnsTo(HaAffinity affinity, string source, string target) =>
        affinity.Failback && Priority(affinity, source) > Priority(affinity, target);

    /// <summary>
    ///     Node where HA will send the VM back if it is on <paramref name="node" />: the highest priority one of the rule, when the node
    ///     is not allowed (restricted group, strict rule) or has a lower priority with automatic failback active; null otherwise.
    /// </summary>
    public static string? SendsAwayFrom(HaAffinity affinity, string node)
    {
        if (affinity.Priorities.Count == 0)
            return null;
        var best = affinity.Priorities.Values.Max();
        var preferred = affinity.Priorities.Where(p => p.Value == best).Select(p => p.Key).Order(StringComparer.Ordinal).First();
        if (affinity.Restricted && !affinity.Priorities.ContainsKey(node))
            return preferred;
        return affinity.Failback && Priority(affinity, node) < best ? preferred : null;
    }

    /// <summary>Nodes where HA accepts the VM (restricted group, strict rule), null if none is excluded.</summary>
    public static IReadOnlySet<string>? AllowedNodes(HaAffinity affinity) =>
        affinity.Restricted ? affinity.Priorities.Keys.ToHashSet(StringComparer.Ordinal) : null;

    /// <summary>
    ///     Groups (PVE 8) and rules (PVE 9) shown on the datacenter page: groups first, each by name; nodes from the highest
    ///     priority to the lowest, then by name.
    /// </summary>
    public static IReadOnlyList<HaPlacementDto> Placements(IReadOnlyList<PveHaGroup> groups, IReadOnlyList<PveHaRule> rules) =>
    [
        .. groups.Where(g => g.Group.Length > 0).OrderBy(g => g.Group, StringComparer.Ordinal).Select(g => new HaPlacementDto
        {
            Name = g.Group, Kind = "group", Nodes = Ordered(g.Nodes), Restricted = g.Restricted == 1, NoFailback = g.Nofailback == 1
        }),
        .. rules.Where(r => r.Rule.Length > 0).OrderBy(r => r.Rule, StringComparer.Ordinal).Select(r => new HaPlacementDto
        {
            Name = r.Rule, Kind = r.Type ?? "node-affinity", Nodes = Ordered(r.Nodes), Restricted = r.Strict == 1, Disabled = r.Disabled == 1,
            Resources = (r.Resources ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), Affinity = r.Affinity,
            Comment = string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment
        })
    ];

    /// <summary>
    ///     PVE 9: VMs of the rule whose return to the preferred node (failback, set on each resource) must be rewritten. The checkbox of the
    ///     window shows "yes" unless all the VMs of the rule have turned it off: left as is on modification, it only affects the added
    ///     VMs (a VM set otherwise in Proxmox keeps its setting); changed, or on creation, all those that differ.
    /// </summary>
    /// <param name="current">Failback of each HA resource, as read.</param>
    /// <param name="previous">Rule as read (modification), null on creation.</param>
    /// <param name="request">Requested rule: its VMs and the "return to the preferred node" checkbox.</param>
    public static IReadOnlyList<string> FailbackWrites(IReadOnlyDictionary<string, bool> current, HaPlacementDto? previous, HaRuleRequest request)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        var untouched = previous is not null && request.Failback == !previous.NoFailback;
        return
        [
            .. request.Resources.Where(r => current.TryGetValue(r, out var back) && back != request.Failback)
                .Where(r => !untouched || !previous!.Resources.Contains(r, StringComparer.Ordinal))
        ];
    }

    /// <summary>
    ///     PVE 9: VMs leaving a node affinity rule (removed on modification, all of them on its deletion) with their failback
    ///     turned off: reset to the Proxmox default (1), otherwise the rule's setting stayed on them with nothing showing it.
    /// </summary>
    public static IReadOnlyList<string> FailbackResets(IReadOnlyDictionary<string, bool> current, IEnumerable<string> before, IEnumerable<string> after)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(before);
        var kept = after.ToHashSet(StringComparer.Ordinal);
        return [.. before.Where(r => !kept.Contains(r) && current.TryGetValue(r, out var back) && !back).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static IReadOnlyList<HaNodePriorityDto> Ordered(string? nodes) =>
    [
        .. ParseNodes(nodes).OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal)
            .Select(n => new HaNodePriorityDto(n.Key, n.Value))
    ];

    private static int Priority(HaAffinity affinity, string node) => affinity.Priorities.TryGetValue(node, out var priority) ? priority : int.MinValue;
}
