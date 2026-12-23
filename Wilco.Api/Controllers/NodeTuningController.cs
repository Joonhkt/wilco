using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Optimizations of nodes and PBS through the maintenance SSH key (Tools › Optimizations): CPU governor per node, "no
///     subscription" banner. Reading on the already joined nodes; each setting under the datacenter's (or PBS's) arming, audited.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class NodeTuningController(INodeTuningService tuning, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Datacenter nodes: governor in place, offered and wanted ones, banner, script version.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Node optimizations.</response>
    [HttpGet("api/datacenters/{datacenterId}/node-tuning")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<NodeTuningListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTuningListDto>>> GetDatacenterAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NodeTuningListDto>.Ok(await tuning.GetAsync(EndpointKind.Pve, datacenterId, users.Current, ct)));

    /// <summary>Sets the CPU governor of a node (kept across reboots) and remembers it for that node; arming, audit.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Governor.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Node read again after the setting.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("api/datacenters/{datacenterId}/node-tuning/{node}/governor")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<NodeTuningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTuningDto>>> SetGovernorAsync(string datacenterId, string node, [FromBody] NodeGovernorRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeTuningDto>.Ok(await tuning.SetGovernorAsync(datacenterId, node, request.Governor, users.Current, request.FollowDefault, ct)));

    /// <summary>Removes the "no subscription" banner of a node (reapplied after each update); arming, audit.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Node read again after the removal.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("api/datacenters/{datacenterId}/node-tuning/{node}/subscription-nag")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<NodeTuningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTuningDto>>> RemoveNodeNagAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeTuningDto>.Ok(await tuning.RemoveNagAsync(EndpointKind.Pve, datacenterId, node, users.Current, ct)));

    /// <summary>PBS server: banner, script version (a single line).</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">PBS optimizations.</response>
    [HttpGet("api/pbs/{serverId}/node-tuning")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<NodeTuningListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTuningListDto>>> GetPbsAsync(string serverId, CancellationToken ct) =>
        Ok(ApiResponse<NodeTuningListDto>.Ok(await tuning.GetAsync(EndpointKind.Pbs, serverId, users.Current, ct)));

    /// <summary>Removes the "no subscription" banner of a PBS (reapplied after each update started by the application); arming, audit.</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">PBS read again after the removal.</response>
    /// <response code="403">PBS locked.</response>
    [HttpPost("api/pbs/{serverId}/node-tuning/subscription-nag")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<NodeTuningDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTuningDto>>> RemovePbsNagAsync(string serverId, CancellationToken ct) =>
        Ok(ApiResponse<NodeTuningDto>.Ok(await tuning.RemoveNagAsync(EndpointKind.Pbs, serverId, NodeSshRules.PbsNode, users.Current, ct)));
}
