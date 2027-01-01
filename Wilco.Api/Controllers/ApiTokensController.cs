using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "My account": personal API tokens (API, Claude Code). Open to any signed-in person; a token acts with their rights. A
///     call authenticated by token does not manage tokens; in "view as", read-only.
/// </summary>
[ApiController]
[Route("api/me/tokens")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
[NotByToken(nameof(Messages.Error_ApiToken_ViaToken), WritesOnly = true)]
public sealed class ApiTokensController(IApiTokenService tokens, IAccessContext access, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>My tokens (never their secret), and the settings of the form.</summary>
    /// <response code="200">Tokens.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenListDto>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenListDto>.Ok(await tokens.ListAsync(Owner, Functions(access.Current), ct, access.Current?.Grants)));

    /// <summary>Creates a token: its secret is only returned here, once.</summary>
    /// <response code="200">Token created.</response>
    /// <response code="400">Name or lifetime out of bounds.</response>
    /// <response code="403">Tokens disabled, call by token, or temporary password.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenCreatedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenCreatedDto>>> CreateAsync([FromBody] ApiTokenCreateRequest request, CancellationToken ct)
    {
        var (current, inputs) = Creator();
        return Ok(ApiResponse<ApiTokenCreatedDto>.Ok(await tokens.CreateAsync(inputs, current.DisplayName, request, Functions(current), users.Current, ct)));
    }

    /// <summary>Renews one of my tokens: same name and same duration, new secret returned only once; the old one is revoked.</summary>
    /// <response code="200">Token renewed.</response>
    /// <response code="403">Tokens disabled, call by token, or temporary password.</response>
    /// <response code="404">Unknown or revoked token, or another person's.</response>
    [HttpPost("{id:long}/renew")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenCreatedDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenCreatedDto>>> RenewAsync(long id, CancellationToken ct)
    {
        var (current, inputs) = Creator();
        return Ok(ApiResponse<ApiTokenCreatedDto>.Ok(await tokens.RenewAsync(id, inputs, current.DisplayName, users.Current, ct)));
    }

    /// <summary>Changes the rights of one of my tokens (widening included), never beyond mine.</summary>
    /// <response code="200">Rights changed.</response>
    /// <response code="400">Unknown rights or beyond mine.</response>
    /// <response code="404">Unknown or revoked token, or another person's.</response>
    [HttpPut("{id:long}/scope")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenDto>>> UpdateScopeAsync(long id, [FromBody] ApiTokenScopeRequest request, CancellationToken ct)
    {
        var (current, _) = Creator();
        return Ok(ApiResponse<ApiTokenDto>.Ok(await tokens.UpdateScopeAsync(id, request.Scope, request.AllowedIps, Functions(current), users.Current, ct, request.Perimeter)));
    }

    /// <summary>Revokes one of my tokens: it is refused from the next call on.</summary>
    /// <response code="200">Token revoked.</response>
    /// <response code="404">Unknown token, or another person's.</response>
    [HttpDelete("{id:long}")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RevokeAsync(long id, CancellationToken ct)
    {
        await tokens.RevokeAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Owner read: in "view as", the person viewed.</summary>
    private AppUser Owner => access.Current is { ViewAs: true } seen ? users.Current with { Id = seen.PrincipalId } : users.Current;

    /// <summary>Who can receive a new token (creation, renewal): no call by token, no disabled account, no temporary password.</summary>
    private (EffectiveAccessDto Current, AccessInputs Inputs) Creator()
    {
        var current = access.Required();
        // Disabled account (session still open, before it is read again): no token, it would remain valid if the account came back.
        if (!current.Active)
            throw ApiException.Forbidden(Messages.Account_Error_Inactive);
        if (current.MustChangePassword)
            throw ApiException.Forbidden(Messages.Error_ApiToken_PasswordFirst);
        var inputs = WilcoClaimsTransformation.InputsOf(HttpContext)
                     ?? throw ApiException.Forbidden(Messages.Error_ApiToken_Unavailable);
        return (current, inputs);
    }

    /// <summary>Current functions of the person: the limit of a token's rights.</summary>
    private static IReadOnlySet<string> Functions(EffectiveAccessDto? current) =>
        current?.Grants.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal) ?? [];
}
