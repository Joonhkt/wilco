using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>HTTPS certificate served by the interface: only the interface (technical token) sends it, Health uses it.</summary>
[ApiController]
[Route("api/web-certificate")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class WebCertificateController(IWebCertificateStore store) : ControllerBase
{
    /// <summary>Keeps the state of the certificate the interface serves (startup, import, regeneration).</summary>
    /// <param name="request">Self-signed, subject, issuer, expiry, SHA-256 fingerprint.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Kept.</response>
    /// <response code="400">Unreadable state.</response>
    [HttpPut]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> PutAsync([FromBody] WebCertificateStateDto request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Fingerprint) || request.Fingerprint.Length > 200 || request.Subject.Length > 500 || request.Issuer.Length > 500)
            throw ApiException.Validation(Entities.Resources.Messages.Validation_WebCertificate);
        await store.SaveAsync(request, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Forgets the state of the certificate: the interface no longer serves HTTPS (TLS proxy in front).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Forgotten (or already absent).</response>
    [HttpDelete]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(CancellationToken ct)
    {
        await store.ClearAsync(ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
