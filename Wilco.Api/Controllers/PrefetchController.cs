using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Prefetch;

namespace Wilco.Api.Controllers;

/// <summary>
///     Reading ahead of the next click (performance): the page says what it shows (visible or hovered VMs, datacenters, nodes), the API
///     reads their pages ahead, within the caller's scope. Returns no data and writes nothing; page left: the request
///     is cancelled, and so are the readings not yet started.
/// </summary>
[ApiController]
[Route("api/prefetch")]
[EnableRateLimiting("prefetch")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class PrefetchController(IPrefetchService prefetch) : ControllerBase
{
    /// <summary>Reads ahead the pages of the targets; returns the number of targets read.</summary>
    /// <response code="200">Number of targets read ahead.</response>
    [HttpPost]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> PostAsync([FromBody] PrefetchRequest request, CancellationToken ct) =>
        PrefetchRules.HasNullTarget(request) ? throw ApiException.Validation(Messages.Error_Prefetch_Target) : Ok(ApiResponse<int>.Ok(await prefetch.RunAsync(request, ct)));
}
