using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Reverse proxy page: the sites of each proxy (name → IP:port), read by wilco on Traefik (API) and HAProxy (SSH, wilco's key),
///     read-only. Proxies are declared in Integrations (<see cref="ReverseProxyConfigController" />).
/// </summary>
[ApiController]
[Route("api/reverse-proxies")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class ReverseProxiesController(IReverseProxyService proxies) : ControllerBase
{
    /// <summary>Each proxy and its sites (last recent reading, otherwise read again right away); wilco's public key.</summary>
    /// <param name="refresh">Read all proxies again without waiting.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proxies read, or the reason for a failure for each one.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyPageDto>>> GetAsync([FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyPageDto>.Ok(await proxies.GetPageAsync(refresh, ct)));
}
