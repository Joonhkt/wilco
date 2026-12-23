using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Action planner (Tools): schedules (sequence of actions on VMs of a datacenter, once or repeated), listed
///     together with the scheduled maintenances and evacuations; calendar of the runs. Each action is checked again against the person's
///     rights; at the set time, the datacenter must be armed (otherwise a refusal is noted and audited).
/// </summary>
[ApiController]
[Route("api/action-planner")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class ActionPlannerController(IActionPlannerService planner, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Schedules (all visible datacenters, or only one), the nearest first; scheduled operations included.</summary>
    /// <param name="datacenterId">Datacenter; empty: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Schedules.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ActionScheduleDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ActionScheduleDto>>>> ListAsync([FromQuery] string? datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ActionScheduleDto>>.Ok(await planner.ListAsync(string.IsNullOrWhiteSpace(datacenterId) ? null : datacenterId, ct)));

    /// <summary>Calendar: runs planned between <paramref name="from" /> and <paramref name="to" /> (62 days at most).</summary>
    /// <param name="from">Start (inclusive).</param>
    /// <param name="to">End (exclusive).</param>
    /// <param name="datacenterId">Datacenter; empty: all.</param>
    /// <param name="vmId">VM; when given: only the schedules that target it (VM page).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Runs.</response>
    /// <response code="400">Invalid interval.</response>
    [HttpGet("agenda")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ActionAgendaItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ActionAgendaItemDto>>>> AgendaAsync([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        [FromQuery] string? datacenterId, [FromQuery] int? vmId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ActionAgendaItemDto>>.Ok(await planner.AgendaAsync(from, to, string.IsNullOrWhiteSpace(datacenterId) ? null : datacenterId, vmId, ct)));

    /// <summary>A schedule.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Schedule.</response>
    /// <response code="404">It no longer exists.</response>
    [HttpGet("{id:int}")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<ActionScheduleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ActionScheduleDto>>> GetAsync(int id, CancellationToken ct) =>
        Ok(ApiResponse<ActionScheduleDto>.Ok(await planner.GetAsync(id, ct)));

    /// <summary>Creates a schedule; audited.</summary>
    /// <param name="request">Datacenter, name, VMs, actions, when.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Created.</response>
    /// <response code="400">Invalid schedule.</response>
    /// <response code="403">An action is not allowed on this datacenter.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ActionScheduleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ActionScheduleDto>>> CreateAsync([FromBody] ActionScheduleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ActionScheduleDto>.Ok(await planner.CreateAsync(request, users.Current, Inputs, ct)));

    /// <summary>Modifies a schedule (whoever modifies it becomes its author); audited.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="request">Datacenter, name, VMs, actions, when.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Modified.</response>
    /// <response code="400">Invalid schedule.</response>
    /// <response code="404">It no longer exists.</response>
    [HttpPut("{id:int}")]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ActionScheduleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ActionScheduleDto>>> UpdateAsync(int id, [FromBody] ActionScheduleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ActionScheduleDto>.Ok(await planner.UpdateAsync(id, request, users.Current, Inputs, ct)));

    /// <summary>Deletes a schedule; audited.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deleted.</response>
    /// <response code="404">It no longer exists.</response>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(int id, CancellationToken ct)
    {
        await planner.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Pauses a schedule; audited.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Paused.</response>
    [HttpPost("{id:int}/pause")]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ActionScheduleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ActionScheduleDto>>> PauseAsync(int id, CancellationToken ct) =>
        Ok(ApiResponse<ActionScheduleDto>.Ok(await planner.SetActiveAsync(id, false, users.Current, Inputs, ct)));

    /// <summary>Resumes a schedule (next run recalculated); audited.</summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Resumed.</response>
    /// <response code="400">"Once" already past.</response>
    [HttpPost("{id:int}/resume")]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ActionScheduleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ActionScheduleDto>>> ResumeAsync(int id, CancellationToken ct) =>
        Ok(ApiResponse<ActionScheduleDto>.Ok(await planner.SetActiveAsync(id, true, users.Current, Inputs, ct)));

    /// <summary>
    ///     Runs a schedule right away, under the person's identity: same checks, arming and audit as at the set
    ///     time; the next run is not changed.
    /// </summary>
    /// <param name="id">Schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Refusal (not armed, rights, target): the reason is in the message.</response>
    /// <response code="404">It no longer exists.</response>
    [HttpPost("{id:int}/run-now")]
    [Authorize(Roles = UserRoles.ScheduleGuestActions)]
    [Function(Capabilities.NodesMaintenance)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RunNowAsync(int id, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await planner.RunNowAsync(id, users.Current, Inputs, ct)));

    private AccessInputs? Inputs => WilcoClaimsTransformation.InputsOf(HttpContext);
}
