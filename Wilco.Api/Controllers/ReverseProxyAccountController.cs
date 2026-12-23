using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Install the write account" of a reverse proxy whose server is a VM of a managed datacenter: account, wilco's current key
///     and the helper's sudo rules installed as root through the QEMU agent, then SSH trial. Same right as changing the proxy's sites; arming of the
///     VM's datacenter, audit (4454 and the command).
/// </summary>
[ApiController]
[Route("api/reverse-proxies/{id}/write-account")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageReverseProxy)]
[Function(Capabilities.RightsManage, Check = FunctionCheck.Everything)]
public sealed class ReverseProxyAccountController(IReverseProxyAccountService accounts, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>The VM of the proxy server and the exact command, or the reason for the refusal; nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Ready, or the reason.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountProbeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountProbeDto>>> ProbeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountProbeDto>.Ok(await accounts.ProbeAsync(id, ct)));

    /// <summary>Runs the command that was read (refused if it has changed), then the SSH trial of the account.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Command read by the window.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Outcome (Error: the reason for a failure).</response>
    /// <response code="400">Not a VM, VM stopped, silent agent, Windows, command changed.</response>
    /// <response code="403">VM's datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountResultDto>>> InstallAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountResultDto>.Ok(await accounts.InstallAsync(id, request, users.Current, ct)));

    /// <summary>"Connect" in read and write: the command (reading then write account), or the reason; nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Ready, or the reason.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpGet("with-read")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountProbeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountProbeDto>>> ProbeReadWriteAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountProbeDto>.Ok(await accounts.ProbeAsync(id, ReverseProxyAccountStep.ReadWrite, ct)));

    /// <summary>"Connect" in read and write: runs the command that was read, then the trial of reading and writing (4456).</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Command read by the window.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Outcome (Error: the reason for a failure).</response>
    /// <response code="400">Not a VM, VM stopped, silent agent, Windows, command changed.</response>
    /// <response code="403">VM's datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost("with-read")]
    // Root in the VM through the agent: in addition, the right of Docker's root actions ("VM command") on the targeted VM, checked by the
    // service (FunctionGuard, scope included); an API key must carry the "commands" right.
    [NeedsCommandsGrant]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountResultDto>>> InstallReadWriteAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountResultDto>.Ok(await accounts.InstallAsync(id, ReverseProxyAccountStep.ReadWrite, request, users.Current, ct)));

    /// <summary>"Remove write access": the command (sudo rules and wilco's key removed, account kept), or the reason; nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Ready, or the reason.</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpGet("remove")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountProbeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountProbeDto>>> ProbeRemoveAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountProbeDto>.Ok(await accounts.ProbeAsync(id, ReverseProxyAccountStep.RemoveWrite, ct)));

    /// <summary>"Remove write access": runs the command that was read (4457).</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Command read by the window.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Outcome (Error: the reason for a failure).</response>
    /// <response code="400">Not a VM, VM stopped, silent agent, Windows, command changed.</response>
    /// <response code="403">VM's datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost("remove")]
    // Root in the VM through the agent: in addition, the right of Docker's root actions ("VM command") on the targeted VM, checked by the
    // service (FunctionGuard, scope included); an API key must carry the "commands" right.
    [NeedsCommandsGrant]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountResultDto>>> RemoveAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountResultDto>.Ok(await accounts.InstallAsync(id, ReverseProxyAccountStep.RemoveWrite, request, users.Current, ct)));
}
