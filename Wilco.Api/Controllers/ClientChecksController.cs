using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Client management (beta): checks of a client read in the background (VPN, services, certificate, firewall rules, configuration,
///     version, backups, disks, network, contacts and maintenance window) and "Check" (Semaphore templates of the VPN and the rules).
///     The client must be seen in full: otherwise it is unknown (404).
/// </summary>
[ApiController]
[Route("api/clients/{code}/checks")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseClients)]
[Function(Capabilities.ClientsView)]
public sealed class ClientChecksController(IClientChecksService checks, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>Checks of the client, as read in the background (never a call to the connectors here); not yet read: "Pending", read again later.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Checks.</response>
    /// <response code="404">Unknown client, or not seen in full by the caller.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ClientChecksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientChecksDto>>> GetAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientChecksDto>.Ok(await checks.GetAsync(code, Access, ct)));

    /// <summary>
    ///     Starts the check ("Operate the clients" on the whole client, datacenter armed): Semaphore templates of the VPN and the firewall
    ///     rules with the client's environment (all, or one of the two), then reads the client again. Audited, success and failure alike.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">What needs to be checked.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Check started; checks read again (VPN and rules "running" until the tasks end).</response>
    /// <response code="400">Semaphore without a project, page without a Semaphore environment, template not found.</response>
    /// <response code="403">Missing function, datacenter that does not host clients, or datacenter locked (DATACENTER_LOCKED).</response>
    /// <response code="409">Destroyed client.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperateClients)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ClientChecksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientChecksDto>>> CheckAsync(string code, [FromBody] ClientCheckRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientChecksDto>.Ok(await checks.CheckAsync(code, request.Scope, users.Current, Access, ct)));
}
