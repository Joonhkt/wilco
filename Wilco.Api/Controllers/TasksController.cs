using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Proxmox tasks (UPID) of the datacenters and PBS servers. The fine-grained scope (VM, datacenter, PBS on "all", task started by
///     the caller) is checked by the service.
/// </summary>
[ApiController]
[Route("api/tasks")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.FollowTasks)]
[Function(Capabilities.Infrastructure)]
public sealed class TasksController(ITaskQueryService tasks, ITaskTracker tracker, IInfraScope scope, ICurrentUserAccessor users, IReadProgress reads,
    IGuestServicesService services) : ControllerBase
{
    /// <summary>Background readings in progress (Services, Docker, web ports) and their progress, for the tasks banner; empty without a reading.</summary>
    /// <response code="200">Readings in progress.</response>
    [HttpGet("reads")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ReadProgressDto>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyList<ReadProgressDto>>> GetReads()
    {
        var progress = services.Progress;
        IReadOnlyList<ReadProgressDto> list = progress is { Running: true, Total: > 0 }
            ? [new ReadProgressDto(Messages.Reads_Services, Messages.Reads_ServicesUnit, progress.Done, progress.Total), .. reads.Snapshot()]
            : reads.Snapshot();
        return Ok(ApiResponse<IReadOnlyList<ReadProgressDto>>.Ok(list));
    }

    /// <summary>Recent tasks of one or all datacenters, reduced to the caller's scope (VMs of their pools, whole datacenters).</summary>
    /// <param name="datacenterId">Restrict to one datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tasks, most recent first.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadTasks)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskDto>>>> GetRecentAsync([FromQuery] string? datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TaskDto>>.Ok(await tasks.GetRecentAsync(datacenterId, ct)));

    /// <summary>Failed tasks of the last hours (live and archive, caller's scope): the same count as Health.</summary>
    /// <param name="hours">Window in hours (1 to 720).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Number of failed tasks.</response>
    [HttpGet("failures")]
    [Authorize(Roles = UserRoles.ReadTasks)]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> GetFailuresAsync([FromQuery] int hours, CancellationToken ct) =>
        Ok(ApiResponse<int>.Ok(await tasks.CountFailuresAsync(Math.Clamp(hours, 1, 720), ct)));

    /// <summary>
    ///     A slice of the Tasks page: running and finished ones (read live and from the task archive), reduced to the caller's
    ///     scope; with a marker, the older finished ones ("Show older tasks").
    /// </summary>
    /// <param name="datacenterId">Restrict to one datacenter (or one PBS server).</param>
    /// <param name="before">Marker: start (Unix seconds) of the last task of the previous slice.</param>
    /// <param name="upid">Marker: its UPID.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tasks, most recent first, and the marker of the next slice (null: nothing older).</response>
    [HttpGet("page")]
    [Authorize(Roles = UserRoles.ReadTasks)]
    [ProducesResponseType(typeof(ApiResponse<TaskPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TaskPageDto>>> GetPageAsync([FromQuery] string? datacenterId, [FromQuery] long? before, [FromQuery] string? upid,
        CancellationToken ct) =>
        Ok(ApiResponse<TaskPageDto>.Ok(await tasks.GetPageAsync(datacenterId, Cursor(before, upid), ct)));

    /// <summary>A slice of the Tasks tab of a VM: its own tasks (those before a migration included, archive included).</summary>
    /// <response code="200">Tasks, most recent first, and the marker of the next slice.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<TaskPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TaskPageDto>>> GetGuestPageAsync(string datacenterId, int vmId, [FromQuery] long? before,
        [FromQuery] string? upid, CancellationToken ct) =>
        Ok(ApiResponse<TaskPageDto>.Ok(await tasks.GetGuestPageAsync(datacenterId, vmId, Cursor(before, upid), ct)));

    /// <summary>
    ///     A slice of the tasks of a deleted VM (its page): those of its last life kept by the archive, with the right on the whole
    ///     datacenter (the VM no longer exists, its pool cannot be read again).
    /// </summary>
    /// <response code="200">Tasks, most recent first, and the marker of the next slice.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}/gone")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<TaskPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TaskPageDto>>> GetGoneGuestPageAsync(string datacenterId, int vmId, [FromQuery] long? before,
        [FromQuery] string? upid, CancellationToken ct) =>
        Ok(ApiResponse<TaskPageDto>.Ok(await tasks.GetGoneGuestPageAsync(datacenterId, vmId, Cursor(before, upid), ct)));

    /// <summary>"Its life" of a VM (page, Tasks tab): from its creation to today, its Proxmox tasks and its wilco operations together.</summary>
    /// <response code="200">Events, oldest first.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}/life")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<GuestLifeStoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestLifeStoryDto>>> GetGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestLifeStoryDto>.Ok(await tasks.GetGuestLifeAsync(datacenterId, vmId, false, ct)));

    /// <summary>"Its life" of a deleted VM (its page): its last life, from its creation to its deletion, with the right on the whole datacenter.</summary>
    /// <response code="200">Events, oldest first.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}/gone/life")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<GuestLifeStoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestLifeStoryDto>>> GetGoneGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestLifeStoryDto>.Ok(await tasks.GetGuestLifeAsync(datacenterId, vmId, true, ct)));

    private static TaskCursor? Cursor(long? before, string? upid) => before is { } at ? new TaskCursor(at, upid ?? "") : null;

    /// <summary>Tasks started from the application (running and recently finished): those in the caller's scope, and their own.</summary>
    /// <response code="200">Followed tasks.</response>
    [HttpGet("tracked")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskDto>>>> GetTrackedAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TaskDto>>.Ok(await scope.FilterTasksAsync(tracker.GetRecent(), ct)));

    /// <summary>
    ///     Log of a task: of a VM in the caller's scope, of a datacenter they read entirely, of a PBS server (PBS reading),
    ///     or started by the caller themselves.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="upid">UPID of the task.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Log.</response>
    [HttpGet("log")]
    [ProducesResponseType(typeof(ApiResponse<TaskLogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TaskLogDto>>> GetLogAsync([FromQuery] string datacenterId, [FromQuery] string upid,
        CancellationToken ct) =>
        Ok(ApiResponse<TaskLogDto>.Ok(await tasks.GetLogAsync(datacenterId, upid, ct)));

    /// <summary>Follows a running task started outside the application (Proxmox, a colleague): it joins "My tasks". No write to Proxmox.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="upid">UPID of the task.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task followed.</response>
    [HttpPost("follow")]
    [EnableRateLimiting("strict")]
    // A read: following changes nothing (neither Proxmox nor other people's data), the task joins the caller's list and the service only
    // accepts it within their read scope (EnsureTaskAsync); so a read-only person can follow. Outside the sweep of writes.
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<TaskDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TaskDto>>> FollowAsync([FromQuery] string datacenterId, [FromQuery] string upid, CancellationToken ct) =>
        Ok(ApiResponse<TaskDto>.Ok(await tasks.FollowAsync(datacenterId, upid, users.Current, ct)));

    /// <summary>
    ///     Stops a running task ("Stop" function on the VM it targets or on the whole datacenter; "Operate PBS
    ///     servers" for a PBS task).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="upid">UPID of the task.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Stop request sent.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.StopAnyTask)]
    [Function(Capabilities.TasksStop)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> StopAsync([FromQuery] string datacenterId, [FromQuery] string upid,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await tasks.StopAsync(datacenterId, upid, users.Current, ct)));
}
