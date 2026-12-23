using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Home of the Reports page: one tile per report, from the latest background readings (no reading at call time).</summary>
[ApiController]
[Route("api/reports")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class ReportsController(IReportsService reports, IHealthService health, IJobRunner jobs, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     DR capacity, Updates, Ceph and PG, Network and tunnels tiles, over the datacenters the caller reads entirely; a null tile:
    ///     not read since startup.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tiles.</response>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ApiResponse<ReportsSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReportsSummaryDto>>> GetSummaryAsync(CancellationToken ct) =>
        Ok(ApiResponse<ReportsSummaryDto>.Ok(await reports.GetSummaryAsync(ct)));

    /// <summary>
    ///     Reports › Backups: VM coverage, runs of the week, volume written, PBS datastores, VMs without a recent backup
    ///     and biggest backups, over the datacenters the caller reads entirely, from the latest background reading.
    /// </summary>
    /// <param name="backups">Backup report.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report; <c>ReadAt</c> null: not read since startup.</response>
    [HttpGet("backups")]
    [ProducesResponseType(typeof(ApiResponse<BackupsReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupsReportDto>>> GetBackupsAsync([FromServices] IBackupsReportService backups, CancellationToken ct) =>
        Ok(ApiResponse<BackupsReportDto>.Ok(await backups.GetAsync(false, ct)));

    /// <summary>
    ///     "Read now" of Reports › Backups: everything is read again, at most once per configured delay ("Backups: forced re-read
    ///     at most every"); before that, or while a reading is in progress, the last reading is served.
    /// </summary>
    /// <param name="backups">Backup report.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report read again (or the last one, too recent to be read again).</response>
    [HttpPost("backups/refresh")]
    [EnableRateLimiting("strict")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<BackupsReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupsReportDto>>> RefreshBackupsAsync([FromServices] IBackupsReportService backups, CancellationToken ct)
    {
        // A re-read job in the caller's name, seen in Tasks; the response arrives when it ends.
        BackupsReportDto? report = null;
        await jobs.RunReadAsync(Messages.ReportRead_Backups, users.Current,
            [(Messages.ReportRead_BackupsStep, async token => report = await backups.GetAsync(true, token))], ct);
        return Ok(ApiResponse<BackupsReportDto>.Ok(report!));
    }

    /// <summary>
    ///     "Read now" of DR capacity (pra) or Updates (updates): reads again the datacenters the caller reads
    ///     entirely, in one job in their name seen in Tasks (one step per datacenter, named after it, its failure in the step). Changes nothing.
    /// </summary>
    /// <param name="report">pra or updates.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job finished; the reports are then read without refresh (reading done).</response>
    /// <response code="404">No datacenter read entirely.</response>
    [HttpPost("{report:regex(^(pra|updates)$)}/refresh")]
    [EnableRateLimiting("strict")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RefreshAsync(string report, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await reports.RefreshReportAsync(report, users.Current, ct)));

    /// <summary>
    ///     DR capacity, "Ignore…": a VM that would stay stopped if its host went down becomes a known risk (mandatory reason, duration
    ///     among those of Health, or forever), kept in the Health decisions (can be re-enabled from Health). Traced in the audit.
    /// </summary>
    /// <param name="request">Datacenter, VM, reason, duration.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Decision saved.</response>
    /// <response code="400">Reason missing or duration not offered.</response>
    /// <response code="403">"Node maintenance" missing on this datacenter.</response>
    /// <response code="404">Unknown datacenter or VM.</response>
    /// <response code="409">VM already accepted as a known risk.</response>
    [HttpPost("pra/decisions")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.IgnoreHealthAlerts)]
    [Function(Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<HealthDecisionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HealthDecisionDto>>> IgnorePraRiskAsync([FromBody] PraIgnoreRequest request, CancellationToken ct) =>
        Ok(ApiResponse<HealthDecisionDto>.Ok(await health.IgnorePraRiskAsync(users.Current, request, ct)));
}
