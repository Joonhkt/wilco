using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Datacenter firewall (Firewall tab of the page): options, rules, IP sets and aliases of /cluster/firewall, groups
///     read-only. Each change goes through the arming veto, is audited, and is refused if it would cut wilco's access to the nodes
///     (interface 8006, SSH 22). All of them return the firewall read again.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/firewall")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class ClusterFirewallController(IClusterFirewallService firewall, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Options, rules in order, IP sets, aliases, groups, and wilco's access according to them.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.GetAsync(datacenterId, ct)));

    /// <summary>Enables or disables the firewall, sets the input and output policies.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Enabled, policies.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">The change would cut wilco's access.</response>
    [HttpPut("options")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> SetOptionsAsync(string datacenterId, [FromBody] FirewallOptionsRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SetOptionsAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Adds a rule (at the top, or at the MoveTo position).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Rule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddRuleAsync(string datacenterId, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddRuleAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Edits the rule at this position, and moves it if MoveTo is given.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pos">Position of the rule.</param>
    /// <param name="request">Rule, and the version read with the list (Digest).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    /// <response code="409">The list has changed since it was read.</response>
    [HttpPut("rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateRuleAsync(string datacenterId, int pos, [FromBody] FirewallRuleRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.UpdateRuleAsync(datacenterId, pos, request, users.Current, ct)));

    /// <summary>Deletes the rule at this position.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pos">Position of the rule.</param>
    /// <param name="digest">Version read with the list: refused if it has changed.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    /// <response code="409">The list has changed since it was read.</response>
    [HttpDelete("rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteRuleAsync(string datacenterId, int pos, [FromQuery] string? digest,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteRuleAsync(datacenterId, pos, digest, users.Current, ct)));

    /// <summary>Adds at the top the rule that opens Ceph from the cluster network (before an input DROP).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    /// <response code="409">No Ceph, unknown cluster network, or Ceph already open.</response>
    [HttpPost("ceph-rule")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddCephRuleAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddCephRuleAsync(datacenterId, users.Current, ct)));

    /// <summary>Adds at the top the missing wilco access rules (interface 8006, SSH 22).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    /// <response code="409">Unknown wilco address, or rules already there.</response>
    [HttpPost("access-rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddAccessRulesAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddAccessRulesAsync(datacenterId, users.Current, ct)));

    /// <summary>Creates an IP set (ipset).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, comment.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("ipsets")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddIpSetAsync(string datacenterId, [FromBody] FirewallIpSetRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddIpSetAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Deletes an IP set and its entries.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Name of the set.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("ipsets/{name}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteIpSetAsync(string datacenterId, string name, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteIpSetAsync(datacenterId, name, users.Current, ct)));

    /// <summary>Adds an address or a network to a set.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Name of the set.</param>
    /// <param name="request">Address, comment, excluded.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("ipsets/{name}/entries")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddIpSetEntryAsync(string datacenterId, string name, [FromBody] FirewallIpSetEntryRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddIpSetEntryAsync(datacenterId, name, request, users.Current, ct)));

    /// <summary>Removes an address from a set (address passed as a query parameter: it contains a "/").</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Name of the set.</param>
    /// <param name="cidr">Address or network.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("ipsets/{name}/entries")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteIpSetEntryAsync(string datacenterId, string name, [FromQuery] string cidr,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteIpSetEntryAsync(datacenterId, name, cidr, users.Current, ct)));

    /// <summary>Adds an alias.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, address, comment.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("aliases")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddAliasAsync(string datacenterId, [FromBody] FirewallAliasRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SaveAliasAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Edits the address or the comment of an alias.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Name of the alias.</param>
    /// <param name="request">Address, comment.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("aliases/{name}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateAliasAsync(string datacenterId, string name, [FromBody] FirewallAliasRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SaveAliasAsync(datacenterId, name, request, users.Current, ct)));

    /// <summary>Deletes an alias.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Name of the alias.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("aliases/{name}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteAliasAsync(string datacenterId, string name, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteAliasAsync(datacenterId, name, users.Current, ct)));

    /// <summary>Firewall of a node: options, rules, wilco's access and locked rules.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpGet("nodes/{node}")]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> GetNodeAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.GetNodeAsync(datacenterId, node, ct)));

    /// <summary>Firewall options of a node: enabled, nftables, log; refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("nodes/{node}/options")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> SetNodeOptionsAsync(string datacenterId, string node, [FromBody] NodeFirewallOptionsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SetNodeOptionsAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Adds a rule to the node (at the top, or at MoveTo); refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("nodes/{node}/rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddNodeRuleAsync(string datacenterId, string node, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddNodeRuleAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Edits a rule of the node (version read checked); refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("nodes/{node}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateNodeRuleAsync(string datacenterId, string node, int pos, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.UpdateNodeRuleAsync(datacenterId, node, pos, request, users.Current, ct)));

    /// <summary>Deletes a rule of the node; a rule that keeps wilco's access is refused.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("nodes/{node}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteNodeRuleAsync(string datacenterId, string node, int pos, [FromQuery] string? digest, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteNodeRuleAsync(datacenterId, node, pos, digest, users.Current, ct)));

    /// <summary>Adds at the top of the node the missing wilco access rules (8006, 22).</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("nodes/{node}/access-rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddNodeAccessRulesAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddNodeAccessRulesAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Last lines of a node's firewall log (read).</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpGet("nodes/{node}/log")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallLogLineDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallLogLineDto>>>> GetNodeLogAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallLogLineDto>>.Ok(await firewall.GetNodeLogAsync(datacenterId, node, ct)));

    /// <summary>Creates a security group.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("groups")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddGroupAsync(string datacenterId, [FromBody] FirewallGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SaveGroupAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Changes the comment of a security group (the name can no longer change).</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("groups/{group}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateGroupAsync(string datacenterId, string group, [FromBody] FirewallGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SaveGroupAsync(datacenterId, group, request, users.Current, ct)));

    /// <summary>Deletes a security group and its rules; refused as long as a rule cites it.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("groups/{group}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteGroupAsync(string datacenterId, string group, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteGroupAsync(datacenterId, group, users.Current, ct)));

    /// <summary>Adds a rule to a group (at the top, or at MoveTo); refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("groups/{group}/rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddGroupRuleAsync(string datacenterId, string group, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddGroupRuleAsync(datacenterId, group, request, users.Current, ct)));

    /// <summary>Edits a rule of a group; refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("groups/{group}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateGroupRuleAsync(string datacenterId, string group, int pos, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.UpdateGroupRuleAsync(datacenterId, group, pos, request, users.Current, ct)));

    /// <summary>Deletes a rule of a group; refused if wilco's access would be cut.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("groups/{group}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteGroupRuleAsync(string datacenterId, string group, int pos, [FromQuery] string? digest, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteGroupRuleAsync(datacenterId, group, pos, digest, users.Current, ct)));

    /// <summary>Where each security group is cited: datacenter rules, nodes, VMs (read).</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpGet("groups-usage")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>>> GetGroupUsageAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>.Ok(await firewall.GetGroupUsageAsync(datacenterId, ct)));

    /// <summary>Firewall of a VNet (SDN, PVE 8.3+): options and forward rules.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpGet("vnets/{vnet}")]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> GetVnetAsync(string datacenterId, string vnet, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.GetVnetAsync(datacenterId, vnet, ct)));

    /// <summary>Firewall options of a VNet: enabled, forward policy and log.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("vnets/{vnet}/options")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> SetVnetOptionsAsync(string datacenterId, string vnet, [FromBody] VnetFirewallOptionsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.SetVnetOptionsAsync(datacenterId, vnet, request, users.Current, ct)));

    /// <summary>Adds a forward rule to the VNet.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPost("vnets/{vnet}/rules")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> AddVnetRuleAsync(string datacenterId, string vnet, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.AddVnetRuleAsync(datacenterId, vnet, request, users.Current, ct)));

    /// <summary>Edits a forward rule of the VNet (version read checked).</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpPut("vnets/{vnet}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> UpdateVnetRuleAsync(string datacenterId, string vnet, int pos, [FromBody] FirewallRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.UpdateVnetRuleAsync(datacenterId, vnet, pos, request, users.Current, ct)));

    /// <summary>Deletes a forward rule of the VNet.</summary>
    /// <response code="200">Firewall read again.</response>
    [HttpDelete("vnets/{vnet}/rules/{pos:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ClusterFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterFirewallDto>>> DeleteVnetRuleAsync(string datacenterId, string vnet, int pos, [FromQuery] string? digest, CancellationToken ct) =>
        Ok(ApiResponse<ClusterFirewallDto>.Ok(await firewall.DeleteVnetRuleAsync(datacenterId, vnet, pos, digest, users.Current, ct)));
}
