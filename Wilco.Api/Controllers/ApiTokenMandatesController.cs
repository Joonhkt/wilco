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
///     "My account › API/MCP keys › Mandates": what one of my keys can do on its own, on an object group,
///     for N days, without asking for approval again. Given with the code (by email and in the bell) by a signed-in person whose arming
///     covers the group: the person of the key, or whoever can decide on an arming request of the key (request page); never by a key.
/// </summary>
[ApiController]
[Route("api/me/tokens/{tokenId:long}/mandates")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
[NotByToken(nameof(Messages.Error_ApiToken_ViaToken), WritesOnly = true)]
public sealed class ApiTokenMandatesController(IApiTokenMandates mandates, IAccessContext access, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Mandates of the key and what "Give a mandate" offers (actions of the key, its groups, durations).</summary>
    /// <response code="200">Mandates.</response>
    /// <response code="404">Unknown key or another person's.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateListDto>>> ListAsync(long tokenId, CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateListDto>.Ok(await mandates.ListAsync(tokenId, Owner, ct)));

    /// <summary>Step 1 of "Give a mandate" checked: the code goes out by email and into my bell, never in the response.</summary>
    /// <response code="200">Code sent (none if no datacenter of the group asks for one).</response>
    /// <response code="400">Unknown action or one that opens root, unknown group, beyond the key or my rights, arming that does not cover the group.</response>
    /// <response code="403">Production armed by passkey: no mandate there.</response>
    [HttpPost("challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateChallengeDto>>> ChallengeAsync(long tokenId, [FromBody] ApiTokenMandateCreate request,
        CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateChallengeDto>.Ok(await mandates.ChallengeAsync(Giver(tokenId: tokenId), request, ct)));

    /// <summary>Gives the mandate with the copied code; a wrong code gives nothing (refusal audited).</summary>
    /// <response code="200">Mandate given.</response>
    /// <response code="400">Same refusals as step 1, or wrong, expired or missing code.</response>
    /// <response code="403">Code of another mandate.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateDto>>> CreateAsync(long tokenId, [FromBody] ApiTokenMandateCreate request, CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateDto>.Ok(await mandates.CreateAsync(Giver(tokenId: tokenId), request, ct)));

    /// <summary>Removes a mandate, immediately, without a code.</summary>
    /// <response code="200">Mandate removed.</response>
    /// <response code="404">Mandate unknown or already removed, or another person's key.</response>
    [HttpDelete("{id:long}")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> WithdrawAsync(long tokenId, long id, CancellationToken ct)
    {
        await mandates.WithdrawAsync(tokenId, id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>"Give a mandate" from an arming request of the key: what is offered, to whoever can decide on the request.</summary>
    /// <response code="200">Actions, groups and durations.</response>
    /// <response code="403">Person who cannot decide on the request, or call by a key.</response>
    [HttpGet("~/api/datacenters/{datacenterId}/arming-requests/{requestId:long}/mandate")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [NotByToken(nameof(Messages.Error_ApiToken_ViaToken))]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateListDto>>> RequestOptionsAsync(string datacenterId, long requestId, CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateListDto>.Ok(await mandates.RequestOptionsAsync(datacenterId, requestId, users.Current, ct)));

    /// <summary>Step 1 from the request: the code goes out by email and into my bell.</summary>
    /// <response code="200">Code sent (never in the response).</response>
    /// <response code="400">Beyond the key or my rights, arming that does not cover the group.</response>
    [HttpPost("~/api/datacenters/{datacenterId}/arming-requests/{requestId:long}/mandate/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [NotByToken(nameof(Messages.Error_ApiToken_ViaToken))]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateChallengeDto>>> RequestChallengeAsync(string datacenterId, long requestId,
        [FromBody] ApiTokenMandateCreate request, CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateChallengeDto>.Ok(await mandates.ChallengeAsync(Giver(datacenterId: datacenterId, requestId: requestId), request, ct)));

    /// <summary>Gives the mandate from the request, with the copied code.</summary>
    /// <response code="200">Mandate given.</response>
    /// <response code="400">Same refusals as step 1, or wrong, expired or missing code.</response>
    /// <response code="403">Code of another mandate.</response>
    [HttpPost("~/api/datacenters/{datacenterId}/arming-requests/{requestId:long}/mandate")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [NotByToken(nameof(Messages.Error_ApiToken_ViaToken))]
    [ProducesResponseType(typeof(ApiResponse<ApiTokenMandateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ApiTokenMandateDto>>> RequestCreateAsync(string datacenterId, long requestId, [FromBody] ApiTokenMandateCreate request,
        CancellationToken ct) =>
        Ok(ApiResponse<ApiTokenMandateDto>.Ok(await mandates.CreateAsync(Giver(datacenterId: datacenterId, requestId: requestId), request, ct)));

    /// <summary>The person who gives, with what was used to compute their rights (read again on each use of the mandate).</summary>
    private MandateGiver Giver(long? tokenId = null, string? datacenterId = null, long? requestId = null) =>
        new(users.Current, WilcoClaimsTransformation.InputsOf(HttpContext), tokenId, datacenterId, requestId);

    /// <summary>Owner read: in "view as", the person viewed.</summary>
    private AppUser Owner => access.Current is { ViewAs: true } seen ? users.Current with { Id = seen.PrincipalId } : users.Current;
}
