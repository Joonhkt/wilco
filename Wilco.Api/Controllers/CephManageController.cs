using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Ceph page: "Log" block, "Edit the pool", "Destroy" a pool or a CephFS (name typed again;
///     destruction allowed in Ceph for the time of the action, then removed).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/ceph")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CephManageController(ICephManageService manage, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Ceph log, most recent first (read-only).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Lines read.</response>
    [HttpGet("log")]
    [ProducesResponseType(typeof(ApiResponse<CephLogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephLogDto>>> LogAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephLogDto>.Ok(await manage.LogAsync(datacenterId, ct)));

    /// <summary>"Edit the pool": copies, minimum, target ratio, autoscaler; one job.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Pool.</param>
    /// <param name="request">Wanted values.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    [HttpPut("pools/{pool}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> EditPoolAsync(string datacenterId, string pool, [FromBody] CephPoolEditRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await manage.EditPoolAsync(datacenterId, pool, request, users.Current, ct)));

    /// <summary>What destroying the pool would take with it, and what prevents it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Pool.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan.</response>
    [HttpGet("pools/{pool}/destroy")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephDestroyPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephDestroyPlanDto>>> PoolPlanAsync(string datacenterId, string pool, CancellationToken ct) =>
        Ok(ApiResponse<CephDestroyPlanDto>.Ok(await manage.DestroyPlanAsync(datacenterId, pool, false, ct)));

    /// <summary>"Destroy the pool": name typed again; one job.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Pool.</param>
    /// <param name="request">Name typed again, storages removed too.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    [HttpPost("pools/{pool}/destroy")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DestroyPoolAsync(string datacenterId, string pool, [FromBody] CephDestroyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await manage.DestroyAsync(datacenterId, pool, false, request, users.Current, ct)));

    /// <summary>What destroying the CephFS would take with it, and what prevents it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="fs">CephFS.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan.</response>
    [HttpGet("fs/{fs}/destroy")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephDestroyPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephDestroyPlanDto>>> FsPlanAsync(string datacenterId, string fs, CancellationToken ct) =>
        Ok(ApiResponse<CephDestroyPlanDto>.Ok(await manage.DestroyPlanAsync(datacenterId, fs, true, ct)));

    /// <summary>"Destroy the CephFS": name typed again; one job (metadata servers stopped, CephFS and its pools destroyed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="fs">CephFS.</param>
    /// <param name="request">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    [HttpPost("fs/{fs}/destroy")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DestroyFsAsync(string datacenterId, string fs, [FromBody] CephDestroyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await manage.DestroyAsync(datacenterId, fs, true, request, users.Current, ct)));
}
