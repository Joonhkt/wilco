using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Portal" block of a client's page: its local account in the client directory, member of the group
///     "client-&lt;nom&gt;" which alone opens this client in the portal. Writes to Microsoft Graph (not Proxmox: no veto), armed on
///     production like the other directory actions, audited (5166 · 5167); never by an API key.
/// </summary>
[ApiController]
[Route("api/clients/{code}/portal-account")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
[Function(Capabilities.RightsManage)]
public sealed class ClientPortalAccountController(
    IClientPortalAccounts accounts,
    IDatacenterRepository datacenters,
    IArmingService arming,
    ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Directory ready, signed-in operator, group and account of the client.</summary>
    /// <response code="200">Portal account.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ClientPortalAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientPortalAccountDto>>> GetAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientPortalAccountDto>.Ok(await accounts.GetAsync(code, ct)));

    /// <summary>Creates (or takes over) the account of this address in the client's group; another address replaces the old account.</summary>
    /// <response code="200">Account set up.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<ClientPortalAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientPortalAccountDto>>> SetAsync(string code, [FromBody] ClientPortalAccountRequest request, CancellationToken ct)
    {
        await RequireArmedAsync(ct);
        return Ok(ApiResponse<ClientPortalAccountDto>.Ok(await accounts.SetAsync(code, request, users.Current, ct)));
    }

    /// <summary>Removes the account: taken out of the group (deleted if it is in no other), group recreated empty, open sessions cut.</summary>
    /// <response code="200">Account removed.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<ClientPortalAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientPortalAccountDto>>> RemoveAsync(string code, CancellationToken ct)
    {
        await RequireArmedAsync(ct);
        return Ok(ApiResponse<ClientPortalAccountDto>.Ok(await accounts.RemoveAsync(code, users.Current, ct)));
    }

    /// <summary>Write to the client directory: armed on production, like the creation of the directory.</summary>
    private async Task RequireArmedAsync(CancellationToken ct)
    {
        if (!await arming.IsArmedOnProductionAsync(datacenters, users.Current.ArmingId, ct))
            throw ApiException.Locked(Messages.Error_PortailAnnuaire_Unarmed, "Annuaire des clients");
    }
}
