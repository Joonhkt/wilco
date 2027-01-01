using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Network of a node: bridges, bonds and VLANs written as pending, then applied with automatic rollback (timer
///     set on the node through the maintenance key before applying), "Keep" or "Revert now". The management chain is never
///     removed; one node at a time. Writes armed and audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/nodes/{node}/network-edit")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NodeNetworkEditController(INodeNetworkEditService network, ICurrentUserAccessor users, IAccessContext access, IAuditService audit)
    : ControllerBase
{
    /// <summary>"Apply" by a member node: only if all the node's VMs belong to the person, otherwise the whole datacenter.</summary>
    private Task<string?> MemberRefusalAsync(string datacenterId, string node, CancellationToken ct) =>
        network.MemberApplyRefusalAsync(datacenterId, node, access.Scope(Capabilities.NodesMaintenance), access.Scope(Capabilities.VmPower), ct);

    /// <summary>Interfaces, management chain, pending changes, automatic rollback in progress.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Network state.</response>
    [HttpGet]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> GetAsync(string datacenterId, string node, CancellationToken ct)
    {
        var state = await network.GetAsync(datacenterId, node, ct);
        // Reason shown under the greyed "Apply", before any other: other VMs are running on this node.
        return Ok(ApiResponse<NodeNetworkStateDto>.Ok(await MemberRefusalAsync(datacenterId, node, ct) is { } refusal
            ? state with { ApplyBlocked = refusal }
            : state));
    }

    /// <summary>Creates or changes a bridge, a bond or a VLAN, written as pending (nothing is applied).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Interface.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">New state.</response>
    /// <response code="409">Refused (reason given).</response>
    [HttpPost("interfaces")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> SaveAsync(string datacenterId, string node, NodeIfaceEditRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.SaveAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Removes an interface, as pending; never the management chain or an interface still in use.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="iface">Interface.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">New state.</response>
    /// <response code="409">Refused (reason given).</response>
    [HttpDelete("interfaces/{iface}")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> DeleteAsync(string datacenterId, string node, string iface, CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.DeleteAsync(datacenterId, node, iface, users.Current, ct)));

    /// <summary>Cancels the pending changes.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Pending changes shown (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">New state.</response>
    /// <response code="409">Changes other than those shown, or alignment or SDN job running.</response>
    [HttpPost("cancel")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> CancelAsync(string datacenterId, string node, [FromBody] NodeNetworkApplyShownRequest? request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.CancelAsync(datacenterId, node, users.Current, ct, request?.Shown)));

    /// <summary>Applies with automatic rollback (timer set on the node first); one node at a time.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Pending changes shown (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Applied, countdown in progress.</response>
    /// <response code="409">Refused, changes other than those shown, or failure (old configuration put back).</response>
    [HttpPost("apply")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> ApplyAsync(string datacenterId, string node, [FromBody] NodeNetworkApplyShownRequest? request,
        CancellationToken ct)
    {
        if (await MemberRefusalAsync(datacenterId, node, ct) is { } refusal)
        {
            await audit.LogAsync(users.Current, AuditActions.AccessDenied, AuditEntityTypes.Security, $"{Request.Method} {Request.Path}",
                new AuditContext { Success = false, Detail = "HTTP 403 — " + AuditDetail.Of(nameof(Messages.NodeNet_OtherGuests), node) });
            throw ApiException.Forbidden(refusal);
        }

        return Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.ApplyAsync(datacenterId, node, users.Current, ct, request?.Shown)));
    }

    /// <summary>Keeps the applied configuration (the application must still reach the node through the API and through the key).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Kept.</response>
    /// <response code="409">Node unreachable: the automatic rollback takes its course.</response>
    [HttpPost("keep")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> KeepAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.KeepAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Puts the old configuration back right away.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Reverted.</response>
    /// <response code="409">Key unreachable: the node's timer will do it.</response>
    [HttpPost("revert")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [Authorize(Roles = UserRoles.ChangeNodeNetwork)]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkStateDto>>> RevertAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkStateDto>.Ok(await network.RevertAsync(datacenterId, node, users.Current, ct)));
}
