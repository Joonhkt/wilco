using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Window of the live curves of the signed-in person, remembered from one page and one session to another.</summary>
[ApiController]
[Route("api/me/live-window")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class LiveWindowController(ILiveWindowService windows, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Caller's window: their choice, the one in Settings and the retained one (minutes).</summary>
    /// <response code="200">Window.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<MyLiveWindowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyLiveWindowDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyLiveWindowDto>.Ok(await windows.GetAsync(users.Current, ct)));

    /// <summary>Remembers the chosen window (5, 15 or 60 min); empty: the one in Settings.</summary>
    /// <response code="200">Window saved.</response>
    /// <response code="400">Unknown window.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyLiveWindowDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyLiveWindowDto>>> SetAsync([FromBody] MyLiveWindowRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyLiveWindowDto>.Ok(await windows.SetAsync(users.Current, request.Minutes, ct)));
}
