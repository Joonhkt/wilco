using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Restore" a backup from a file storage (folder, NAS: vzdump archive) to a new machine, as from PBS:
///     same choices, same rights, same window. Useful above all for a deleted VM whose backups are not on a PBS.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/backup-restore")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class BackupRestoreController(IPbsRestoreService restore, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Choices of the restore: free number, nodes, storages, machine that still carries the number of the archive.</summary>
    /// <param name="datacenterId">Datacenter that restores.</param>
    /// <param name="storage">Storage of the archive.</param>
    /// <param name="volId">Volume of the archive ("nas:backup/vzdump-qemu-104-…").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices.</response>
    /// <response code="400">Volume that is not an archive of this storage.</response>
    /// <response code="403">Neither creation on this datacenter, nor the backups of the machine.</response>
    [HttpGet("options")]
    [Authorize(Roles = UserRoles.RestoreFromPbs)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.InDatacenter, Or = Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<PbsRestoreOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsRestoreOptionsDto>>> OptionsAsync(string datacenterId, [FromQuery] string storage, [FromQuery] string volId,
        CancellationToken ct) =>
        Ok(ApiResponse<PbsRestoreOptionsDto>.Ok(await restore.GetFileOptionsAsync(datacenterId, storage, volId, ct)));

    /// <summary>Restores the archive to a new machine: free number, online node outside maintenance, chosen name and storage.</summary>
    /// <param name="datacenterId">Datacenter that restores.</param>
    /// <param name="request">Archive (<c>VolId</c>), node, number, name, storage of the disks, start.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task started.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="409">Number taken, node unavailable, datacenter locked.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RestoreAsync(string datacenterId, [FromBody] PbsRestoreRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await restore.RestoreFileAsync(datacenterId, request, users.Current, ct)));
}
