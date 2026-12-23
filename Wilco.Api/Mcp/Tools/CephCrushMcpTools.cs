using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     CRUSH rules through MCP: the list (read), create and delete, with the checks of their API action
///     (<see cref="McpMirrorAttribute" />), the preview first (previewId, nothing is done before the person has seen it), then the arming
///     as on screen and the same service. Same refusals as the page (<see cref="CephCrushRuleRules" />).
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class CephCrushMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    ICephService ceph,
    ICephSetupService setup,
    ILogger<CephCrushMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Preview = "previewId of the preview just shown, once the user agreed.";
    private const string Job = " Returns the job; wait with wait_job.";

    [McpServerTool(Name = "list_ceph_crush_rules", Title = "List the CRUSH rules", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("CRUSH rules of a datacenter (Ceph page, CRUSH rules tab): roots with their levels and disk classes, then each rule in plain words, " +
                 "the pools that use it, and why it cannot be edited or deleted.")]
    [McpMirror(typeof(CephController), nameof(CephController.GetOverviewAsync))]
    public Task<string> ListCephCrushRulesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(ListCephCrushRulesAsync), datacenter, ct);
            return InfraMcpRules.CrushRules(await ceph.GetOverviewAsync(dc.Id, true, ct));
        });

    [McpServerTool(Name = "create_ceph_crush_rule", Title = "Create a CRUSH rule", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a replicated CRUSH rule: one copy per bucket of a level under a root. First call: preview and previewId." + Job + Arming)]
    [McpMirror(typeof(CephCrushRulesController), nameof(CephCrushRulesController.CreateAsync))]
    public Task<string> CreateCephCrushRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("New rule name.")] [Required] [MaxLength(64)] string name,
        [Description("Level that gets one copy per bucket (see list_ceph_crush_rules; default: host).")] [MaxLength(32)] string? level = null,
        [Description("Root of the CRUSH tree (default: default).")] [MaxLength(64)] string? root = null,
        [Description("Disk class (ssd, hdd…); omit for all disks.")] [MaxLength(16)] string? deviceClass = null,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CreateCephCrushRuleAsync), datacenter, ct);
            var request = new CephCrushRuleRequest
            {
                Name = name.Trim(), Root = Blank(root) ?? "default", Domain = Blank(level) ?? "host", DeviceClass = Blank(deviceClass)
            };
            var overview = await ceph.GetOverviewAsync(dc.Id, true, ct);
            if (CephCrushRuleRules.Errors(request, overview.CrushRules, overview.CrushRoots).First is { } refusal)
                throw await RefusedAsync(gate, GetType(), nameof(CreateCephCrushRuleAsync), refusal);
            if (!McpPreviewRules.Check(InfraMcpRules.CrushCreatePreviewId(dc.Id, request, overview.CrushRoots), previewId))
                return InfraMcpRules.CrushCreateAsk(dc.Id, request, overview.CrushRoots, !string.IsNullOrWhiteSpace(previewId));
            return await ArmedAsync(gate, inventory, GetType(), nameof(CreateCephCrushRuleAsync), dc, TokenArmingRules.CephCrushRuleCreate, request.Name,
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_CephCrush_Rule, request.Name), await setup.CreateCrushRuleAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_ceph_crush_rule", Title = "Delete a CRUSH rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a CRUSH rule no pool uses (never the default one). First call: preview and previewId." + Job + Arming)]
    [McpMirror(typeof(CephCrushRulesController), nameof(CephCrushRulesController.DeleteAsync))]
    public Task<string> DeleteCephCrushRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Rule name (see list_ceph_crush_rules).")] [Required] [MaxLength(64)] string name,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(DeleteCephCrushRuleAsync), datacenter, ct);
            var overview = await ceph.GetOverviewAsync(dc.Id, true, ct);
            var rule = overview.CrushRules.FirstOrDefault(r => r.Name == name.Trim());
            if ((rule is null ? F(Messages.CephCrush_Unknown, name.Trim()) : CephCrushRuleRules.DeleteBlock(rule)) is { } refusal)
                throw await RefusedAsync(gate, GetType(), nameof(DeleteCephCrushRuleAsync), refusal);
            if (!McpPreviewRules.Check(InfraMcpRules.CrushDeletePreviewId(dc.Id, rule!), previewId))
                return InfraMcpRules.CrushDeleteAsk(dc.Id, rule!, !string.IsNullOrWhiteSpace(previewId));
            return await ArmedAsync(gate, inventory, GetType(), nameof(DeleteCephCrushRuleAsync), dc, TokenArmingRules.CephCrushRuleDelete, rule!.Name,
                async () => InfraMcpRules.EcrJob(F(Messages.Mcp_CephCrush_Rule, rule.Name), await setup.DeleteCrushRuleAsync(dc.Id, rule.Name, gate.User, ct)), ct);
        });

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
