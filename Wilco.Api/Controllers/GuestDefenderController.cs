using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Windows Defender of a Windows VM (page › Actions › Windows Defender) through the SSH key and the QEMU agent: the state (reading,
///     without arming) and turning real-time protection off or back on (armed, audited, same rights as the package update).
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class GuestDefenderController(IGuestDefenderService defender, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>State of real-time protection, or why it is unknown.</summary>
    /// <response code="200">State read.</response>
    [HttpGet("api/datacenters/{datacenterId}/guests/{vmId:int}/defender")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<GuestDefenderDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestDefenderDto>>> GetAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestDefenderDto>.Ok(await defender.GetAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>Disables or re-enables real-time protection.</summary>
    /// <response code="200">Wanted state reached.</response>
    [HttpPost("api/datacenters/{datacenterId}/guests/{vmId:int}/defender")]
    [Authorize(Roles = UserRoles.UpdatePackagesVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetAsync(string datacenterId, int vmId, [FromBody] GuestDefenderRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Ok(ApiResponse<OperationResult>.Ok(await defender.SetAsync(datacenterId, vmId, request.Enable, users.Current, ct)));
    }
}
