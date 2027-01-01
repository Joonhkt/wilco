using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Arming requested by an API token, approved through a link: the agent asks (its owner must be able to arm this datacenter:
///     a grant never widens their rights) then reads the state of its request again; a person who
///     can arm the datacenter grants or rejects it from the request page (never through a token).
/// </summary>
[ApiController]
[Route("api/datacenters/{id}/arming-requests")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
public sealed class TokenArmingController(ITokenArmingService requests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Arming request of a production datacenter by the calling token: targeted actions and VMs, wanted duration. Notified with the link
    ///     to its page; pending until its deadline ("securite.jetons.armement-attente" setting).
    /// </summary>
    /// <response code="200">Request created, pending.</response>
    /// <response code="403">Call without an API token, or token owner without the right to arm this datacenter.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> CreateAsync(string id, [FromBody] TokenArmingRequestCreate request,
        CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(await requests.CreateAsync(id, request, users.Current, ct)));

    /// <summary>Request and its state: pending, granted (until when), rejected or expired.</summary>
    /// <response code="200">Request.</response>
    [HttpGet("{requestId:long}")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GetAsync(string id, long requestId, CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(await requests.GetAsync(id, requestId, users.Current, TokenArmingTarget.Datacenter, ct)));

    /// <summary>
    ///     Grants the request: this token, these actions, these VMs, for the duration of the grant. On a production armed by passkey, the first call
    ///     returns a challenge and grants nothing; the passkey of the person signs it in the second one.
    /// </summary>
    /// <response code="200">Request granted.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/grant")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GrantAsync(string id, long requestId, [FromQuery(Name = "lien")] string? link,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PasskeyResponseRequest? signature, CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(link is null
            ? await requests.DecideAsync(id, requestId, true, users.Current, TokenArmingTarget.Datacenter, ct, signature)
            : await requests.DecideByLinkAsync(id, requestId, true, link, users.Current, TokenArmingTarget.Datacenter, ct, signature)));

    /// <summary>Rejects the request.</summary>
    /// <response code="200">Request rejected.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/refuse")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmDatacenter)]
    [Function(Capabilities.Arming, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> RefuseAsync(string id, long requestId, [FromQuery(Name = "lien")] string? link,
        CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(link is null
            ? await requests.DecideAsync(id, requestId, false, users.Current, TokenArmingTarget.Datacenter, ct)
            : await requests.DecideByLinkAsync(id, requestId, false, link, users.Current, TokenArmingTarget.Datacenter, ct)));
}
