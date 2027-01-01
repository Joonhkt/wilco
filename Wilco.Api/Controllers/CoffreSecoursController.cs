using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Vault recovery code (wilco health): infra admin only, never by an API key; creating and restoring require arming on
///     production, like "Change the core key" without passkey. The code is only returned when it is created.
/// </summary>
[ApiController]
[Route("api/coffre/secours")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageVaultRescue)]
[NotByToken]
// Infra admin through the base role only: no function grants it (no additional function check).
[AnyAuthenticated]
public sealed class CoffreSecoursController(ICoffreSecours secours, IArmingService arming, IDatacenterRepository datacenters, ICurrentUserAccessor users)
    : ControllerBase
{
    /// <summary>Code created or not, when and by whom, date of the copy; never the code.</summary>
    /// <response code="200">State.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CoffreSecoursEtatDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CoffreSecoursEtatDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<CoffreSecoursEtatDto>.Ok(await secours.EtatAsync(ct)));

    /// <summary>New recovery code (the old one no longer opens anything), returned this time only; audited without the code.</summary>
    /// <param name="giveUp">Context of the refusal shown to the person, when they accept to lose the previous copy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Code created.</response>
    /// <response code="409">The vault can no longer open the previous copy: a new code would erase what it alone holds.</response>
    /// <response code="423">Not armed on production.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<CoffreSecoursCreeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CoffreSecoursCreeDto>>> CreateAsync([FromQuery] string? giveUp, CancellationToken ct)
    {
        await RequireArmedAsync(ct);
        return Ok(ApiResponse<CoffreSecoursCreeDto>.Ok(await secours.CreerAsync(users.Current, ct, giveUp)));
    }

    /// <summary>Restore the vault with the code: missing secrets and audit chain key put back; a wrong code is counted, then blocked.</summary>
    /// <response code="200">Vault restored.</response>
    /// <response code="400">Wrong or malformed code.</response>
    /// <response code="423">Not armed, or blocked after too many wrong codes.</response>
    [HttpPost("restaurer")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<CoffreSecoursRestaureDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CoffreSecoursRestaureDto>>> RestoreAsync([FromBody] CoffreSecoursRestaurerRequest request, CancellationToken ct)
    {
        await RequireArmedAsync(ct);
        return Ok(ApiResponse<CoffreSecoursRestaureDto>.Ok(await secours.RestaurerAsync(users.Current, request.Code, ct)));
    }

    private async Task RequireArmedAsync(CancellationToken ct)
    {
        if (!await arming.IsArmedOnProductionAsync(datacenters, users.Current.ArmingId, ct))
            throw ApiException.Locked(Messages.Error_CoffreSecours_Unarmed, "coffre-secours");
    }
}
