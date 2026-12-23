using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Remains of a deleted VM ("VM deleted" page): read at opening with the right on the whole datacenter (the VM no longer
///     exists, its pool cannot be read again). Cleaning up its backup job goes through the usual write of backup jobs;
///     that of its HA resource, here, audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/remains/{vmId:int}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class GuestRemainsController(IGuestRemainsService remains, IGuestOperationsService guests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>What remains of the VM: backups per storage, backup jobs that list it, HA resource, client record.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VMID of the deleted VM.</param>
    /// <param name="refresh">Read the backup storage lists again ("Read again"); otherwise the shared reading, still fresh.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Remains (empty lists: it left cleanly).</response>
    /// <response code="409">The VM still exists.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<GuestRemainsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestRemainsDto>>> GetAsync(string datacenterId, int vmId, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<GuestRemainsDto>.Ok(await remains.GetAsync(datacenterId, vmId, refresh, ct)));

    /// <summary>"Clean up" the HA resource left without a VM (arming required on production); refused if the VM still exists.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vmId">VMID of the deleted VM.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Resource removed.</response>
    /// <response code="409">The VM still exists, or no HA resource is left.</response>
    [HttpDelete("ha")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveHaAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.RemoveLeftoverHaAsync(datacenterId, vmId, users.Current, ct)));
}
