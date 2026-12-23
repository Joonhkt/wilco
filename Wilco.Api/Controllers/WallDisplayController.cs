using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     TV of a display link: only the interface calls (technical token "Wilco.Web"), on behalf of a TV without a sign-in that
///     presents its token in the <c>X-Wall-Token</c> header (never in the address). Read-only: the computed wall, nothing else.
/// </summary>
[ApiController]
[Route("api/wall-display")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
[EnableRateLimiting("wall-display")]
[Produces("application/json")]
public sealed class WallDisplayController(IWallLinkService links) : ControllerBase
{
    /// <summary>The wall of the presented token; 401 for an absent, unknown, revoked or expired token.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Wall ready to display.</response>
    /// <response code="401">Link not valid.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<WallViewDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<WallViewDto>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ApiResponse<WallViewDto>>> GetAsync(CancellationToken ct)
    {
        var view = await links.ViewAsync(Request.Headers[WallLinkRules.Header].ToString(), ct);
        Response.Headers.CacheControl = "no-store";
        return view is null
            ? Unauthorized(ApiResponse<WallViewDto>.Fail(new ErrorDetail { Code = ApiErrorCodes.Unauthorized, Message = Messages.Wall_Error_LinkInvalid }))
            : Ok(ApiResponse<WallViewDto>.Ok(view));
    }
}
