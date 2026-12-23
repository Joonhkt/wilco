using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Application packages (Settings › Clients): the list, adding by download address and SHA-256 checksum (archive
///     downloaded and sheet read by the Semaphore verification playbook), checking the checksum. Rights of the Settings function
///     (<see cref="UserRoles.ManageSettings" />), recorded, refusals included.
/// </summary>
[ApiController]
[Route("api/app-packages")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class AppPackagesController(IAppPackageService packages, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Registered packages, withdrawn ones included.</summary>
    /// <response code="200">The packages, by name.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AppPackageDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AppPackageDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AppPackageDto>>.Ok(await packages.GetAllAsync(ct)));

    /// <summary>Has Semaphore download the archive, compares the checksum, reads the sheet, registers the package.</summary>
    /// <param name="request">Download address and expected SHA-256 checksum.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Package registered.</response>
    /// <response code="400">Invalid address, checksum or sheet, different checksum, Semaphore not set up or failed download.</response>
    /// <response code="409">Package already registered at this address.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AppPackageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppPackageDto>>> AddAsync([FromBody] AppPackageRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AppPackageDto>.Ok(await packages.AddAsync(request, users.Current, ct)));

    /// <summary>Downloads again and compares the checksum: matching, the package is offered; different, it is withdrawn.</summary>
    /// <param name="id">Package.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Package read again (withdrawn or not).</response>
    /// <response code="400">Semaphore not set up or failed download.</response>
    /// <response code="404">Unknown package.</response>
    [HttpPost("{id:long}/verify")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AppPackageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AppPackageDto>>> VerifyAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<AppPackageDto>.Ok(await packages.VerifyAsync(id, users.Current, ct)));
}
