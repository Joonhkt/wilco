using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Backup planner (Tools): scheduled backups of all the datacenters read in full, estimated duration, history.
///     Changes go through the datacenter configuration (<c>cluster-config/backup-jobs/changes</c>), under arming.
/// </summary>
[ApiController]
[Route("api/backup-planner")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class BackupPlannerController(IBackupPlannerService planner) : ControllerBase
{
    /// <summary>Scheduled backups, estimated durations and recent runs; <paramref name="refresh" /> reads Proxmox again.</summary>
    /// <param name="refresh">Read again rather than reuse the kept reading.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Planner.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<BackupPlannerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupPlannerDto>>> GetAsync([FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<BackupPlannerDto>.Ok(await planner.GetAsync(refresh, ct)));

    /// <summary>Page of a run (link in the email): each VM read in the logs of its tasks.</summary>
    /// <param name="dc">Datacenter.</param>
    /// <param name="job">Scheduled backup (with <paramref name="at" />).</param>
    /// <param name="at">Planned time of the run, in Unix seconds.</param>
    /// <param name="upid">Task of a run outside the schedule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Run.</response>
    /// <response code="404">Unknown run, or no longer kept in the history.</response>
    [HttpGet("run")]
    [ProducesResponseType(typeof(ApiResponse<BackupRunReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupRunReportDto>>> GetRunAsync([FromQuery] string dc, [FromQuery] string? job, [FromQuery] long? at,
        [FromQuery] string? upid, CancellationToken ct) =>
        Ok(ApiResponse<BackupRunReportDto>.Ok(await planner.GetRunAsync(dc, job, at, upid, ct) ?? throw ApiException.NotFound(Messages.Planner_RunNotFound)));
}
