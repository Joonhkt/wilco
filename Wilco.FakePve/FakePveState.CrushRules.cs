using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     CRUSH rules tab: "crush-rule-new nom:racine:niveau:classe", "crush-rule-rm nom", "crush-rule-rename
///     ancien:nouveau", in the format of the real script and of the Ceph errors: absent root (ENOENT), level without a bucket or class without a disk
///     (EINVAL), rule used by a pool (EBUSY). Created rules go into the CRUSH map (GET …/ceph/crush) and into GET …/ceph/rules.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Rules created by "crush-rule-new" (or renamed): number, root, level, class (null: all).</summary>
    private readonly SortedDictionary<string, (int Id, string Root, string Type, string? Class)> _CephCustomRules = new(StringComparer.Ordinal);

    /// <summary>Original rules (replicated_ssd, rep-zone…) removed; a created rule of the same name replaces them.</summary>
    private readonly HashSet<string> _CephRulesGone = new(StringComparer.Ordinal);

    internal FakeShellAnswer? CrushRulesSsh(string node, string? command)
    {
        if (command is null)
            return null;
        var parts = command.Split(' ');
        if (parts[0] is not ("crush-rule-new" or "crush-rule-rm" or "crush-rule-rename"))
            return null;
        // Every version of wilco knows them; an old integer one does not.
        if (Shell(node).Version < FakeScriptVersion.Of(0, 0, 0) || parts.Length != 2)
            return Refused(command);
        return parts[0] switch
        {
            "crush-rule-new" when FakeCrushNewRegex().Match(parts[1]) is { Success: true } m =>
                CrushRuleCreate(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value == "_" ? null : m.Groups[4].Value),
            "crush-rule-rm" when FakeCrushNameRegex().IsMatch(parts[1]) => CrushRuleRemove(parts[1]),
            // Like the script: only the temporary rule of an edit takes its name back, never to the default rule or a site rule.
            "crush-rule-rename" when parts[1].Split(':') is [var from, var to] && FakeCrushNameRegex().IsMatch(from) && FakeCrushNameRegex().IsMatch(to)
                                     && from.EndsWith("-new", StringComparison.Ordinal) && to.StartsWith(from[..^4], StringComparison.Ordinal)
                                     && to != "replicated_rule" && !to.StartsWith("wilco_sites_", StringComparison.Ordinal) && !to.StartsWith("wilco_hosts_", StringComparison.Ordinal) =>
                CrushRuleRename(from, to),
            _ => Refused(command)
        };
    }

    private FakeShellAnswer CrushRuleCreate(string name, string root, string type, string? deviceClass)
    {
        lock (_Lock)
        {
            EnsureCeph();
            if (Options.CephRuleRefused.Contains(name, StringComparer.Ordinal))
                return new FakeShellAnswer(22, []) { Errors = [$"Error EINVAL: rule {name} refused"] };
            if (CephRuleIds().ContainsKey(name))
                return new FakeShellAnswer(3, []) { Errors = [$"rule {name} exists"] };
            if (root != "default")
                return new FakeShellAnswer(2, []) { Errors = [$"Error ENOENT: root item {root} does not exist"] };
            if (!CrushTypesPresent().Contains(type))
                return new FakeShellAnswer(22, []) { Errors = [$"Error EINVAL: no bucket of type {type} under {root}"] };
            if (deviceClass is not null && deviceClass != "ssd")
                return new FakeShellAnswer(22, []) { Errors = [$"Error EINVAL: device class {deviceClass} does not exist"] };
            _CephCustomRules[name] = (CephRuleIds().Values.Max() + 1, root, type, deviceClass);
            return new FakeShellAnswer(0, [$"rule={name}"]);
        }
    }

    private FakeShellAnswer CrushRuleRemove(string name)
    {
        lock (_Lock)
        {
            EnsureCeph();
            if (name == "replicated_rule")
                return new FakeShellAnswer(3, []) { Errors = ["default rule kept"] };
            if (CephPools(_Nodes[0].Name).Any(p => (string?)p["crush_rule_name"] == name))
                return new FakeShellAnswer(16, []) { Errors = [$"Error EBUSY: crush rule {name} in use by pools"] };
            // Like Ceph: an absent rule is not an error.
            _CephCustomRules.Remove(name);
            var site = _CephSiteRules.Keys.Where(a => SiteRuleName(a) == name).ToList();
            foreach (var argument in site)
                _CephSiteRules.Remove(argument);
            if (site.Count == 0)
                _CephRulesGone.Add(name);
            return new FakeShellAnswer(0, [$"removed={name}"]);
        }
    }

    private FakeShellAnswer CrushRuleRename(string from, string to)
    {
        lock (_Lock)
        {
            EnsureCeph();
            if (CephRuleIds().ContainsKey(to))
                return new FakeShellAnswer(3, []) { Errors = [$"rule {to} exists"] };
            if (!_CephCustomRules.Remove(from, out var rule))
                return new FakeShellAnswer(2, []) { Errors = [$"Error ENOENT: rule {from} does not exist"] };
            _CephCustomRules[to] = rule;
            // A pool points to the rule number: it follows the rule under its new name.
            foreach (var (pool, set) in _CephPoolRules.Where(p => p.Value.Rule == from).ToList())
                _CephPoolRules[pool] = set with { Rule = to };
            return new FakeShellAnswer(0, [$"renamed={to}"]);
        }
    }

    /// <summary>Bucket types of the simulated tree: host, and datacenter and room when nodes are placed in sites.</summary>
    private HashSet<string> CrushTypesPresent()
    {
        var types = new HashSet<string>(StringComparer.Ordinal) { "host" };
        if (_CephSites.Count > 0)
            types.UnionWith(_CephSites.Values.Any(s => s.Zone is not null) ? ["datacenter", "room"] : ["datacenter"]);
        return types;
    }

    /// <summary>Original rule still in the map (neither removed, nor replaced by a created rule of the same name).</summary>
    private bool BaseRuleKept(string name) => !_CephRulesGone.Contains(name) && !_CephCustomRules.ContainsKey(name);

    /// <summary>Rules created by "crush-rule-new", in the crushtool -d format.</summary>
    private void AppendCustomRules(System.Text.StringBuilder map)
    {
        foreach (var (name, rule) in _CephCustomRules)
        {
            var take = rule.Class is null ? rule.Root : $"{rule.Root} class {rule.Class}";
            map.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"rule {name} {{\n\tid {rule.Id}\n\ttype replicated\n\tstep take {take}\n\tstep chooseleaf firstn 0 type {rule.Type}\n\tstep emit\n}}\n");
        }
    }

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9_.-]{0,63}):([A-Za-z0-9][A-Za-z0-9_.-]{0,63}):([a-z][a-z0-9_]{0,31}):(_|[a-z0-9][a-z0-9_]{0,15})\z", RegexOptions.CultureInvariant)]
    private static partial Regex FakeCrushNewRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex FakeCrushNameRegex();
}
