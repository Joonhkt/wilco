using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Proxmox identities" block of a datacenter page: state of the accounts (never a secret), on-demand pass, two-level
///     rollback and installation of the creation token. Reserved to the Infra admin; writes are armed and audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/identities")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageProxmoxIdentities)]
[Function(Capabilities.RightsManage, Check = FunctionCheck.Datacenter)]
public sealed class IdentitiesController(IProxmoxIdentityAdmin identities, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>State of the block: accounts, token expiries, doubtful groups, refused reading.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    /// <response code="404">Unknown datacenter.</response>
    [NotByToken]
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(datacenterId, users.Current, ct)));

    /// <summary>Runs a background pass again ("Run the pass again").</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Pass started.</response>
    [NotByToken]
    [HttpPost("run")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> RunAsync(string datacenterId, CancellationToken ct)
    {
        await identities.RunAsync(datacenterId, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(datacenterId, users.Current, ct)));
    }

    /// <summary>Stops the identities: "stop" keeps the accounts, "delete" removes accounts and tokens (datacenter name typed again).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Level and name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Name not typed again, or a step failed.</response>
    /// <response code="403">Not armed on this datacenter.</response>
    [NotByToken]
    [HttpPost("stop")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> StopAsync(string datacenterId, [FromBody] IdentityStopRequest request, CancellationToken ct)
    {
        await identities.StopAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(datacenterId, users.Current, ct)));
    }

    /// <summary>Installs the account creation token (connector of the stack only); Proxmox validates it before it is kept.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Token secret (never read back or logged).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Token refused by Proxmox, or datacenter served by a remote connector.</response>
    /// <response code="403">Not armed on this datacenter.</response>
    [NotByToken]
    [HttpPut("token")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IdentitiesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IdentitiesDto>>> SetTokenAsync(string datacenterId, [FromBody] IdentityTokenRequest request, CancellationToken ct)
    {
        await identities.SetTokenAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<IdentitiesDto>.Ok(await identities.GetAsync(datacenterId, users.Current, ct)));
    }
}
