using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Controllers;

/// <summary>
///     Application address (Settings › Security): read, tested (does the address lead to this {app}?), changed armed and
///     audited (n° 94·75). The test challenge, the only anonymous endpoint, is in Program.cs (/api/public-address/probe/{nonce}).
/// </summary>
[ApiController]
[Route("api/public-address")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class PublicAddressController(
    IPublicAddressService service,
    IDatacenterRepository datacenters,
    IArmingService arming,
    IAuditService audit,
    ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Address in force, its source and the connections whose return address depends on it.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PublicAddressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PublicAddressDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<PublicAddressDto>.Ok(await service.GetAsync(ct)));

    /// <summary>Calls the address from the server ({adresse}/health/instance): reachable, and is it really this {app}? Nothing is changed.</summary>
    [HttpPost("test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PublicAddressTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PublicAddressTestDto>>> TestAsync([FromBody] PublicAddressRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PublicAddressTestDto>.Ok(await service.TestAsync(request.Url, ct)));

    /// <summary>Changes the address (empty: back to PUBLIC_URL): armed on production, audited on success and on refusal.</summary>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [NotByToken]
    [ProducesResponseType(typeof(ApiResponse<PublicAddressDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PublicAddressDto>>> SetAsync([FromBody] PublicAddressRequest request, CancellationToken ct)
    {
        var user = users.Current;
        if (!await arming.IsArmedOnProductionAsync(datacenters, user.ArmingId, ct))
        {
            await audit.LogAsync(user, AuditActions.PublicAddressChange, AuditEntityTypes.Setting, SecuritySettings.PublicAddress.Key,
                new AuditContext { EntityName = SecuritySettings.PublicAddress.Label, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_EntraAppUnarmed)) });
            throw ApiException.Locked(Messages.Error_PublicAddress_Unarmed, SecuritySettings.PublicAddress.Label);
        }

        return Ok(ApiResponse<PublicAddressDto>.Ok(await service.SetAsync(request.Url, user, ct)));
    }
}
