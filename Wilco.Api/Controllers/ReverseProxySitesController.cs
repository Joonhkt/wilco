using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Sites of a reverse proxy written from wilco: what the window offers, the exact preview of the file, then the write (armed
///     on production, audited, rolled back if the proxy refuses). Administrators only; a site written by hand stays read-only.
/// </summary>
[ApiController]
[Route("api/reverse-proxies/{id}/sites")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageReverseProxy)]
[Function(Capabilities.RightsManage, Check = FunctionCheck.Everything)]
public sealed class ReverseProxySitesController(IReverseProxyWriteService sites, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Entry points, certificates and middlewares of the proxy, wilco's address; with <paramref name="site" />, the site as written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="site">Key of a wilco site ("Edit").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">What the window offers, or why the proxy cannot be changed.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpGet("options")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyEditOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyEditOptionsDto>>> OptionsAsync(string id, [FromQuery] string? site, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyEditOptionsDto>.Ok(await sites.OptionsAsync(id, site, users.Current, ct)));

    /// <summary>Preview of an addition, a change or a removal: the lines of the file that change, nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Input of the window.</param>
    /// <param name="pageHost">Host name of the requesting page (wilco's address as seen by the browser).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview and its identifier.</response>
    /// <response code="400">Input refused.</response>
    [HttpPost("preview")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxySitePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxySitePreviewDto>>> PreviewAsync(string id, ReverseProxySiteRequest request, [FromQuery] string? pageHost,
        CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxySitePreviewDto>.Ok(await sites.PreviewAsync(id, request, pageHost, users.Current, ct)));

    /// <summary>Preview of a group action on checked wilco sites: remove, or change their target; nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Checked sites, action, new target.</param>
    /// <param name="pageHost">Host name of the requesting page.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview (one file per site on Traefik) and its identifier.</response>
    /// <response code="403">A site written by hand among them.</response>
    [HttpPost("batch-preview")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxySitePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxySitePreviewDto>>> PreviewBatchAsync(string id, ReverseProxySiteBatchRequest request, [FromQuery] string? pageHost,
        CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxySitePreviewDto>.Ok(await sites.PreviewBatchAsync(id, request, pageHost, users.Current, ct)));

    /// <summary>Applies a preview: armed on production, audited; if refused by the proxy, the old file is put back.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Preview identifier, name typed for wilco's address.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Applied, or refused and undone.</response>
    /// <response code="403">Production not armed, or site written by hand.</response>
    [HttpPost("apply")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxySiteResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxySiteResultDto>>> ApplyAsync(string id, ReverseProxySiteApplyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxySiteResultDto>.Ok(await sites.ApplyAsync(id, request, users.Current, ct)));
}
