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
///     Arming request of a key on a production PBS server: the same as for a datacenter, read and decided
///     under the rights of the server's Arm button ("Operate PBS servers" on this server), never by a key.
/// </summary>
[ApiController]
[Route("api/pbs/{id}/arming-requests")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadPbs)]
[Function(Capabilities.Pbs, Check = FunctionCheck.Pbs)]
public sealed class PbsArmingRequestsController(ITokenArmingService requests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Request and its state: pending, granted (until when), rejected or expired.</summary>
    /// <response code="200">Request.</response>
    [HttpGet("{requestId:long}")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GetAsync(string id, long requestId, CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(await requests.GetAsync(id, requestId, users.Current, TokenArmingTarget.Pbs, ct)));

    /// <summary>Grants the request: this key, these actions, this server, for the duration of the grant.</summary>
    /// <response code="200">Request granted.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/grant")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GrantAsync(string id, long requestId, [FromQuery(Name = "lien")] string? link,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PasskeyResponseRequest? signature, CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(link is null
            ? await requests.DecideAsync(id, requestId, true, users.Current, TokenArmingTarget.Pbs, ct, signature)
            : await requests.DecideByLinkAsync(id, requestId, true, link, users.Current, TokenArmingTarget.Pbs, ct, signature)));

    /// <summary>Rejects the request: nothing is armed.</summary>
    /// <response code="200">Request rejected.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/refuse")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> RefuseAsync(string id, long requestId, [FromQuery(Name = "lien")] string? link,
        CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(link is null
            ? await requests.DecideAsync(id, requestId, false, users.Current, TokenArmingTarget.Pbs, ct)
            : await requests.DecideByLinkAsync(id, requestId, false, link, users.Current, TokenArmingTarget.Pbs, ct)));
}

/// <summary>
///     Arming request of a key on a client: that of the client's datacenter, read and decided under the rights of the
///     client's Arm button ("Operate the clients" on the whole client), never by a key.
/// </summary>
[ApiController]
[Route("api/clients/{code}/arming-requests")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseClients)]
[Function(Capabilities.ClientsView)]
public sealed class ClientArmingRequestsController(ITokenArmingService requests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Request and its state: pending, granted (until when), rejected or expired.</summary>
    /// <response code="200">Request.</response>
    [HttpGet("{requestId:long}")]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GetAsync(string code, long requestId, CancellationToken ct) =>
        Ok(ApiResponse<TokenArmingRequestDto>.Ok(await requests.GetAsync(await requests.ClientRequestDatacenterAsync(code, requestId, ct), requestId,
            users.Current, TokenArmingTarget.Client, ct)));

    /// <summary>Grants the request: this key, these actions, this client, for the duration of the grant.</summary>
    /// <response code="200">Request granted.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/grant")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> GrantAsync(string code, long requestId, [FromQuery(Name = "lien")] string? link,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PasskeyResponseRequest? signature, CancellationToken ct) =>
        DecideAsync(code, requestId, true, link, ct, signature);

    /// <summary>Rejects the request: nothing is armed.</summary>
    /// <response code="200">Request rejected.</response>
    /// <response code="409">Request already handled or expired.</response>
    [HttpPost("{requestId:long}/refuse")]
    [NotByToken]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ArmClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<TokenArmingRequestDto>), StatusCodes.Status200OK)]
    public Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> RefuseAsync(string code, long requestId, [FromQuery(Name = "lien")] string? link,
        CancellationToken ct) => DecideAsync(code, requestId, false, link, ct);

    private async Task<ActionResult<ApiResponse<TokenArmingRequestDto>>> DecideAsync(string code, long requestId, bool grant, string? link, CancellationToken ct,
        PasskeyResponseRequest? signature = null)
    {
        var datacenterId = await requests.ClientRequestDatacenterAsync(code, requestId, ct);
        return Ok(ApiResponse<TokenArmingRequestDto>.Ok(link is null
            ? await requests.DecideAsync(datacenterId, requestId, grant, users.Current, TokenArmingTarget.Client, ct, signature)
            : await requests.DecideByLinkAsync(datacenterId, requestId, grant, link, users.Current, TokenArmingTarget.Client, ct, signature)));
    }
}
