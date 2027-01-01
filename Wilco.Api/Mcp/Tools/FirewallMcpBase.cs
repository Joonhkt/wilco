using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     Common steps of the firewall actions: checks of the mirrored action (rights, function on the whole datacenter,
///     key limit, rate limit, refusals audited), retyped name checked before any call, current state re-read (omitted values kept, rule named in
///     the request; unknown: refusal traced), arming as on screen (scope, object and value named), then the screen's service: its refusal to
///     cut off wilco's access and its automatic firewall rollback (timer on the nodes, access rechecked, old firewall restored) also
///     protect each tool.
/// </summary>
internal abstract class FirewallMcpBase(InfraMcpGate gate, IInventoryService inventory, IClusterFirewallService firewall, ILogger logger)
{
    /// <summary>What a tool is going to do: the object named in the arming request and the call to the service.</summary>
    protected sealed record Step(string Name, Func<Task<ClusterFirewallDto>> Act);

    protected InfraMcpGate Gate => gate;
    protected IClusterFirewallService Firewall => firewall;
    protected ILogger Logger => logger;

    /// <summary>Armed action on the firewall of this scope: checks, retyped name, plan (state re-read), arming, service.</summary>
    protected Task<string> FwArmed(string datacenter, string gesture, string scope, Func<DatacenterDto, Task<Step>> plan, CancellationToken ct,
        string? confirmName = null, Func<DatacenterDto, string>? expected = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var tools = GetType();
            var dc = await CheckedAsync(gate, tools, method, datacenter, ct);
            if (expected is not null && !InfraMcpRules.ConfirmsObject(confirmName, expected(dc)))
                throw await RefusedAsync(gate, tools, method, Messages.Mcp_EcrInfra_NotConfirmed);
            Step step;
            try
            {
                step = await plan(dc);
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await gate.RefusedAsync(McpMirrors.ToolName(tools, method), ex.StatusCode, ex.Message);
            }

            return await ArmedAsync(gate, inventory, tools, method, dc, gesture, step.Name, async () =>
                InfraMcpRules.FirewallSaved(string.Format(CultureInfo.CurrentCulture, Messages.Mcp_SParefeu_Firewall, dc.Name, scope), await step.Act()), ct);
        });

    /// <summary>Add a rule: the wanted rule named in the request (scope, direction, action, ports, move).</summary>
    protected Task<string> FwAddRule(string datacenter, string? node, string? group, string? vnet, FirewallRuleRequest rule,
        Func<string, FirewallRuleRequest, Task<ClusterFirewallDto>> act, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var scope = InfraMcpRules.FirewallScope(node, group, vnet);
        return FwArmed(datacenter, TokenArmingRules.FirewallRuleAdd, scope, dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject(scope, InfraMcpRules.FirewallRuleText(rule)),
            () => act(dc.Id, rule))), ct, method: method);
    }

    /// <summary>Modify a rule: re-read at its position (missing: refusal traced), omitted values kept, the rule replaced and the wanted one named in the request.</summary>
    protected Task<string> FwUpdateRule(string datacenter, string? node, string? group, string? vnet, int pos, Func<FirewallRuleDto, FirewallRuleRequest> edit,
        Func<string, FirewallRuleRequest, Task<ClusterFirewallDto>> act, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var scope = InfraMcpRules.FirewallScope(node, group, vnet);
        return FwArmed(datacenter, TokenArmingRules.FirewallRuleEdit, scope, async dc =>
        {
            var current = await RuleAtAsync(dc.Id, node, group, vnet, pos, ct);
            var request = edit(current);
            // Both rules: another one that took this position since is not the one a person agreed to replace.
            return new Step(InfraMcpRules.FirewallObject(scope, $"#{pos}", ClusterFirewallRules.Describe(current), "⇒", InfraMcpRules.FirewallRuleText(request, pos)),
                () => act(dc.Id, request));
        }, ct, method: method);
    }

    /// <summary>Delete a rule: retyped name checked first, then the re-read rule named in the request (missing: refusal traced).</summary>
    protected Task<string> FwDeleteRule(string datacenter, string? node, string? group, string? vnet, int pos, string confirmName, Func<DatacenterDto, string> expected,
        Func<string, Task<ClusterFirewallDto>> act, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var scope = InfraMcpRules.FirewallScope(node, group, vnet);
        return FwArmed(datacenter, TokenArmingRules.FirewallRuleDelete, scope, async dc =>
        {
            var rule = await RuleAtAsync(dc.Id, node, group, vnet, pos, ct);
            return new Step(InfraMcpRules.FirewallObject(scope, $"#{pos}", ClusterFirewallRules.Describe(rule)), () => act(dc.Id));
        }, ct, confirmName, expected, method);
    }

    /// <summary>Rule at this position of the scope (datacenter, node, group, VNet); missing or unknown group: 404 (refusal traced).</summary>
    private async Task<FirewallRuleDto> RuleAtAsync(string datacenterId, string? node, string? group, string? vnet, int pos, CancellationToken ct)
    {
        var read = node is not null ? await firewall.GetNodeAsync(datacenterId, node, ct)
            : vnet is not null ? await firewall.GetVnetAsync(datacenterId, vnet, ct)
            : await firewall.GetAsync(datacenterId, ct);
        var rules = group is null ? read.Rules : Group(read, group).Rules;
        return rules.FirstOrDefault(r => r.Pos == pos)
               ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Mcp_SParefeu_RuleUnknown, pos, InfraMcpRules.FirewallScope(node, group, vnet)));
    }

    /// <summary>Security group of the datacenter; unknown: 404 (refusal traced).</summary>
    private static FirewallGroupDto Group(ClusterFirewallDto read, string group) =>
        read.Groups.FirstOrDefault(g => string.Equals(g.Name, group, StringComparison.Ordinal))
        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Mcp_SParefeu_Unknown, InfraMcpRules.FirewallScope(group: group)));

    /// <summary>Unknown object (alias, access): 404, refusal traced by the tool.</summary>
    protected static ApiException Unknown(string what) => ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Mcp_SParefeu_Unknown, what));

    /// <summary>Rule entered by a tool ("add"): like the window, empty fields removed.</summary>
    protected static FirewallRuleRequest Rule(string type, string action, bool enabled, string? macro, string? source, string? dest, string? proto, string? dport,
        string? iface, string? comment, int? moveTo) => new()
    {
        Type = type, Action = action.Trim(), Enabled = enabled, Macro = TextRules.NullIfBlank(macro), Source = TextRules.NullIfBlank(source),
        Dest = TextRules.NullIfBlank(dest), Proto = TextRules.NullIfBlank(proto), Dport = TextRules.NullIfBlank(dport), Iface = TextRules.NullIfBlank(iface),
        Comment = TextRules.NullIfBlank(comment), MoveTo = moveTo
    };
}
