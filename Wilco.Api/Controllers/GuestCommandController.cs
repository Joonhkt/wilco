using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Free command in a VM or a container (MCP tool run_guest_command): Infra admin, "VM console" function on the
///     VM, token carrying the "commands" right ticked on purpose (neither "Write everything" nor "All my rights"), arming, audit.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/command")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.GuestCommand)]
[Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
public sealed class GuestCommandController(IGuestCommandService commands, ICurrentUserAccessor users, ISettingsService settings) : ControllerBase
{
    /// <summary>Limits read by the "Run a command" window (length, duration, output); the API applies them again at launch.</summary>
    /// <response code="200">Limits from the settings.</response>
    [HttpGet("limits")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<GuestCommandLimitsDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<GuestCommandLimitsDto>> Limits() =>
        Ok(ApiResponse<GuestCommandLimitsDto>.Ok(new GuestCommandLimitsDto
        {
            MaxCommandBytes = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxCommandBytes), 1, GuestCommandRules.MaxCommandBytes),
            MaxSeconds = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxSeconds), 1, GuestCommandRules.MaxSeconds),
            MaxOutputBytes = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes),
            ProductionPasskey = settings.GetBoolean(ZoneSettings.ProductionPasskey)
        }));

    /// <summary>Runs the command and returns its output (bounded, never filtered), exit code and duration.</summary>
    /// <response code="200">Output, exit code, duration.</response>
    /// <response code="400">Empty or too long command, stopped guest, QEMU agent absent, SSH key not installed.</response>
    /// <response code="403">Missing right (role, function, or token without the "commands" right).</response>
    /// <response code="409">Datacenter locked, or command not run (unreachable node, old script).</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<GuestCommandResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestCommandResultDto>>> RunAsync(string datacenterId, int vmId, [FromBody] GuestCommandRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<GuestCommandResultDto>.Ok(await commands.RunAsync(datacenterId, vmId, request, users.Current, ct)));
}
