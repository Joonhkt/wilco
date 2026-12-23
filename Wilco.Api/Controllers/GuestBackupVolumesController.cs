using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     A backup of the VM seen up close: its content before a restore; note, protection and deletion of a
///     non-PBS backup. Writes armed and audited; deletion asks for the VM name to be typed again.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/backups/volume")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.BackupVm)]
[Function(Capabilities.VmBackups, Check = FunctionCheck.Guest)]
public sealed class GuestBackupVolumesController(IGuestOperationsService guests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Content of the backup (configuration: vCPU, RAM, system, disks, network cards); unreadable: the reason in <c>Error</c>.</summary>
    /// <response code="200">Content.</response>
    [HttpGet("content")]
    [ProducesResponseType(typeof(ApiResponse<BackupContentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupContentDto>>> ContentAsync(string datacenterId, int vmId, [FromQuery] string volId, CancellationToken ct) =>
        Ok(ApiResponse<BackupContentDto>.Ok(await guests.GetBackupContentAsync(datacenterId, vmId, volId, ct)));

    /// <summary>Note and protection of a non-PBS backup.</summary>
    /// <response code="200">Saved.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateAsync(string datacenterId, int vmId, [FromBody] BackupVolumeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.UpdateBackupVolumeAsync(datacenterId, vmId, request, users.Current, ct)));

    /// <summary>Deletes a non-PBS backup (irreversible: VM name typed again; refused if protected).</summary>
    /// <response code="200">Task started.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteAsync(string datacenterId, int vmId, [FromQuery] string volId,
        [FromQuery] string? confirmName, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.DeleteBackupVolumeAsync(datacenterId, vmId, volId, confirmName, users.Current, ct)));
}
