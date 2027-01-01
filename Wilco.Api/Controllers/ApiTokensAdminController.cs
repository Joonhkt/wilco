using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Permissions page, "Tokens" tab: active API tokens of all people, and revocation of one of them (audited). Reserved for
///     "manage rights"; never by a token.
/// </summary>
[ApiController]
[Route("api/admin/tokens")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
[Function(Capabilities.RightsManage)]
[NotByToken(nameof(Messages.Error_ApiToken_ViaToken), WritesOnly = true)]
public sealed class ApiTokensAdminController(IApiTokenService tokens, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Active tokens of all people (never their secret).</summary>
    /// <response code="200">Tokens.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ApiTokenAdminDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ApiTokenAdminDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ApiTokenAdminDto>>.Ok(await tokens.ListAllAsync(ct)));

    /// <summary>Changes the rights of a person's token, never beyond the person's own; its object groups can only be narrowed.</summary>
    /// <response code="200">Rights changed.</response>
    /// <response code="400">Unknown rights or beyond those of the person, or object groups that widen the key.</response>
    /// <response code="404">Unknown or revoked token.</response>
    [HttpPut("{id:long}/scope")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenDto>>> UpdateScopeAsync(long id, [FromBody] ApiTokenScopeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenDto>.Ok(await tokens.UpdateAnyScopeAsync(id, request.Scope, users.Current, ct, request.Perimeter)));

    /// <summary>Revokes a person's token: it is refused from the next call on.</summary>
    /// <response code="200">Token revoked.</response>
    /// <response code="404">Unknown or already revoked token.</response>
    [HttpDelete("{id:long}")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RevokeAsync(long id, CancellationToken ct)
    {
        await tokens.RevokeAnyAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
