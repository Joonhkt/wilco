using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     "PBS identities" block of a PBS server page: state of the PBS accounts (never a secret), on-demand pass, two-level
///     rollback and installation of the creation token. Reserved to the Infra admin; writes are armed and audited.
/// </summary>
[ApiController]
[Route("api/pbs/{serverId}/identities")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageProxmoxIdentities)]
[Function(Capabilities.RightsManage, Check = FunctionCheck.Everything)]
public sealed class PbsIdentitiesController(IPbsIdentityAdmin identities, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>State of the block: PBS accounts, rights, token expiries, refused reading.</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    /// <response code="404">Unknown server.</response>
    [NotByToken]
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> GetAsync(string serverId, CancellationToken ct) =>
        Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(serverId, users.Current, ct)));

    /// <summary>Runs a background pass again ("Run the pass again").</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pass started.</response>
    [NotByToken]
    [HttpPost("run")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> RunAsync(string serverId, CancellationToken ct)
    {
        await identities.RunAsync(serverId, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(serverId, users.Current, ct)));
    }

    /// <summary>Stops the PBS identities: "stop" keeps the accounts, "delete" removes accounts and tokens (server name typed again).</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="request">Level and name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Name not typed again, or a step failed.</response>
    /// <response code="403">Not armed on this server.</response>
    [NotByToken]
    [HttpPost("stop")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> StopAsync(string serverId, [FromBody] IdentityStopRequest request, CancellationToken ct)
    {
        await identities.StopAsync(serverId, request, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(serverId, users.Current, ct)));
    }

    /// <summary>Installs the PBS account creation token (connector of the stack only); PBS validates it before it is kept.</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="request">Token secret (never read back or logged).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Token refused by PBS, or server served by a remote connector.</response>
    /// <response code="403">Not armed on this server.</response>
    [NotByToken]
    [HttpPut("token")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> SetTokenAsync(string serverId, [FromBody] IdentityTokenRequest request, CancellationToken ct)
    {
        await identities.SetTokenAsync(serverId, request, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(serverId, users.Current, ct)));
    }
}
