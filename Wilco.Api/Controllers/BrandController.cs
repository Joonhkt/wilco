using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Settings › Brand: logo of the application (the name and the links are catalogue settings).</summary>
[ApiController]
[Route("api/marque")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class BrandController(IBrandService brand, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Replaces the logo: PNG or SVG without script, 1 MB at most.</summary>
    /// <response code="200">Logo saved, with its new marker.</response>
    /// <response code="400">File refused.</response>
    [HttpPut("logo")]
    [ProducesResponseType(typeof(ApiResponse<BrandDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BrandDto>>> SetLogoAsync([FromBody] BrandLogoRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new byte[Entities.Services.BrandRules.LogoMaxBytes + 3];
        if (!Convert.TryFromBase64String(request.ContentBase64.Trim(), buffer, out var written))
            throw ApiException.Validation(Messages.Brand_Logo_Refused);
        return Ok(ApiResponse<BrandDto>.Ok(await brand.SetLogoAsync(buffer[..written], users.Current, ct)));
    }

    /// <summary>Removes the logo: back to the default logo.</summary>
    /// <response code="200">Default logo.</response>
    [HttpDelete("logo")]
    [ProducesResponseType(typeof(ApiResponse<BrandDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BrandDto>>> RemoveLogoAsync(CancellationToken ct) =>
        Ok(ApiResponse<BrandDto>.Ok(await brand.RemoveLogoAsync(users.Current, ct)));
}

/// <summary>
///     First launch (empty database, local accounts): only the interface calls it, with its technical token, before any sign-in. The installation
///     code is read in the container logs; it is never sent back.
/// </summary>
[ApiController]
[Route("api/premier-lancement")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class FirstLaunchController(IFirstLaunchService firstLaunch) : ControllerBase
{
    /// <summary>Does the wizard need to be run (empty database)?</summary>
    /// <response code="200">True: the interface opens the wizard.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<bool>.Ok(await firstLaunch.IsPendingAsync(ct)));

    /// <summary>Values to offer first: those of the installation preset if there is one, otherwise the catalogue defaults.</summary>
    /// <response code="200">Name, language in service and themes offered.</response>
    /// <response code="409">First launch already done.</response>
    [HttpGet("valeurs")]
    [ProducesResponseType(typeof(ApiResponse<FirstLaunchDefaultsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirstLaunchDefaultsDto>>> DefaultsAsync(CancellationToken ct) =>
        Ok(ApiResponse<FirstLaunchDefaultsDto>.Ok(await firstLaunch.DefaultsAsync(ct)));

    /// <summary>Checks the typed installation code, without consuming it.</summary>
    /// <response code="200">Code accepted.</response>
    /// <response code="400">Wrong or expired code (a new one is then written to the logs).</response>
    /// <response code="409">First launch already done.</response>
    [HttpPost("code")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> VerifyAsync([FromBody] FirstLaunchCodeRequest request, [FromQuery] string? ip, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await firstLaunch.VerifyAsync(request.Code, Entities.Services.LocalLoginRules.Ip(ip), ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tries the provider or directory entered at the Sign-in step; the installation code is checked again, nothing is saved.</summary>
    /// <response code="200">Result of the test.</response>
    /// <response code="400">Code or input refused.</response>
    /// <response code="409">First launch already done.</response>
    [HttpPost("connexion/essai")]
    [ProducesResponseType(typeof(ApiResponse<SignInTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInTestResultDto>>> TestSignInAsync([FromBody] FirstLaunchSignInTestRequest request, [FromQuery] string? ip,
        CancellationToken ct) =>
        Ok(ApiResponse<SignInTestResultDto>.Ok(await firstLaunch.TestSignInAsync(request, Entities.Services.LocalLoginRules.Ip(ip), ct)));

    /// <summary>"Finish": local break-glass account (infra Admin), brand, theme, sign-in, address, HTTPS and connectors; code consumed.</summary>
    /// <response code="200">Database installed, with the account created.</response>
    /// <response code="400">Code or input refused.</response>
    /// <response code="409">First launch already done, or reserved identifier.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<FirstLaunchResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirstLaunchResultDto>>> CompleteAsync([FromBody] FirstLaunchRequest request, [FromQuery] string? ip,
        CancellationToken ct) =>
        Ok(ApiResponse<FirstLaunchResultDto>.Ok(await firstLaunch.CompleteAsync(request, Entities.Services.LocalLoginRules.Ip(ip), ct)));
}
