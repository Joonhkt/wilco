using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Controllers;

/// <summary>
///     Configuration of the interface: only the interface (technical token) reads it at startup then reads it again, and applies it without
///     restarting. No secret: address, trusted proxies, mode and names of the HTTPS certificate.
/// </summary>
[ApiController]
[Route("api/web-configuration")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class WebConfigurationController(ISettingsService settings, IPublicAddress address) : ControllerBase
{
    /// <summary>Configuration of the interface in force.</summary>
    /// <response code="200">Application address, proxies of the interface, HTTPS mode and names.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<WebConfigurationDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<WebConfigurationDto>> Get() => Ok(ApiResponse<WebConfigurationDto>.Ok(new WebConfigurationDto
    {
        PublicUrl = address.Url,
        TrustedProxies = settings.GetText(SecuritySettings.WebTrustedProxies),
        HttpsMode = settings.GetText(SecuritySettings.WebHttpsMode),
        CertificateNames = settings.GetText(SecuritySettings.WebCertificateNames)
    }));
}
