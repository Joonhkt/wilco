using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Proxmox alerts" of a datacenter (Settings › Notifications): Proxmox's native alerts go through the host's relay
///     to the chosen address, instead of root@host. One sendmail target and one "all" rule from wilco; nothing else is changed.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/proxmox-alerts")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageClusterOptions)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class ProxmoxAlertsController(IProxmoxAlertsService alerts, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>State: active (and to which address) or not; the reason if the notifications are unreadable.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ProxmoxAlertsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ProxmoxAlertsDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ProxmoxAlertsDto>.Ok(await alerts.GetAsync(datacenterId, ct)));

    /// <summary>Enables: wilco's sendmail target and "all" rule set (armed, audited), then the test mail if requested.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Address, test mail.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again; a refused test is reported without cancelling the target.</response>
    /// <response code="400">Invalid address.</response>
    /// <response code="409">Production datacenter not armed.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ProxmoxAlertsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ProxmoxAlertsDto>>> EnableAsync(string datacenterId, [FromBody] ProxmoxAlertsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ProxmoxAlertsDto>.Ok(await alerts.EnableAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Disables: wilco's rule then target removed; alerts go to root@host again (armed, audited).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="409">Production datacenter not armed.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ProxmoxAlertsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ProxmoxAlertsDto>>> DisableAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ProxmoxAlertsDto>.Ok(await alerts.DisableAsync(datacenterId, users.Current, ct)));
}
