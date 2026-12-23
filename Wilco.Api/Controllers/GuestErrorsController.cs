using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Last errors" from the log of a VM or a container (page › Summary): a fixed command chosen by the code according to
///     the system, but run inside the VM: same right as the command in the guest (Infra admin or "VM command" function on the
///     VM, token carrying the "commands" right), arming and audit of the command in the guest.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/errors")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.GuestCommand)]
[Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
public sealed class GuestErrorsController(IGuestCommandService commands, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Reads the last errors of the log (journalctl -p err on Linux, Get-WinEvent on Windows) and returns the bounded output.</summary>
    /// <response code="200">Output, exit code, duration.</response>
    /// <response code="403">Missing right (role, function, or token without the "commands" right).</response>
    /// <response code="400">Guest stopped, QEMU agent absent, SSH key not installed.</response>
    /// <response code="409">Datacenter locked, or command not run (unreachable node, old script).</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<GuestCommandResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestCommandResultDto>>> ReadAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestCommandResultDto>.Ok(await commands.ReadErrorsAsync(datacenterId, vmId, users.Current, ct)));
}
