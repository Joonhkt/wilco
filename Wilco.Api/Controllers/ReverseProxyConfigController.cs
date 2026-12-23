using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Proxies of the Reverse proxy page, declared in Integrations: Traefik (API URL, optional account) or HAProxy (SSH host, read-only
///     account). The password of a Traefik API is kept encrypted and never comes out; "Try" reads without changing anything.
/// </summary>
[ApiController]
[Route("api/reverse-proxies")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class ReverseProxyConfigController(IReverseProxyService proxies, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Declared proxies, without reading (Integrations).</summary>
    /// <response code="200">Proxies, without their password.</response>
    [HttpGet("config")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ReverseProxyDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ReverseProxyDto>>>> GetConfigAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ReverseProxyDto>>.Ok(await proxies.GetAllAsync(ct)));

    /// <summary>Declares a proxy.</summary>
    /// <response code="200">Proxy saved (without its password).</response>
    /// <response code="400">Input refused.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyDto>>> AddAsync(ReverseProxyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyDto>.Ok(await proxies.SaveAsync(null, request, users.Current, ct)));

    /// <summary>Changes a proxy; empty password: the saved one is kept (same address, same account).</summary>
    /// <response code="200">Proxy saved.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyDto>>> UpdateAsync(string id, ReverseProxyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyDto>.Ok(await proxies.SaveAsync(id, request, users.Current, ct)));

    /// <summary>Removes a proxy (nothing is changed on it).</summary>
    /// <response code="200">Proxy removed.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await proxies.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Reads the proxy right away ("Try", read-only).</summary>
    /// <response code="200">Reading, or the reason for the failure.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpPost("{id}/read")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyReadingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyReadingDto>>> ReadAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyReadingDto>.Ok(await proxies.ReadNowAsync(id, ct)));
}
