using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Deleted VMs of a datacenter of which a backup remains (inventory, greyed rows): read with the right on the whole
///     datacenter, like the page of a deleted VM (the VM no longer exists, its pool cannot be read again). Read-only.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/deleted-guests")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class DeletedGuestsController(IGuestRemainsService remains) : ControllerBase
{
    /// <summary>Deleted VMs of which a backup remains: last known name, deletion (log), last backup, the restorable one.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="refresh">Also read the backups again (inventory's "Read again").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List (empty if the inventory or the backups are unreadable).</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DeletedGuestDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DeletedGuestDto>>>> ListAsync(string datacenterId, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<DeletedGuestDto>>.Ok(await remains.ListDeletedAsync(datacenterId, refresh, ct)));
}
