using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>"Change the CPU" of several VMs (Tools › VMs in bulk): VMs and proposed types, preview, then one job.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/tools/cpu-bulk")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CpuBulkController(ICpuBulkService cpuBulk, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>QEMU VMs of the datacenter and CPU types accepted by all its nodes.</summary>
    /// <response code="200">VMs and types.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CpuBulkContextDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CpuBulkContextDto>>> ContextAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CpuBulkContextDto>.Ok(await cpuBulk.ContextAsync(datacenterId, ct)));

    /// <summary>VM-by-VM preview: current and new CPU, live, at restart or refused with its reason (nothing is written).</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("preview")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ApplyTools)]
    [Function(Capabilities.Tools, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CpuBulkPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CpuBulkPreviewDto>>> PreviewAsync(string datacenterId, [FromBody] CpuBulkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CpuBulkPreviewDto>.Ok(await cpuBulk.PreviewAsync(datacenterId, request, ct)));

    /// <summary>Starts the change (or "Reboot" of the pending VMs): one job, one audited step per VM.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    [HttpPost("apply")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ApplyTools)]
    [Function(Capabilities.Tools, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, [FromBody] CpuBulkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await cpuBulk.ApplyAsync(datacenterId, request, users.Current, ct)));
}
