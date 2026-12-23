using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Scheduled maintenances and evacuations (Tasks › wilco jobs › Scheduled): list of the datacenters the person sees,
///     cancellation by whoever has "Node maintenance" on the targeted datacenter. To schedule: POST …/maintenance/{node}/schedule.
/// </summary>
[ApiController]
[Route("api/maintenance/scheduled")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class MaintenanceSchedulesController(IMaintenanceScheduleService schedules, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Schedules pending or refused at the set time, the closest first.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Schedules.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ScheduledMaintenanceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ScheduledMaintenanceDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ScheduledMaintenanceDto>>.Ok(await schedules.ListAsync(ct)));

    /// <summary>Cancels a schedule (or clears a refusal); audited.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Cancelled.</response>
    /// <response code="403">No "Node maintenance" on its datacenter.</response>
    /// <response code="404">It no longer exists.</response>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> CancelAsync(int id, CancellationToken ct)
    {
        await schedules.CancelAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
