using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Backups of a datacenter's VMs, read-only (Backup column of the VM tab on the datacenter page).</summary>
[ApiController]
[Route("api/datacenters/{id}/backups")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter, DatacenterRoute = "id")]
public sealed class DatacenterBackupsController(IDatacenterBackupsService backups) : ControllerBase
{
    /// <summary>
    ///     Last backup (all backup storages, like Health) and last vzdump failure of each VM of the datacenter that
    ///     the caller sees (the whole datacenter, a pool or some VMs), templates excluded.
    /// </summary>
    /// <param name="id">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One row per VM; Error if the backup storages could not be read.</response>
    /// <response code="404">Unknown datacenter (or outside the caller's scope).</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<DatacenterBackupsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterBackupsDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterBackupsDto>.Ok(await backups.GetAsync(id, ct)));
}
