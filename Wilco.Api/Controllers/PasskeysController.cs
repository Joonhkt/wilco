using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Passkeys: My account › Passkeys (add, name, remove, countersign) and arming of a production datacenter through a
///     signed scope. Never by an API token: a passkey proves a person is present.
/// </summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("standard")]
[Authorize]
public sealed class PasskeysController(IPasskeyService passkeys, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    [NotByToken]
    [AnyAuthenticated]
    [HttpGet("me/passkeys")]
    [ProducesResponseType(typeof(ApiResponse<PasskeysDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeysDto>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<PasskeysDto>.Ok(await passkeys.ListAsync(Viewer, ct)));

    [NotByToken]
    [AnyAuthenticated]
    [HttpPost("me/passkeys/challenge")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> RegisterChallengeAsync([FromBody] PasskeyNameRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await passkeys.RegisterChallengeAsync(users.Current, request, ct)));

    [NotByToken]
    [AnyAuthenticated]
    [HttpPost("me/passkeys")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyDto>>> RegisterAsync([FromBody] PasskeyResponseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyDto>.Ok(await passkeys.RegisterAsync(users.Current, request, ct)));

    [NotByToken]
    [AnyAuthenticated]
    [HttpPut("me/passkeys/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyDto>>> RenameAsync(string id, [FromBody] PasskeyNameRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyDto>.Ok(await passkeys.RenameAsync(users.Current, id, request, ct)));

    [NotByToken]
    [AnyAuthenticated]
    [HttpDelete("me/passkeys/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveAsync(string id, CancellationToken ct)
    {
        await passkeys.RemoveAsync(users.Current, id, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Removal by an admin of another person's passkey (key lost or stolen, person gone), even their last active one.</summary>
    [NotByToken]
    [AnyAuthenticated]
    [HttpDelete("passkeys/{owner}/{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveForAsync(string owner, string id, CancellationToken ct)
    {
        await passkeys.RemoveForAsync(users.Current, owner, id, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    [NotByToken]
    [AnyAuthenticated]
    [HttpPost("me/passkeys/{id}/countersign/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> CountersignChallengeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await passkeys.CountersignChallengeAsync(users.Current, id, ct)));

    [NotByToken]
    [AnyAuthenticated]
    [HttpPost("me/passkeys/countersign")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [ProducesResponseType(typeof(ApiResponse<PasskeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyDto>>> CountersignAsync([FromBody] PasskeyResponseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyDto>.Ok(await passkeys.CountersignAsync(users.Current, request, ct)));

    /// <summary>
    ///     Challenge of a job scope signed in advance (scheduling, scheduled maintenance): the passkey signs it in the window, the proof
    ///     is sent with the scheduling request; nothing is armed now.
    /// </summary>
    [NotByToken]
    [HttpPost("datacenters/{id}/arming/passkey/job-challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> JobChallengeAsync(string id, [FromBody] PasskeyJobChallengeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(request.Kind == PasskeyTokenScopes.Kind
            ? await passkeys.TokenChallengeAsync(users.Current, id, request.TokenScope, request.TokenDays, ct)
            : await passkeys.JobChallengeAsync(users.Current, id, request.Kind, request.Scope, null, ct)));

    [NotByToken]
    [HttpPost("datacenters/{id}/arming/passkey/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> ArmChallengeAsync(string id, [FromBody] PasskeyScopeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await passkeys.ArmChallengeAsync(users.Current, id, request, ct)));

    [NotByToken]
    [HttpPost("datacenters/{id}/arming/passkey")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> ArmAsync(string id, [FromBody] PasskeyResponseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await passkeys.ArmAsync(users.Current, id, request, ct)));

    /// <summary>Person read: in "view as", the viewed person (their passkeys, with their roles), like My account › SSH keys.</summary>
    private AppUser Viewer => access.Current is { ViewAs: true } seen ? users.Current with { Id = seen.PrincipalId } : users.Current;
}
