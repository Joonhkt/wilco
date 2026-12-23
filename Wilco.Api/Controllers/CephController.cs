using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Ceph of the datacenters: presence and summary, overview (Ceph page of the datacenter), PG calculation (report) and applying it.</summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CephController(ICephService ceph, IReportsService reports, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Datacenters the caller reads in full, presence of Ceph and summary drawn from the status (read on each datacenter, kept 30 s): Ceph
    ///     widget of the dashboard, Ceph entries of the palette (the Ceph card of the datacenter page receives it with the nodes).
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">One element per datacenter (Installed = false without Ceph, Error if the presence could not be checked).</response>
    [HttpGet("ceph/datacenters")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CephDatacenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CephDatacenterDto>>>> GetDatacentersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CephDatacenterDto>>.Ok(await ceph.GetDatacentersAsync(ct)));

    /// <summary>
    ///     Ceph view of a datacenter: status and active checks (detail, mute), raw capacity, pools, OSDs by host, monitors
    ///     and managers, PG states and ongoing recovery, flags set. CheckedAt says when it was read.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="refresh">Read Ceph again immediately (by default); false: the last reading (made in the background with the reports), without waiting.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">View (Installed = false without Ceph; Error if Ceph is unreadable).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/ceph/overview")]
    [ProducesResponseType(typeof(ApiResponse<CephOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephOverviewDto>>> GetOverviewAsync(string datacenterId, [FromQuery] bool refresh = true,
        CancellationToken ct = default) =>
        Ok(ApiResponse<CephOverviewDto>.Ok(await ceph.GetPageOverviewAsync(datacenterId, refresh, ct)));

    /// <summary>Ceph: health, OSDs, pools and recommended PGs (Ceph and PG report); last background reading.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="refresh">Read Ceph again immediately ("Refresh").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report (Available = false without Ceph).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/ceph")]
    [ProducesResponseType(typeof(ApiResponse<CephReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephReportDto>>> GetReportAsync(string datacenterId, [FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<CephReportDto>.Ok(await reports.CephAsync(datacenterId, refresh, ct)));

    /// <summary>
    ///     "Apply": writes the number of PGs that the report proposes for this pool (recommendation, or first step of a large increase),
    ///     validated again against a new reading of Ceph. Armed write (production), tracked task, recorded in the audit.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Ceph pool.</param>
    /// <param name="request">Proposed pg_num.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proxmox task started.</response>
    /// <response code="400">Invalid pool or pg_num, or proposal changed since the reading.</response>
    /// <response code="404">Unknown datacenter or pool.</response>
    /// <response code="409">Production datacenter not armed.</response>
    [HttpPost("datacenters/{datacenterId}/ceph/pools/{pool}/pg")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ApplyCephPg)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ApplyPgAsync(string datacenterId, string pool, [FromBody] CephPgRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await ceph.ApplyPgAsync(datacenterId, pool, request.PgNum, users.Current, ct)));

    /// <summary>
    ///     Autoscaler of a pool (no. 32·54): pg_autoscale_mode written (on, warn, off) by the armed client, tracked task, audit (success and failure).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Ceph pool.</param>
    /// <param name="request">Wanted mode.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proxmox task started.</response>
    /// <response code="400">Invalid pool or mode.</response>
    /// <response code="404">Unknown datacenter or pool.</response>
    /// <response code="409">Production datacenter not armed, Ceph operation in progress or pool already in this mode.</response>
    [HttpPost("datacenters/{datacenterId}/ceph/pools/{pool}/autoscale")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ApplyCephPg)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetAutoscaleAsync(string datacenterId, string pool, [FromBody] CephAutoscaleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await ceph.SetAutoscaleAsync(datacenterId, pool, request.Mode, users.Current, ct)));

    /// <summary>
    ///     "Ceph paused": pause flags of the cluster (noout, norebalance, nobackfill, norecover) read again immediately, other flags set,
    ///     ongoing Ceph operation that prevents acting. Nothing is modified.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State (Installed = false without Ceph).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/ceph/pause")]
    [ProducesResponseType(typeof(ApiResponse<CephPauseDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephPauseDto>>> GetPauseAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephPauseDto>.Ok(await ceph.GetPauseAsync(datacenterId, ct)));

    /// <summary>
    ///     Pauses Ceph (noout + norebalance, and nobackfill + norecover if Advanced) or resumes it (all pause flags removed):
    ///     PUT /cluster/ceph/flags by the armed client, tracked task, audit (success and failure).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Pause or resume, advanced option.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proxmox task started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No Ceph, Ceph operation in progress, already paused or nothing to resume.</response>
    [HttpPost("datacenters/{datacenterId}/ceph/pause")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.PauseCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetPauseAsync(string datacenterId, [FromBody] CephPauseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await ceph.SetPauseAsync(datacenterId, request, users.Current, ct)));
}
