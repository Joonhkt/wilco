using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Administration › wilco health page: read-only view of the parts, the flow and the alerts; infrastructure admins.</summary>
[ApiController]
[Route("api/etat-wilco")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadWilcoState)]
[Function(Capabilities.Datacenters)]
public sealed class EtatWilcoController(IEtatWilcoService state) : ControllerBase
{
    /// <summary>Core, database, portal, connectors, sessions: current measurements and alerts.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<EtatWilcoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EtatWilcoDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<EtatWilcoDto>.Ok(await state.GetAsync(ct)));
}
