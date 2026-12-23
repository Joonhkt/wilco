using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools of the CRUSH rules: the list as text, and the preview of "create" and "delete" with its identifier (nothing is done as long
///     as the person has not seen the preview; a preview that changes gives another one). Same refusals as the page.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Roots (levels, classes), then one line per rule: name, type, in plain words, pools, and what prevents modifying or deleting it.</summary>
    public static string CrushRules(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        var i = CultureInfo.InvariantCulture;
        var lines = overview.CrushRoots.Select(r => string.Create(i,
            $"root {r.Name}: {string.Join(", ", r.Levels.Select(l => $"{l.Type} ({l.Count})"))}; {r.Osds} OSD ({string.Join(", ", r.Classes.Select(c => $"{c.Class} {c.Osds}"))})")).ToList();
        lines.AddRange(overview.CrushRules.Select(r =>
            $"{r.Name} [{r.Type}] {CephCrushRuleRules.Describe(r)} · pools: {(r.Pools.Count == 0 ? "-" : string.Join(", ", r.Pools))}"
            + (CephCrushRuleRules.EditBlock(r) is { } edit ? " · edit: " + edit : "")
            + (CephCrushRuleRules.DeleteBlock(r) is { } delete ? " · delete: " + delete.Replace('\n', ' ') : "")));
        return lines.Count == 0 ? Messages.CephCrush_Unreadable : string.Join(Environment.NewLine, lines);
    }

    /// <summary>Preview identifier of "create_ceph_crush_rule": the request and the map it targets.</summary>
    public static string CrushCreatePreviewId(string datacenterId, CephCrushRuleRequest request, IReadOnlyList<CephCrushRootDto> roots)
    {
        ArgumentNullException.ThrowIfNull(request);
        return McpPreviewRules.Id("create_ceph_crush_rule", datacenterId,
            [request.Name, request.Root, request.Domain, request.DeviceClass ?? CephCrushRuleRules.AnyClass, CephCrushRuleRules.Sentence(request, roots)], null, false);
    }

    /// <summary>Creation not launched yet: the rule in plain words, the command, then the identifier to give back.</summary>
    public static string CrushCreateAsk(string datacenterId, CephCrushRuleRequest request, IReadOnlyList<CephCrushRootDto> roots, bool stale) =>
        string.Format(C, stale ? Messages.Mcp_CephCrush_Stale : Messages.Mcp_CephCrush_CreatePreview, CrushCreatePreviewId(datacenterId, request, roots))
        + Environment.NewLine + CephCrushRuleRules.Sentence(request, roots) + Environment.NewLine + CephCrushRuleRules.Command(request);

    /// <summary>Preview identifier of "delete_ceph_crush_rule": the rule and its pools.</summary>
    public static string CrushDeletePreviewId(string datacenterId, CephCrushRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return McpPreviewRules.Id("delete_ceph_crush_rule", datacenterId, [rule.Name, CephCrushRuleRules.Describe(rule), .. rule.Pools], null, false);
    }

    /// <summary>Deletion not launched yet: the rule in plain words, then the identifier to give back.</summary>
    public static string CrushDeleteAsk(string datacenterId, CephCrushRuleDto rule, bool stale)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return string.Format(C, stale ? Messages.Mcp_CephCrush_Stale : Messages.Mcp_CephCrush_DeletePreview, CrushDeletePreviewId(datacenterId, rule))
               + Environment.NewLine + rule.Name + " : " + CephCrushRuleRules.Describe(rule);
    }
}
