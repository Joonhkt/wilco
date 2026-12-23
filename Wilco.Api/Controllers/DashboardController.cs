using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Overview: totals, nodes and VMs of one or all datacenters.</summary>
[ApiController]
[Route("api/dashboard")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class DashboardController(IInventoryService inventory) : ControllerBase
{
    /// <summary>
    ///     Dashboard of the caller's scope (whole datacenters, or VMs of a pool / of a VM without nodes or storages). An unreachable
    ///     datacenter appears in error without making the others fail.
    /// </summary>
    /// <param name="datacenterId">Restrict to one datacenter (otherwise all).</param>
    /// <param name="refresh">Read Proxmox again instead of serving the last reading.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Dashboard.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<DashboardDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DashboardDto>>> GetAsync([FromQuery] string? datacenterId, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<DashboardDto>.Ok(await inventory.GetDashboardAsync(datacenterId, refresh, ct)));
}
