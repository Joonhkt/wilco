using Entities.Models;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Ceph;

/// <summary>
///     List of CRUSH rules of "New pool" and "Edit the pool": the rules of the pool's type
///     (<see cref="CephManageRules.RuleTypeError" />; a rule unknown to the map and the current value remain), each said in plain words
///     (<see cref="CephCrushRuleRules.Describe" />), the default rule marked.
/// </summary>
internal static class CephPoolRuleOptions
{
    /// <param name="names">Names of the rules (creation plan; empty: those of the rules read).</param>
    /// <param name="rules">Rules read by the page, to say them in plain words.</param>
    /// <param name="poolType">Pool type ("erasure", otherwise replicated).</param>
    /// <param name="current">Current rule of the pool, always kept.</param>
    public static IReadOnlyList<SelectOption<string>> Of(IReadOnlyList<string> names, IReadOnlyList<CephCrushRuleDto> rules, string? poolType = null,
        string? current = null) =>
    [
        .. names.Concat(rules.Select(r => r.Name)).Append(CephCreateRules.DefaultRule).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(name => name == current || CephManageRules.RuleTypeError(poolType, rules.FirstOrDefault(r => r.Name == name)) is null)
            .Select(name => new SelectOption<string>(name, name)
            {
                Hint = Hint(name, rules.FirstOrDefault(r => r.Name == name)), Icon = "bi-diagram-3"
            })
    ];

    private static string? Hint(string name, CephCrushRuleDto? rule)
    {
        var described = rule is null ? null : CephCrushRuleRules.Describe(rule);
        var lower = described is null ? null : char.ToLower(described[0], System.Globalization.CultureInfo.CurrentCulture) + described[1..];
        if (name != CephCreateRules.DefaultRule)
            return lower;
        return lower is null ? T("par défaut") : $"{lower} · {T("par défaut")}";
    }
}
