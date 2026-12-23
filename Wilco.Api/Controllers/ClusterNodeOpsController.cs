using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Actions on all nodes of a datacenter (datacenter page, Administration › All nodes): per-node preview (what will be done or
///     why the node is skipped), then one job, one node after the other. Start: arming required, refusal audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/all-nodes")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class ClusterNodeOpsController(IClusterNodeOpsService ops, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Renew certificates: ACME, self-signed (SSH key) or skipped, and each node's expiry.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">A single node (node page); empty: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    /// <response code="404">Node unknown in the datacenter.</response>
    [HttpGet("certificates")]
    [ProducesResponseType(typeof(ApiResponse<ClusterNodeOpsPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterNodeOpsPreviewDto>>> PreviewCertificatesAsync(string datacenterId, [FromQuery] string? node, CancellationToken ct) =>
        Ok(ApiResponse<ClusterNodeOpsPreviewDto>.Ok(await ops.PreviewCertificatesAsync(datacenterId, ct, node)));

    /// <summary>Starts certificate renewal on all nodes: one job, one node after the other, stopping at the first failure.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">A single node (node page); empty: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Nothing to renew, or already running.</response>
    [HttpPost("certificates")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.RenewCertificates)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartCertificatesAsync(string datacenterId, [FromQuery] string? node, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(node) && Entities.Validation.ProxmoxValidator.NodeName(node) is { } invalid)
            throw Exceptions.ApiException.Validation(invalid);
        return Ok(ApiResponse<JobDto>.Ok(await ops.StartCertificatesAsync(datacenterId, users.Current, ct, string.IsNullOrEmpty(node) ? null : node)));
    }

    /// <summary>SSH script and banner: what will be done on each node, or why it is skipped.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    [HttpGet("scripts")]
    [ProducesResponseType(typeof(ApiResponse<ClusterNodeOpsPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterNodeOpsPreviewDto>>> PreviewScriptsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterNodeOpsPreviewDto>.Ok(await ops.PreviewScriptsAsync(datacenterId, ct)));

    /// <summary>
    ///     Starts the SSH script update and the removal of the subscription banner ("SSH script" window: checked nodes and features; with no
    ///     body, all joined nodes, both features): one job, one node after the other.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Checked nodes and features (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No key, no joined node, or already running.</response>
    [HttpPost("scripts")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.UpdateNodeScripts)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartScriptsAsync(string datacenterId, [FromBody] NodeScriptsRequest? request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await ops.StartScriptsAsync(datacenterId, request, users.Current, ct)));
}
