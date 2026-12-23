using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "My account › My SSH keys": the person's public keys, ticked by default in New VM, Clone and Lab. Open to any
///     signed-in person; adding and removing are audited and closed to API/MCP keys (a key could slip in an SSH key that survives its revocation); in "view as", the keys of the viewed person, read-only.
/// </summary>
[ApiController]
[Route("api/me/ssh-keys")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class MySshKeysController(ILaboService labo, IAccessContext access, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>My SSH keys (public line, type, fingerprint, date added).</summary>
    /// <response code="200">Keys.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboSshKeyDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboSshKeyDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboSshKeyDto>>.Ok(await labo.ListKeysAsync(Owner, ct)));

    /// <summary>Adds one of my SSH keys.</summary>
    /// <response code="200">Key added.</response>
    /// <response code="400">Unreadable line, or RSA under 2 048 bits.</response>
    /// <response code="409">Key already saved.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoSshKey))]
    [ProducesResponseType(typeof(ApiResponse<LaboSshKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboSshKeyDto>>> AddAsync([FromBody] LaboSshKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboSshKeyDto>.Ok(await labo.AddKeyAsync(request, users.Current, ct)));

    /// <summary>Removes one of my SSH keys (VMs already created keep it).</summary>
    /// <response code="200">Key removed.</response>
    /// <response code="404">Key unknown, or belonging to another person.</response>
    [HttpDelete("{id:long}")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoSshKey))]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(long id, CancellationToken ct)
    {
        await labo.DeleteKeyAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Owner read: in "view as", the person viewed.</summary>
    private string Owner => access.Current is { ViewAs: true } seen ? seen.PrincipalId : users.Current.Id;
}
