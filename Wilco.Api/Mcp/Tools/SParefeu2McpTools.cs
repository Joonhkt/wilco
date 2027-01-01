using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SParefeu1McpTools;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: firewall": rules of a security group, firewall of a VNet (armed as on screen,
///     same service and same automatic rollback), creation of a firewall profile, and accesses of the firewalls and UniFi controllers of the
///     Network report. These last two only write in wilco (nothing towards Proxmox, no arming on screen); the key or password of an access
///     is write-only, never returned or logged; a deletion requires the name retyped by the person.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SParefeu2McpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IClusterFirewallService firewall,
    IFirewallProfileService profiles,
    INetworkAccessService access,
    INetworkAccessStore accessStore,
    ILogger<SParefeu2McpTools> logger) : FirewallMcpBase(gate, inventory, firewall, logger)
{
    private const string VnetHelp = "VNet name (see get_sdn).";
    private const string GroupTyped = "The exact security group name, typed by the user to confirm (never filled in by you).";
    private const string VnetTyped = "The exact VNet name, typed by the user to confirm (never filled in by you).";
    private const string AccessTyped = "The exact name of the access, typed by the user to confirm (never filled in by you).";
    private const string Never = " Never logged, never returned.";
    private const string IdHelp = "Id, as in get_network_report.";
    private const string WilcoOnly = " Saved in the app only: nothing is sent to Proxmox nor to the device.";

    // ------------------------------------------------------------------ rules of a security group

    [McpServerTool(Name = "update_firewall_group_rule", Title = "Change a rule of a security group", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change or move (moveTo) the rule at pos of a security group." + Kept + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateGroupRuleAsync))]
    public Task<string> UpdateFirewallGroupRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(GroupHelp)] [Required] [MaxLength(64)] string group,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(DigestHelp)] [Required] [MaxLength(64)] string digest,
        [Description("in or out.")] [AllowedValues("in", "out")] string? type = null,
        [Description("ACCEPT, DROP or REJECT.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? action = null,
        [Description("Rule enabled.")] bool? enabled = null,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        FwUpdateRule(datacenter, null, group.Trim(), null, pos, current => InfraMcpRules.FirewallRuleEdit(current, type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo, digest),
            (id, r) => Firewall.UpdateGroupRuleAsync(id, group.Trim(), pos, r, Gate.User, ct), ct);

    [McpServerTool(Name = "delete_firewall_group_rule", Title = "Delete a rule of a security group", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the rule at pos of a security group. confirmName: the group name, typed by the user." + Cut + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteGroupRuleAsync))]
    public Task<string> DeleteFirewallGroupRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(GroupHelp)] [Required] [MaxLength(64)] string group,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(GroupTyped)] [Required] [MaxLength(64)] string confirmName,
        [Description(DigestHelp)] [Required] [MaxLength(64)] string digest,
        CancellationToken ct = default) =>
        FwDeleteRule(datacenter, null, group.Trim(), null, pos, confirmName, _ => group.Trim(),
            id => Firewall.DeleteGroupRuleAsync(id, group.Trim(), pos, digest, Gate.User, ct), ct);

    // ------------------------------------------------------------------ VNet

    [McpServerTool(Name = "set_firewall_vnet_options", Title = "Set the firewall options of a VNet", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall options of one SDN VNet (Proxmox 8.3 and later): on, forward policy, forward log; what is left out is kept." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.SetVnetOptionsAsync))]
    public Task<string> SetFirewallVnetOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description("Firewall on.")] bool? enabled = null,
        [Description("Forward policy.")] [AllowedValues("ACCEPT", "DROP")] string? policyForward = null,
        [Description(LogHelp)] [MaxLength(8)] string? logLevelForward = null, CancellationToken ct = default)
    {
        var name = vnet.Trim();
        var scope = InfraMcpRules.FirewallScope(vnet: name);
        return FwArmed(datacenter, TokenArmingRules.FirewallOptions, scope, async dc =>
        {
            var request = InfraMcpRules.VnetFirewallOptionsEdit(await Firewall.GetVnetAsync(dc.Id, name, ct), enabled, policyForward, logLevelForward);
            return new Step(InfraMcpRules.FirewallObject(scope, $"enable={(request.Enabled ? 1 : 0)}", $"policy_forward={request.PolicyForward}", $"log_forward={request.LogLevelForward}"),
                () => Firewall.SetVnetOptionsAsync(dc.Id, name, request, Gate.User, ct));
        }, ct);
    }

    [McpServerTool(Name = "add_firewall_vnet_rule", Title = "Add a forwarding rule to a VNet", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a forwarding rule to the firewall of one SDN VNet, at the top unless moveTo is given." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.AddVnetRuleAsync))]
    public Task<string> AddFirewallVnetRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description("forward, or group (action = group name).")] [AllowedValues("forward", "group")] string type = "forward",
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
        FwAddRule(datacenter, null, null, vnet.Trim(), Rule(type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo),
            (id, r) => Firewall.AddVnetRuleAsync(id, vnet.Trim(), r, Gate.User, ct), ct);

    [McpServerTool(Name = "update_firewall_vnet_rule", Title = "Change a forwarding rule of a VNet", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change the forwarding rule at this position of a VNet firewall; moveTo moves it." + Kept + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.UpdateVnetRuleAsync))]
    public Task<string> UpdateFirewallVnetRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(DigestHelp)] [Required] [MaxLength(64)] string digest,
        [Description("forward, or group (action = group name).")] [AllowedValues("forward", "group")] string? type = null,
        [Description(ActionHelp)] [MaxLength(64)] string? action = null,
        [Description("Rule enabled.")] bool? enabled = null,
        [Description(MacroHelp)] [MaxLength(64)] string? macro = null,
        [Description(SourceHelp)] [MaxLength(512)] string? source = null,
        [Description(DestHelp)] [MaxLength(512)] string? dest = null,
        [Description(ProtoHelp)] [MaxLength(16)] string? proto = null,
        [Description(DportHelp)] [MaxLength(128)] string? dport = null,
        [Description(IfaceHelp)] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description(MoveToHelp)] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        FwUpdateRule(datacenter, null, null, vnet.Trim(), pos, current => InfraMcpRules.FirewallRuleEdit(current, type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo, digest),
            (id, r) => Firewall.UpdateVnetRuleAsync(id, vnet.Trim(), pos, r, Gate.User, ct), ct);

    [McpServerTool(Name = "delete_firewall_vnet_rule", Title = "Delete a forwarding rule of a VNet", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the forwarding rule at this position of a VNet firewall. Ask the user to type the VNet name as confirmName." + Arming)]
    [McpMirror(typeof(ClusterFirewallController), nameof(ClusterFirewallController.DeleteVnetRuleAsync))]
    public Task<string> DeleteFirewallVnetRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VnetHelp)] [Required] [MaxLength(64)] string vnet,
        [Description(PosHelp)] [Range(0, 9999)] int pos,
        [Description(VnetTyped)] [Required] [MaxLength(64)] string confirmName,
        [Description(DigestHelp)] [Required] [MaxLength(64)] string digest,
        CancellationToken ct = default) =>
        FwDeleteRule(datacenter, null, null, vnet.Trim(), pos, confirmName, _ => vnet.Trim(),
            id => Firewall.DeleteVnetRuleAsync(id, vnet.Trim(), pos, digest, Gate.User, ct), ct);

    // ------------------------------------------------------------------ profil de pare-feu

    [McpServerTool(Name = "create_firewall_profile", Title = "Create a firewall profile", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a firewall profile (Tools > Firewall profiles). rules and variables: JSON arrays of objects with the fields of list_firewall_profile. " +
                 "Nothing is sent to Proxmox until it is applied.")]
    [McpMirror(typeof(FirewallProfilesController), nameof(FirewallProfilesController.CreateAsync))]
    public Task<string> CreateFirewallProfileAsync([Description("Profile name.")] [Required] [MaxLength(80)] string name,
        [Description("Description.")] [MaxLength(500)] string? description = null,
        [Description("Input policy set on the target; omit to leave it.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyIn = null,
        [Description("Output policy set on the target; omit to leave it.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyOut = null,
        [Description("Turn the target's firewall on when applied.")] bool enableFirewall = false,
        [Description("Rules as JSON: [{\"type\":\"in\",\"action\":\"ACCEPT\",\"proto\":\"tcp\",\"dport\":\"{ports}\",\"source\":\"...\",\"comment\":\"...\"}].")]
        [MaxLength(20000)] string? rules = null,
        [Description("Variables as JSON: [{\"name\":\"ports\",\"label\":\"...\",\"kind\":\"ports\",\"default\":\"443\",\"required\":true}].")]
        [MaxLength(10000)] string? variables = null, CancellationToken ct = default) =>
        WilcoWrite(async () =>
        {
            var parsedRules = InfraMcpRules.ProfileItems<FirewallProfileRuleDto>(rules);
            var parsedVariables = InfraMcpRules.ProfileItems<FirewallProfileVariableDto>(variables);
            if (parsedRules is null || parsedVariables is null)
                throw ApiException.Validation(Messages.Mcp_SParefeu_ProfileJson);
            var saved = await profiles.CreateAsync(new FirewallProfileRequest
            {
                Name = name.Trim(), Description = TextRules.NullIfBlank(description), PolicyIn = policyIn, PolicyOut = policyOut, EnableFirewall = enableFirewall,
                Rules = parsedRules, Variables = parsedVariables
            }, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_Profile, saved.Name), InfraMcpRules.Describe(saved, 20));
        }, ct);

    // ------------------------------------------------------------------ accesses of the firewalls and of UniFi (Network report)

    [McpServerTool(Name = "add_network_access_firewall", Title = "Add the access of a network firewall", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Save how the network report reads the tunnels of a firewall (pfSense, Stormshield, strongSwan) on its gateway; read only toward it." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.AddFirewallAsync))]
    public Task<string> AddNetworkAccessFirewallAsync([Description("Name.")] [Required] [MaxLength(80)] string name,
        [Description("Gateway IP of the network map it guards.")] [Required] [MaxLength(64)] string gatewayIp,
        [Description("Kind.")] [AllowedValues(nameof(FirewallKind.PfSense), nameof(FirewallKind.Stormshield), nameof(FirewallKind.StrongSwan))] string kind,
        [Description("Api or Ssh.")] [AllowedValues(nameof(FirewallAccessMode.Api), nameof(FirewallAccessMode.Ssh))] string mode,
        [Description("API URL (https://fw:443) or SSH host.")] [Required] [MaxLength(255)] string address,
        [Description("SSH port (default 22).")] [Range(1, 65535)] int? port = null,
        [Description("SSH or Stormshield account.")] [MaxLength(128)] string? username = null,
        [Description("API key (pfSense) or password (Stormshield)." + Never)] [MaxLength(512)] string? secret = null,
        [Description("Skip TLS certificate checks.")] bool skipTlsVerification = false, CancellationToken ct = default) =>
        WilcoWrite(async () =>
        {
            var saved = await access.SaveFirewallAsync(null, new NetworkFirewallRequest
            {
                Name = name.Trim(), GatewayIp = gatewayIp.Trim(), Kind = Enum.Parse<FirewallKind>(kind), Mode = Enum.Parse<FirewallAccessMode>(mode), Address = address.Trim(),
                Port = port, Username = TextRules.NullIfBlank(username), Secret = secret, SkipTlsVerification = skipTlsVerification
            }, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_NetworkFirewall, saved.Name), InfraMcpRules.Describe(saved, 20, true));
        }, ct);

    [McpServerTool(Name = "update_network_access_firewall", Title = "Change the access of a network firewall", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the access of a network firewall; what is left out is kept, the secret included (same address)." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.UpdateFirewallAsync))]
    public Task<string> UpdateNetworkAccessFirewallAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id,
        [Description("Name.")] [MaxLength(80)] string? name = null,
        [Description("Gateway IP.")] [MaxLength(64)] string? gatewayIp = null,
        [Description("Kind.")] [AllowedValues(nameof(FirewallKind.PfSense), nameof(FirewallKind.Stormshield), nameof(FirewallKind.StrongSwan))] string? kind = null,
        [Description("Api or Ssh.")] [AllowedValues(nameof(FirewallAccessMode.Api), nameof(FirewallAccessMode.Ssh))] string? mode = null,
        [Description("API URL or SSH host.")] [MaxLength(255)] string? address = null,
        [Description("SSH port.")] [Range(1, 65535)] int? port = null,
        [Description("Account; empty text removes it.")] [MaxLength(128)] string? username = null,
        [Description("New API key or password." + Never)] [MaxLength(512)] string? secret = null,
        [Description("Skip TLS certificate checks.")] bool? skipTlsVerification = null, CancellationToken ct = default) =>
        WilcoWrite(async () =>
        {
            var current = await FirewallAccessAsync(id, ct);
            var saved = await access.SaveFirewallAsync(current.Id,
                InfraMcpRules.NetworkFirewallEdit(current, name, gatewayIp, kind, mode, address, port, username, secret, skipTlsVerification), Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_NetworkFirewall, saved.Name), InfraMcpRules.Describe(saved, 20, true));
        }, ct);

    [McpServerTool(Name = "delete_network_access_firewall", Title = "Delete the access of a network firewall", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the access of a network firewall (its tunnels are no longer read). Ask the user to type its name as confirmName." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.DeleteFirewallAsync))]
    public Task<string> DeleteNetworkAccessFirewallAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id,
        [Description(AccessTyped)] [Required] [MaxLength(80)] string confirmName, CancellationToken ct = default)
    {
        var name = "";
        return WilcoWrite(async () =>
        {
            await access.DeleteFirewallAsync(id.Trim(), Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_NetworkFirewall, name));
        }, ct, async () => InfraMcpRules.ConfirmsObject(confirmName, name = (await FirewallAccessAsync(id, ct)).Name));
    }

    [McpServerTool(Name = "read_network_access_firewall", Title = "Read the tunnels of a network firewall now", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read the tunnels of a network firewall now (read only toward it) and keep the reading for the report; says whether it worked.")]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.ReadFirewallAsync))]
    public Task<string> ReadNetworkAccessFirewallAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        WilcoWrite(async () => InfraMcpRules.Describe(await access.ReadFirewallAsync(id.Trim(), ct), 20), ct);

    [McpServerTool(Name = "add_network_access_unifi", Title = "Add a UniFi controller", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Save a UniFi controller read by the network report (devices, clients, networks); read only toward it." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.AddUnifiAsync))]
    public Task<string> AddNetworkAccessUnifiAsync([Description("Name.")] [Required] [MaxLength(80)] string name,
        [Description("Controller URL (https://...).")] [Required] [MaxLength(255)] string url,
        [Description("Site (default: default).")] [MaxLength(64)] string? site = null,
        [Description("API key of the controller." + Never)] [MaxLength(512)] string? apiKey = null,
        [Description("Skip TLS certificate checks.")] bool skipTlsVerification = false, CancellationToken ct = default) =>
        WilcoWrite(async () =>
        {
            var saved = await access.SaveUnifiAsync(null, new NetworkUnifiRequest
            {
                Name = name.Trim(), Url = url.Trim(), Site = TextRules.NullIfBlank(site) ?? "default", ApiKey = apiKey, SkipTlsVerification = skipTlsVerification
            }, Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_Unifi, saved.Name), InfraMcpRules.Describe(saved, 20, true));
        }, ct);

    [McpServerTool(Name = "update_network_access_unifi", Title = "Change a UniFi controller", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a UniFi controller; what is left out is kept, the key included (same address)." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.UpdateUnifiAsync))]
    public Task<string> UpdateNetworkAccessUnifiAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id,
        [Description("Name.")] [MaxLength(80)] string? name = null,
        [Description("Controller URL.")] [MaxLength(255)] string? url = null,
        [Description("Site.")] [MaxLength(64)] string? site = null,
        [Description("New API key." + Never)] [MaxLength(512)] string? apiKey = null,
        [Description("Skip TLS certificate checks.")] bool? skipTlsVerification = null, CancellationToken ct = default) =>
        WilcoWrite(async () =>
        {
            var current = await UnifiAsync(id, ct);
            var saved = await access.SaveUnifiAsync(current.Id, InfraMcpRules.NetworkUnifiEdit(current, name, url, site, apiKey, skipTlsVerification), Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_Unifi, saved.Name), InfraMcpRules.Describe(saved, 20, true));
        }, ct);

    [McpServerTool(Name = "delete_network_access_unifi", Title = "Delete a UniFi controller", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a UniFi controller from the network report. Ask the user to type its name as confirmName." + WilcoOnly)]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.DeleteUnifiAsync))]
    public Task<string> DeleteNetworkAccessUnifiAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id,
        [Description(AccessTyped)] [Required] [MaxLength(80)] string confirmName, CancellationToken ct = default)
    {
        var name = "";
        return WilcoWrite(async () =>
        {
            await access.DeleteUnifiAsync(id.Trim(), Gate.User, ct);
            return InfraMcpRules.Done(F(Messages.Mcp_SParefeu_Unifi, name));
        }, ct, async () => InfraMcpRules.ConfirmsObject(confirmName, name = (await UnifiAsync(id, ct)).Name));
    }

    [McpServerTool(Name = "read_network_access_unifi", Title = "Read a UniFi controller now", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Read a UniFi controller now (read only toward it) and keep the reading for the report; says whether it worked.")]
    [McpMirror(typeof(NetworkAccessController), nameof(NetworkAccessController.ReadUnifiAsync))]
    public Task<string> ReadNetworkAccessUnifiAsync([Description(IdHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        WilcoWrite(async () => InfraMcpRules.Describe(await access.ReadUnifiAsync(id.Trim(), ct), 20), ct);

    // ------------------------------------------------------------------ commun

    private async Task<NetworkFirewallDto> FirewallAccessAsync(string id, CancellationToken ct) =>
        (await accessStore.GetFirewallsAsync(ct)).FirstOrDefault(f => string.Equals(f.Id, id.Trim(), StringComparison.Ordinal))
        ?? throw ApiException.NotFound(Messages.Error_Network_FirewallNotFound);

    private async Task<NetworkUnifiControllerDto> UnifiAsync(string id, CancellationToken ct) =>
        (await accessStore.GetUnifiAsync(ct)).FirstOrDefault(c => string.Equals(c.Id, id.Trim(), StringComparison.Ordinal))
        ?? throw ApiException.NotFound(Messages.Error_Network_UnifiNotFound);

    /// <summary>
    ///     Write in wilco only (no call to Proxmox, like the screen: no arming): checks of the mirrored action (roles, function,
    ///     key, rate limit: refusals audited), retyped name checked before any call, then the service; its refusal (right, unknown object) is traced.
    /// </summary>
    private Task<string> WilcoWrite(Func<Task<string>> act, CancellationToken ct, Func<Task<bool>>? confirmed = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            await Gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(""), tool, true, ct);
            try
            {
                if (confirmed is not null && !await confirmed())
                    throw await Gate.RefusedAsync(tool, StatusCodes.Status400BadRequest, Messages.Mcp_EcrInfra_NotConfirmed);
                return await act();
            }
            catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound)
            {
                throw await Gate.RefusedAsync(tool, ex.StatusCode, ex.Message);
            }
        });

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
