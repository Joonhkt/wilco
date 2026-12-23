using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Resource pools of a datacenter (Pools tab of the page): list, create, change, delete an empty pool (name typed again).
///     Writes under arming, audited (codes 2271, 2275, 2273; VMs added or removed: 1161 on each VM).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/pools")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class PoolsController(IPoolsService pools, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Pools of the datacenter with their VMs and storages, and the offered storages.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pools.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ResourcePoolsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ResourcePoolsDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ResourcePoolsDto>.Ok(await pools.GetAsync(datacenterId, ct)));

    /// <summary>Creates a pool: name, comment, VMs (moved from another pool), storages.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Pool.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pools read again.</response>
    /// <response code="400">Invalid input.</response>
    /// <response code="409">The name already exists.</response>
    [HttpPost]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageClusterOptions)]
    [ProducesResponseType(typeof(ApiResponse<ResourcePoolsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ResourcePoolsDto>>> CreateAsync(string datacenterId, [FromBody] PoolRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ResourcePoolsDto>.Ok(await pools.SaveAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Changes a pool: comment, VMs, storages (the name does not change).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Pool.</param>
    /// <param name="request">Wanted pool.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pools read again.</response>
    /// <response code="404">Not found.</response>
    [HttpPut("{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageClusterOptions)]
    [ProducesResponseType(typeof(ApiResponse<ResourcePoolsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ResourcePoolsDto>>> UpdateAsync(string datacenterId, string id, [FromBody] PoolRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ResourcePoolsDto>.Ok(await pools.SaveAsync(datacenterId, id, request, users.Current, ct)));

    /// <summary>Deletes an empty pool, its name typed again.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Pool.</param>
    /// <param name="confirm">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pools read again.</response>
    /// <response code="409">The pool still has members.</response>
    [HttpDelete("{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageClusterOptions)]
    [ProducesResponseType(typeof(ApiResponse<ResourcePoolsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ResourcePoolsDto>>> DeleteAsync(string datacenterId, string id, [FromQuery] string? confirm, CancellationToken ct) =>
        Ok(ApiResponse<ResourcePoolsDto>.Ok(await pools.DeleteAsync(datacenterId, id, confirm, users.Current, ct)));
}
