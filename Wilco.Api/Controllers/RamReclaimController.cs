using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>"Free host RAM" (Tools › VMs in bulk): read-only analysis, summary of a node, launch, tracking.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/tools/ram-reclaim")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class RamReclaimController(IRamReclaimService ram, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Analysis per node and per VM (whole datacenter, or one node): nothing is written, without arming.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">A single node; without: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="fresh">True: the up-to-date analysis (joins the re-read in progress); false: the last kept one, <c>refreshing</c> if it
    /// is being read again in the background.</param>
    /// <response code="200">Analysis.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<RamReclaimAnalysisDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RamReclaimAnalysisDto>>> AnalyseAsync(string datacenterId, [FromQuery] string? node, CancellationToken ct,
        [FromQuery] bool fresh = false) =>
        Ok(ApiResponse<RamReclaimAnalysisDto>.Ok(await ram.AnalyseAsync(datacenterId, string.IsNullOrWhiteSpace(node) ? null : node, fresh, ct)));

    /// <summary>Reclaimable amount of a node for its RAM tile, and "Free" above the configured threshold.</summary>
    /// <response code="200">Summary.</response>
    [HttpGet("nodes/{node}")]
    [ProducesResponseType(typeof(ApiResponse<RamReclaimNodeSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RamReclaimNodeSummaryDto>>> NodeSummaryAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<RamReclaimNodeSummaryDto>.Ok(await ram.NodeSummaryAsync(datacenterId, node, ct)));

    /// <summary>Starts freeing the checked VMs: one job, one audited step per VM, balloon always given back.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("apply")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ApplyTools)]
    [Function(Capabilities.Tools, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, [FromBody] RamReclaimRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await ram.ApplyAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Tracking of a launch: VM by VM (step, planned, reclaimed), then nodes before and after.</summary>
    /// <response code="200">Tracking.</response>
    /// <response code="404">Unknown launch.</response>
    [HttpGet("runs/{jobId}")]
    [ProducesResponseType(typeof(ApiResponse<RamReclaimProgressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RamReclaimProgressDto>>> ProgressAsync(string datacenterId, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<RamReclaimProgressDto>.Ok(await ram.ProgressAsync(datacenterId, jobId, ct)));
}
