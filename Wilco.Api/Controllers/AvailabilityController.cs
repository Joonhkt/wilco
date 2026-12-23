using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Availability (SLA): Reports › Availability and "Availability 30 d" tiles of the node, datacenter and PBS pages. Read-only.</summary>
[ApiController]
[Route("api/availability")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class AvailabilityController(IAvailabilityService availability) : ControllerBase
{
    /// <summary>
    ///     Availability over 30 days, 90 days and 12 months of the hosts and clusters of the datacenters that the caller reads in full, and of the
    ///     PBS if they read them, from the readings of the connection check (nothing is read at call time).
    /// </summary>
    /// <param name="id">A single datacenter or PBS (page tiles); without: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report; one line per subject already measured.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<AvailabilityReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AvailabilityReportDto>>> GetAsync([FromQuery] string? id, CancellationToken ct) =>
        Ok(ApiResponse<AvailabilityReportDto>.Ok(await availability.GetAsync(string.IsNullOrWhiteSpace(id) ? null : id, ct)));
}
