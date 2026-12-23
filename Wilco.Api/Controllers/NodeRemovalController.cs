using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Remove a node" page (Tools › Danger zone): nodes of the datacenter, removal plan computed for the chosen node, then a job that
///     does everything (VMs, HA, Ceph, config, shutdown, pvecm delnode, leftovers). Reserved to node maintenance, under the datacenter's arming, audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/node-removal")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.RemoveClusterNodes)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class NodeRemovalController(INodeRemovalService removal, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Nodes of the datacenter and, once a node is chosen, the removal plan (steps, quorum without it, refusals); nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Chosen node, optional.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Nodes and plan.</response>
    /// <response code="404">Unknown datacenter or node.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NodeRemovalPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeRemovalPageDto>>> GetAsync(string datacenterId, [FromQuery] string? node, CancellationToken ct) =>
        Ok(ApiResponse<NodeRemovalPageDto>.Ok(await removal.PageAsync(datacenterId, node, users.Current, ct)));

    /// <summary>
    ///     Removes the node from the cluster: name typed again, plan read again (only refusals: quorum lost without it, Ceph too small), then a
    ///     job that stops at the
    ///     first error. Writes armed, audited (success and failure), job in the task banner.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node to remove.</param>
    /// <param name="request">Node name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong name typed again.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Refusal (quorum, Ceph, SSH key) or operation in progress.</response>
    [HttpPost("{node}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RemoveAsync(string datacenterId, string node, [FromBody] NodeRemovalRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await removal.RemoveAsync(datacenterId, node, request, users.Current, ct)));
}
