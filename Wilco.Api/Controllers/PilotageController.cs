using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Steering dashboard (management), read-only: lab usage per team, RAM consumed and remaining, history, costs,
///     purchase decision, return on investment. Open to the Management profile, which has no access to the inventory.
/// </summary>
[ApiController]
[Route("api/pilotage")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadPilotage)]
[Function(Capabilities.Pilotage)]
public sealed class PilotageController(IPilotageService pilotage) : ControllerBase
{
    /// <summary>
    ///     All the data of the steering widgets, with the computation assumptions (unit costs, minutes saved, hourly cost) set
    ///     in Settings. History: one snapshot per day, 90 days at most.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Steering.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PilotageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PilotageDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<PilotageDto>.Ok(await pilotage.GetAsync(ct)));
}
