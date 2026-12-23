using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: firewall": options, rules, IP sets, aliases and access rules of the datacenter's
///     firewall, firewall of a node, security groups. Each tool takes over the checks of its API action
///     (<see cref="McpMirrorAttribute" />: "manage firewall" role, function on the whole datacenter), then the arming as on screen (scope,
///     object and value named in the request) and the same service, with its refusal to cut off wilco's access and its automatic rollback.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SParefeu1McpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IClusterFirewallService firewall,
    ILogger<SParefeu1McpTools> logger) : FirewallMcpBase(gate, inventory, firewall, logger)
{
    internal const string Dc = InfraMcpTools.DatacenterHelp;
    internal const string Arming = InfraMcpGestures.Arming;
    internal const string NodeHelp = "Node name (see list_nodes).";
    internal const string GroupHelp = "Security group name (see get_firewall).";
    internal const string PosHelp = "Rule position, as listed by the matching get_firewall tool.";
    internal const string DigestHelp = "Digest read with the rules: refused if they changed since. Optional.";
    internal const string TypeHelp = "in, out, group (action = group name) or forward (VNet).";
    internal const string ActionHelp = "ACCEPT, DROP, REJECT, or a security group name (type group).";
    internal const string MacroHelp = "Macro, e.g. SSH, HTTPS.";
    internal const string SourceHelp = "Source: IP, CIDR, alias or +ipset.";
    internal const string DestHelp = "Destination: IP, CIDR, alias or +ipset.";
    internal const string ProtoHelp = "Protocol: tcp, udp, icmp...";
    internal const string DportHelp = "Destination port(s), e.g. 22 or 8000:8100.";
    internal const string IfaceHelp = "Interface.";
    internal const string MoveToHelp = "Position to move the rule to (0: top).";
    internal const string Kept = " Omitted values kept, empty text removes.";
    internal const string LogHelp = "Log level: nolog, emerg, alert, crit, err, warning, notice, info, debug.";
    private const string DcTyped = "The exact datacenter name, typed by the user to confirm (never filled in by you).";
    private const string NodeTyped = "The exact node name, typed by the user to confirm (never filled in by you).";
    private const string ObjectTyped = "The exact name of what is deleted, typed by the user to confirm (never filled in by you).";
    internal const string Cut = " Refused if it cuts the app's access; undone if lost.";

    // ------------------------------------------------------------------ datacenter

    [McpServerTool(Name = "set_firewall_options", Title = "Set the datacenter firewall options", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Turn the datacenter firewall on or off, set its policies; omitted values are kept." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.SetOptionsAsync))]
    public Task<string> SetFirewallOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Firewall on.")] bool? enabled = null,
        [Description("Input policy.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyIn = null,
        [Description("Output policy.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyOut = null, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallOptions, "cluster", async dc =>
        {
            var request = InfraMcpRules.ClusterFirewallOptionsEdit(await Firewall.GetAsync(dc.Id, ct), enabled, policyIn, policyOut);
            return new Step(InfraMcpRules.FirewallObject("cluster", $"enable={(request.Enabled ? 1 : 0)}", $"policy_in={request.PolicyIn}", $"policy_out={request.PolicyOut}"),
                () => Firewall.SetOptionsAsync(dc.Id, request, Gate.User, ct));
        }, ct);

    [McpServerTool(Name = "add_firewall_rule", Title = "Add a datacenter firewall rule", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a rule to the datacenter firewall, at the top unless moveTo." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddRuleAsync))]
    public Task<string> AddFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(TypeHelp)] [AllowedValues("in", "out", "group")] string type = "in",
        [Description(ActionHelp)] [MaxLength(64)] string action = "ACCEPT",
        [Description("Rule enabled.")] bool enabled = true,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        FwAddRule(datacenter, null, null, null, Rule(type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo),
            (id, r) => Firewall.AddRuleAsync(id, r, Gate.User, ct), ct);

    [McpServerTool(Name = "update_firewall_rule", Title = "Change a datacenter firewall rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change or move (moveTo) the datacenter rule at pos." + Kept + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateRuleAsync))]
    public Task<string> UpdateFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(TypeHelp)] [AllowedValues("in", "out", "group")] string? type = null,
        [Description(ActionHelp)] [MaxLength(64)] string? action = null,
        [Description("Rule enabled.")] bool? enabled = null,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null,
        [Description(DigestHelp)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        FwUpdateRule(datacenter, null, null, null, pos, current => InfraMcpRules.FirewallRuleEdit(current, type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo, digest),
            (id, r) => Firewall.UpdateRuleAsync(id, pos, r, Gate.User, ct), ct);

    [McpServerTool(Name = "delete_firewall_rule", Title = "Delete a datacenter firewall rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the datacenter rule at pos. confirmName: the datacenter name, typed by the user." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteRuleAsync))]
    public Task<string> DeleteFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(DcTyped)] [Required] [MaxLength(128)] string confirmName,
        [Description(DigestHelp)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        FwDeleteRule(datacenter, null, null, null, pos, confirmName, dc => dc.Name, id => Firewall.DeleteRuleAsync(id, pos, TextRules.NullIfBlank(digest), Gate.User, ct), ct);

    [McpServerTool(Name = "add_firewall_ceph_rule", Title = "Open Ceph in the datacenter firewall", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Open Ceph from the cluster network (rule at the top). Refused without Ceph or a known network, or if already open." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddCephRuleAsync))]
    public Task<string> AddFirewallCephRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallAccessRules, "cluster", dc =>
            Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "ceph"), () => Firewall.AddCephRuleAsync(dc.Id, Gate.User, ct))), ct);

    [McpServerTool(Name = "add_firewall_access_rules", Title = "Add the app access rules to the datacenter firewall", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add at the top the missing rules keeping the app's access to the nodes (8006, 22)." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddAccessRulesAsync))]
    public Task<string> AddFirewallAccessRulesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallAccessRules, "cluster", dc =>
            Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "access"), () => Firewall.AddAccessRulesAsync(dc.Id, Gate.User, ct))), ct);

    [McpServerTool(Name = "add_firewall_ip_set", Title = "Create a firewall address list", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create an address list (ipset) in the datacenter firewall, then fill it with add_firewall_ip_set_entry." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddIpSetAsync))]
    public Task<string> AddFirewallIpSetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("List name (letters, digits, - and _).")] [Required] [MaxLength(64)] string name,
        [Description("Comment.")] [MaxLength(256)] string? comment = null, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectAdd, "cluster", dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "ipset", name),
            () => Firewall.AddIpSetAsync(dc.Id, new FirewallIpSetRequest { Name = name.Trim(), Comment = TextRules.NullIfBlank(comment) }, Gate.User, ct))), ct);

    [McpServerTool(Name = "delete_firewall_ip_set", Title = "Delete a firewall address list", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete an address list and its entries; refused while a rule cites it. Ask the user to type the list name as confirmName." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteIpSetAsync))]
    public Task<string> DeleteFirewallIpSetAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("List name.")] [Required] [MaxLength(64)] string name,
        [Description(ObjectTyped)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectDelete, "cluster", dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "ipset", name),
            () => Firewall.DeleteIpSetAsync(dc.Id, name.Trim(), Gate.User, ct))), ct, confirmName, _ => name.Trim());

    [McpServerTool(Name = "add_firewall_ip_set_entry", Title = "Add an address to a firewall list", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add an address or network to a datacenter firewall address list; noMatch excludes it from the list." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddIpSetEntryAsync))]
    public Task<string> AddFirewallIpSetEntryAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("List name.")] [Required] [MaxLength(64)] string name,
        [Description("Address or network (CIDR).")] [Required] [MaxLength(64)] string cidr,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description("Excluded from the list (nomatch).")] bool noMatch = false, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectAdd, "cluster", dc => Task.FromResult(new Step(
            InfraMcpRules.FirewallObject("cluster", "ipset", name, cidr, noMatch ? "nomatch" : null),
            () => Firewall.AddIpSetEntryAsync(dc.Id, name.Trim(), new FirewallIpSetEntryRequest { Cidr = cidr.Trim(), Comment = TextRules.NullIfBlank(comment), NoMatch = noMatch },
                Gate.User, ct))), ct);

    [McpServerTool(Name = "delete_firewall_ip_set_entry", Title = "Remove an address from a firewall list", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove an address from a datacenter firewall address list. Ask the user to type the address as confirmName." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteIpSetEntryAsync))]
    public Task<string> DeleteFirewallIpSetEntryAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("List name.")] [Required] [MaxLength(64)] string name,
        [Description("Address or network, as listed.")] [Required] [MaxLength(64)] string cidr,
        [Description(ObjectTyped)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectDelete, "cluster", dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "ipset", name, cidr),
            () => Firewall.DeleteIpSetEntryAsync(dc.Id, name.Trim(), cidr.Trim(), Gate.User, ct))), ct, confirmName, _ => cidr.Trim());

    [McpServerTool(Name = "add_firewall_alias", Title = "Add a firewall alias", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add an alias (a name for an address or network) to the datacenter firewall." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddAliasAsync))]
    public Task<string> AddFirewallAliasAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Alias name.")] [Required] [MaxLength(64)] string name,
        [Description("Address or network (CIDR).")] [Required] [MaxLength(64)] string cidr,
        [Description("Comment.")] [MaxLength(256)] string? comment = null, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectAdd, "cluster", dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "alias", name, "=", cidr),
            () => Firewall.SaveAliasAsync(dc.Id, null, new FirewallAliasRequest { Name = name.Trim(), Cidr = cidr.Trim(), Comment = TextRules.NullIfBlank(comment) },
                Gate.User, ct))), ct);

    [McpServerTool(Name = "update_firewall_alias", Title = "Change a firewall alias", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Change the address or comment of a datacenter firewall alias." + Kept + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateAliasAsync))]
    public Task<string> UpdateFirewallAliasAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Alias name.")] [Required] [MaxLength(64)] string name,
        [Description("New address or network (CIDR).")] [MaxLength(64)] string? cidr = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectEdit, "cluster", async dc =>
        {
            var alias = (await Firewall.GetAsync(dc.Id, ct)).Aliases.FirstOrDefault(a => string.Equals(a.Name, name.Trim(), StringComparison.Ordinal))
                        ?? throw Unknown("alias " + name.Trim());
            var request = new FirewallAliasRequest
            {
                Name = alias.Name, Cidr = TextRules.NullIfBlank(cidr) ?? alias.Cidr, Comment = comment is null ? alias.Comment : TextRules.NullIfBlank(comment)
            };
            return new Step(InfraMcpRules.FirewallObject("cluster", "alias", alias.Name, "=", request.Cidr),
                () => Firewall.SaveAliasAsync(dc.Id, alias.Name, request, Gate.User, ct));
        }, ct);

    [McpServerTool(Name = "delete_firewall_alias", Title = "Delete a firewall alias", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a datacenter firewall alias; refused while a rule, group or list cites it. Ask the user to type the alias name as confirmName." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteAliasAsync))]
    public Task<string> DeleteFirewallAliasAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Alias name.")] [Required] [MaxLength(64)] string name,
        [Description(ObjectTyped)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        FwArmed(datacenter, TokenArmingRules.FirewallObjectDelete, "cluster", dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject("cluster", "alias", name),
            () => Firewall.DeleteAliasAsync(dc.Id, name.Trim(), Gate.User, ct))), ct, confirmName, _ => name.Trim());

    // ------------------------------------------------------------------ node

    [McpServerTool(Name = "set_firewall_node_options", Title = "Set the firewall options of a node", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall options of one node: on, nftables, log levels; omitted values are kept." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.SetNodeOptionsAsync))]
    public Task<string> SetFirewallNodeOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description("Firewall on.")] bool? enabled = null,
        [Description("nftables instead of iptables.")] bool? nftables = null,
        [Description(LogHelp)] [MaxLength(8)] string? logLevelIn = null,
        [Description("Log level out (same values).")] [MaxLength(8)] string? logLevelOut = null, CancellationToken ct = default)
    {
        var name = node.Trim();
        var scope = InfraMcpRules.FirewallScope(name);
        return FwArmed(datacenter, TokenArmingRules.FirewallOptions, scope, async dc =>
        {
            var request = InfraMcpRules.NodeFirewallOptionsEdit(await Firewall.GetNodeAsync(dc.Id, name, ct), enabled, nftables, logLevelIn, logLevelOut);
            return new Step(InfraMcpRules.FirewallObject(scope, $"enable={(request.Enabled ? 1 : 0)}", $"nftables={(request.Nftables ? 1 : 0)}",
                $"log_in={request.LogLevelIn}", $"log_out={request.LogLevelOut}"), () => Firewall.SetNodeOptionsAsync(dc.Id, name, request, Gate.User, ct));
        }, ct);
    }

    [McpServerTool(Name = "add_firewall_node_rule", Title = "Add a firewall rule to a node", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a rule to one node's firewall, at the top unless moveTo." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddNodeRuleAsync))]
    public Task<string> AddFirewallNodeRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(TypeHelp)] [AllowedValues("in", "out", "group")] string type = "in",
        [Description(ActionHelp)] [MaxLength(64)] string action = "ACCEPT",
        [Description("Rule enabled.")] bool enabled = true,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        FwAddRule(datacenter, node.Trim(), null, null, Rule(type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo),
            (id, r) => Firewall.AddNodeRuleAsync(id, node.Trim(), r, Gate.User, ct), ct);

    [McpServerTool(Name = "update_firewall_node_rule", Title = "Change a firewall rule of a node", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change or move (moveTo) the rule at pos of a node firewall." + Kept + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateNodeRuleAsync))]
    public Task<string> UpdateFirewallNodeRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(TypeHelp)] [AllowedValues("in", "out", "group")] string? type = null,
        [Description(ActionHelp)] [MaxLength(64)] string? action = null,
        [Description("Rule enabled.")] bool? enabled = null,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null,
        [Description(DigestHelp)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        FwUpdateRule(datacenter, node.Trim(), null, null, pos, current => InfraMcpRules.FirewallRuleEdit(current, type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo, digest),
            (id, r) => Firewall.UpdateNodeRuleAsync(id, node.Trim(), pos, r, Gate.User, ct), ct);

    [McpServerTool(Name = "delete_firewall_node_rule", Title = "Delete a firewall rule of a node", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the rule at pos of a node firewall (rules keeping the app's access are locked). confirmName: the node name, typed by the user." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteNodeRuleAsync))]
    public Task<string> DeleteFirewallNodeRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(NodeTyped)] [Required] [MaxLength(64)] string confirmName,
        [Description(DigestHelp)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        FwDeleteRule(datacenter, node.Trim(), null, null, pos, confirmName, _ => node.Trim(), id => Firewall.DeleteNodeRuleAsync(id, node.Trim(), pos, TextRules.NullIfBlank(digest), Gate.User, ct), ct);

    [McpServerTool(Name = "add_firewall_node_access_rules", Title = "Add the app access rules to a node firewall", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add at the top of one node's firewall the missing rules that keep the app's access (8006, 22)." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddNodeAccessRulesAsync))]
    public Task<string> AddFirewallNodeAccessRulesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp)] [Required] [MaxLength(64)] string node, CancellationToken ct = default)
    {
        var scope = InfraMcpRules.FirewallScope(node);
        return FwArmed(datacenter, TokenArmingRules.FirewallAccessRules, scope, dc =>
            Task.FromResult(new Step(InfraMcpRules.FirewallObject(scope, "access"), () => Firewall.AddNodeAccessRulesAsync(dc.Id, node.Trim(), Gate.User, ct))), ct);
    }

    // ------------------------------------------------------------------ security groups

    [McpServerTool(Name = "add_firewall_group", Title = "Create a security group", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a security group in the datacenter firewall (its name cannot change later); add its rules with add_firewall_group_rule." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddGroupAsync))]
    public Task<string> AddFirewallGroupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Group name (letters, digits, - and _).")] [Required] [MaxLength(64)] string group,
        [Description("Comment.")] [MaxLength(256)] string? comment = null, CancellationToken ct = default)
    {
        var scope = InfraMcpRules.FirewallScope(group: group);
        return FwArmed(datacenter, TokenArmingRules.FirewallObjectAdd, scope, dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject(scope),
            () => Firewall.SaveGroupAsync(dc.Id, null, new FirewallGroupRequest { Name = group.Trim(), Comment = TextRules.NullIfBlank(comment) }, Gate.User, ct))), ct);
    }

    [McpServerTool(Name = "update_firewall_group", Title = "Change the comment of a security group", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the comment of a security group (its name stays); an empty text removes it." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateGroupAsync))]
    public Task<string> UpdateFirewallGroupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(GroupHelp)] [Required] [MaxLength(64)] string group,
        [Description("New comment.")] [Required(AllowEmptyStrings = true)] [MaxLength(256)] string comment, CancellationToken ct = default)
    {
        var scope = InfraMcpRules.FirewallScope(group: group);
        return FwArmed(datacenter, TokenArmingRules.FirewallObjectEdit, scope, dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject(scope, "comment", comment),
            () => Firewall.SaveGroupAsync(dc.Id, group.Trim(), new FirewallGroupRequest { Name = group.Trim(), Comment = TextRules.NullIfBlank(comment) }, Gate.User, ct))), ct);
    }

    [McpServerTool(Name = "delete_firewall_group", Title = "Delete a security group", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a security group and its rules; refused while cited. confirmName: the group name, typed by the user." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteGroupAsync))]
    public Task<string> DeleteFirewallGroupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(GroupHelp)] [Required] [MaxLength(64)] string group,
        [Description(ObjectTyped)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default)
    {
        var scope = InfraMcpRules.FirewallScope(group: group);
        return FwArmed(datacenter, TokenArmingRules.FirewallObjectDelete, scope, dc => Task.FromResult(new Step(InfraMcpRules.FirewallObject(scope),
            () => Firewall.DeleteGroupAsync(dc.Id, group.Trim(), Gate.User, ct))), ct, confirmName, _ => group.Trim());
    }

    [McpServerTool(Name = "add_firewall_group_rule", Title = "Add a rule to a security group", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a rule to a security group (applies wherever it is cited), at the top unless moveTo." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddGroupRuleAsync))]
    public Task<string> AddFirewallGroupRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(GroupHelp)] [Required] [MaxLength(64)] string group,
        [Description("in or out.")] [AllowedValues("in", "out")] string type = "in",
        [Description("ACCEPT, DROP or REJECT.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string action = "ACCEPT",
        [Description("Rule enabled.")] bool enabled = true,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        FwAddRule(datacenter, null, group.Trim(), null, Rule(type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo),
            (id, r) => Firewall.AddGroupRuleAsync(id, group.Trim(), r, Gate.User, ct), ct);
}
