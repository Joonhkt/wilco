using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Bin (Administration › Bin): deleted walls, firewall profiles, schedules, themes and probes, restorable
///     during "Bin: duration". Each person only sees what they have the right to delete (filtered by the service).
/// </summary>
[ApiController]
[Route("api/trash")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.OpenTrash)]
[Function(Capabilities.SettingsManage)]
public sealed class TrashController(ITrashService trash, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>The items of the bin the person can see, from most recent to oldest.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Items.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TrashItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TrashItemDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TrashItemDto>>.Ok(await trash.ListAsync(users.Current, ct)));

    /// <summary>Restores an item: the object comes back (as "name (restauré)" if its own name is taken). Audited (no. 9432).</summary>
    /// <param name="id">Number of the item.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Object restored, and what changed.</response>
    /// <response code="403">No right to delete this type of object.</response>
    /// <response code="404">Item not found.</response>
    /// <response code="409">Its dependency has disappeared (datacenter, client) or an object with the same identifier exists.</response>
    [HttpPost("{id:long}/restore")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<TrashRestoreResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TrashRestoreResultDto>>> RestoreAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<TrashRestoreResultDto>.Ok(await trash.RestoreAsync(id, users.Current, ct)));

    /// <summary>Erases an item for good. Audited (no. 9437).</summary>
    /// <param name="id">Number of the item.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Erased.</response>
    /// <response code="403">No right to delete this type of object.</response>
    /// <response code="404">Item not found.</response>
    [HttpDelete("{id:long}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> EraseAsync(long id, CancellationToken ct)
    {
        await trash.EraseAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Empties the bin: erases for good what the person sees (the rest does not move). Audited (no. 9436).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <param name="through">Highest identifier of the list shown: what was put in the bin since stays. Absent: everything.</param>
    /// <response code="200">Number of items erased.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> EmptyAsync(CancellationToken ct, [FromQuery] long? through = null) =>
        Ok(ApiResponse<int>.Ok(await trash.EmptyAsync(users.Current, ct, through)));
}
