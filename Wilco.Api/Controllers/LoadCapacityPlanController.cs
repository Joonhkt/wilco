using System.ComponentModel.DataAnnotations;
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
///     Reports › Load, capacity: target CPU of a node (hardware on order) and "before / after" baseline of a datacenter.
///     wilco data only, nothing is written to Proxmox; each write is audited (n° 23-53 and 21-55).
/// </summary>
[ApiController]
[Route("api/reports/load")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageCapacityPlan)]
[Function(Capabilities.Datacenters, Check = FunctionCheck.Datacenter)]
public sealed class LoadCapacityPlanController(ILoadCapacityPlanStore plans, ILoadReportService report, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Saves or replaces the target CPU of a node.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Model, cores, threads.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Target CPU saved.</response>
    /// <response code="400">Invalid input.</response>
    [HttpPut("{datacenterId}/targets/{node}")]
    [ProducesResponseType(typeof(ApiResponse<LoadCpuTargetDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LoadCpuTargetDto>>> SaveTargetAsync([MaxLength(64)] string datacenterId, [MaxLength(64)] string node,
        [FromBody] LoadCpuTargetRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LoadCpuTargetDto>.Ok(await plans.SaveTargetAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Removes the target CPU of a node.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Removed.</response>
    /// <response code="404">No target CPU.</response>
    [HttpDelete("{datacenterId}/targets/{node}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveTargetAsync([MaxLength(64)] string datacenterId, [MaxLength(64)] string node, CancellationToken ct)
    {
        await plans.RemoveTargetAsync(datacenterId, node, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Saves the current capacity of the datacenter as the baseline (the previous one moves to history).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="timeframe">hour, day, week, month (default) or year.</param>
    /// <param name="cf">MAX (default) or AVERAGE.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Baseline saved.</response>
    /// <response code="409">Capacity unreadable.</response>
    [HttpPost("{datacenterId}/reference")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> SaveReferenceAsync([MaxLength(64)] string datacenterId,
        [FromQuery] [AllowedValues("hour", "day", "week", "month", "year")] string timeframe = "month",
        [FromQuery] [AllowedValues("AVERAGE", "MAX")] string cf = "MAX", CancellationToken ct = default)
    {
        var read = await report.GetAsync(datacenterId, null, timeframe, cf, ct);
        var dc = read.Datacenters.SingleOrDefault() ?? throw ApiException.InvalidState(Messages.Load_Reference_NoCapacity);
        await plans.SaveReferenceAsync(dc, timeframe, cf, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Removes the active baseline (kept in history).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Removed.</response>
    /// <response code="404">No baseline.</response>
    [HttpDelete("{datacenterId}/reference")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveReferenceAsync([MaxLength(64)] string datacenterId, CancellationToken ct)
    {
        await plans.RemoveReferenceAsync(datacenterId, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
