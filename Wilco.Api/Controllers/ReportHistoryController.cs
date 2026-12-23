using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Reports in the database: "History" of each report (kept runs, a run and its lines) and vulnerability history
///     (new since, fixed on). Read-only; each line filtered by its datacenter, like the live report.
/// </summary>
[ApiController]
[Route("api/reports/history")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class ReportHistoryController(IReportHistory history, IAccessContext access, IDatacenterRepository datacenters, IInventoryService inventory) : ControllerBase
{
    /// <summary>Kept runs of a report, from most recent to oldest (configured number), over the datacenters the caller reads.</summary>
    /// <param name="kind">Report (Vulnerabilities, Backups, Updates, Capacity, Ceph).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Runs; empty: nothing kept yet.</response>
    [HttpGet("{kind}")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ReportRunDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ReportRunDto>>>> GetRunsAsync(ReportHistoryKind kind, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ReportRunDto>>.Ok(await history.GetRunsAsync(kind, Reads, ct)));

    /// <summary>A kept run and its lines (VMs, nodes).</summary>
    /// <param name="id">Run number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Run.</response>
    /// <response code="404">Unknown, erased by retention, or datacenter outside the caller's rights.</response>
    [HttpGet("run/{id:long}")]
    [ProducesResponseType(typeof(ApiResponse<ReportRunDetailDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<ReportRunDetailDto>>> GetRunAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<ReportRunDetailDto>.Ok(await history.GetRunAsync(id, Reads, ct) ?? throw ApiException.NotFound(Messages.ReportHistory_RunNotFound)));

    /// <summary>
    ///     Vulnerabilities of visible VMs: open ones (first seen on) and fixed ones since the configured delay (fixed on); account limited to
    ///     pools or VMs: its own VMs only.
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">History; empty: nothing kept yet.</response>
    [HttpGet("vulnerabilities/open-fixed")]
    [ProducesResponseType(typeof(ApiResponse<VulnerabilityHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<VulnerabilityHistoryDto>>> GetVulnerabilitiesAsync(CancellationToken ct) =>
        Ok(ApiResponse<VulnerabilityHistoryDto>.Ok(await history.GetVulnerabilityHistoryAsync(Reads,
            await ReportsPerimeter.PartialAsync(access.Scope(Capabilities.Infrastructure), datacenters, inventory, ct), ct)));

    private bool Reads(string datacenterId) => access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId);
}
