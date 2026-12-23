using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Operator view" client page: big buttons (restarts at level 1, "Restart all / Stop everything / Start all" at level 2), lock of the
///     client during an operation, .rdp file of a VM. The service checks the function required on the whole client, the arming of its
///     datacenter and the absence of an ongoing operation (409 otherwise); any refusal is recorded.
/// </summary>
[ApiController]
[Route("api/clients/{code}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseClients)]
[Function(Capabilities.ClientsView)]
public sealed class ClientActionsController(IClientActionsService actions, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>
    ///     Big button of the page: "Restart the application", "Restart the VPN" ("Operate the clients"), "Restart all", "Stop everything",
    ///     "Force stop", "Start all" ("Update the clients"), on the whole client, datacenter armed. Audited, success and failure alike.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Big button.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Restart started (tracked Semaphore task) or sequence begun (client lock).</response>
    /// <response code="400">Template not found, page without a Semaphore environment.</response>
    /// <response code="403">Missing function, datacenter that does not host clients, or datacenter locked (DATACENTER_LOCKED).</response>
    /// <response code="409">Ongoing operation on the client, destroyed client, or no VM to handle.</response>
    [HttpPost("actions")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.RunClientActions)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ClientActionResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientActionResultDto>>> RunAsync(string code, [FromBody] ClientActionRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientActionResultDto>.Ok(await actions.RunAsync(code, request.Action, request.ConfirmCode, users.Current, Access, ct)));

    /// <summary>Ongoing operation on the client (banner of the page), read again as long as it lasts.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Lock (null: nothing in progress anymore).</response>
    /// <response code="404">Unknown client, or outside the caller's scope.</response>
    [HttpGet("lock")]
    [ProducesResponseType(typeof(ApiResponse<ClientLockStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientLockStateDto>>> GetLockAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientLockStateDto>.Ok(await actions.GetLockAsync(code, Access, ct)));

    /// <summary>.rdp file of a client's VM ("Guacamole"): address read by the QEMU agent, port and user from settings, never a password.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="vmId">VMID.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Name and content of the file.</response>
    /// <response code="403">"Guacamole" missing on this client or this VM, or VM of another client.</response>
    /// <response code="409">Unknown address (VM stopped, QEMU agent not answering).</response>
    [HttpGet("vms/{vmId:int}/rdp")]
    [Authorize(Roles = UserRoles.AccessClients)]
    [Function(Capabilities.ClientsAccess)]
    [ProducesResponseType(typeof(ApiResponse<ClientRdpFileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientRdpFileDto>>> GetRdpAsync(string code, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<ClientRdpFileDto>.Ok(await actions.GetRdpFileAsync(code, vmId, users.Current, Access, ct)));
}
