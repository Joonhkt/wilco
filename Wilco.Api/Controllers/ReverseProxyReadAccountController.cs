using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Connect" a reverse proxy in read-only mode: HAProxy, reading account (created if missing) and wilco's key limited to reading
///     the file, installed as root through the QEMU agent of its VM, then reading trial; Traefik, nothing to install (its API). Same right as "Try"
///     (Integrations) for reading; launching also requires "VM command" on the VM (scope included), then arming of the VM's datacenter, audit (4455 and the command).
/// </summary>
[ApiController]
[Route("api/reverse-proxies/{id}/read-account")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class ReverseProxyReadAccountController(IReverseProxyAccountService accounts, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>The VM of the proxy server and the exact command, or the reason; nothing is written.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Ready, or the reason (Traefik: read through its API, nothing to install).</response>
    /// <response code="404">Unknown proxy.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountProbeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountProbeDto>>> ProbeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountProbeDto>.Ok(await accounts.ProbeAsync(id, ReverseProxyAccountStep.Read, ct)));

    /// <summary>Runs the command that was read (refused if it has changed), then the reading trial.</summary>
    /// <param name="id">Proxy.</param>
    /// <param name="request">Command read by the window.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Outcome (Error: the reason for a failure).</response>
    /// <response code="400">Not a VM, VM stopped, silent agent, Windows, Traefik, command changed.</response>
    /// <response code="403">VM's datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost]
    // Root in the VM through the agent: in addition, the right of Docker's root actions ("VM command") on the targeted VM, checked by the
    // service (FunctionGuard, scope included); an API key must carry the "commands" right.
    [NeedsCommandsGrant]
    [ProducesResponseType(typeof(ApiResponse<ReverseProxyAccountResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReverseProxyAccountResultDto>>> InstallAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ReverseProxyAccountResultDto>.Ok(await accounts.InstallAsync(id, ReverseProxyAccountStep.Read, request, users.Current, ct)));
}
