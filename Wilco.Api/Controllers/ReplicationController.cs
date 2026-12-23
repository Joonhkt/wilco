using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Replications of a datacenter (Replication tab of the page): list, log (read-only), run now (1167),
///     change (1187), turn off or back on (1188), delete (1189, job number typed again). Creation goes through the Health window (1182).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/replication")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class ReplicationController(IGuestOperationsService guests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Replication jobs: VM, target, schedule, last run, state.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Jobs.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ReplicationJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReplicationJobsDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ReplicationJobsDto>.Ok(await guests.GetReplicationJobsAsync(datacenterId, ct)));

    /// <summary>Log of a job's last run.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Job ("101-0").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Log lines.</response>
    [HttpGet("{id}/log")]
    [ProducesResponseType(typeof(ApiResponse<ReplicationLogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReplicationLogDto>>> LogAsync(string datacenterId, string id, CancellationToken ct) =>
        Ok(ApiResponse<ReplicationLogDto>.Ok(await guests.GetReplicationLogAsync(datacenterId, id, ct)));

    /// <summary>Runs the job right away (same action as in Health, "Rerun replication").</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Job.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Started.</response>
    [HttpPost("{id}/run")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RunAsync(string datacenterId, string id, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.ReplicateNowAsync(datacenterId, Entities.Services.ReplicationJobRules.VmId(id) ?? 0, id, users.Current, ct)));

    /// <summary>Changes the schedule, rate and comment of a job.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Job.</param>
    /// <param name="request">Schedule, rate, comment.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Changed.</response>
    /// <response code="400">Invalid input.</response>
    [HttpPut("{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateAsync(string datacenterId, string id, [FromBody] ReplicationJobRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.UpdateReplicationAsync(datacenterId, id, request, users.Current, ct)));

    /// <summary>Turns a job off (<paramref name="enabled" /> false) or back on.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Job.</param>
    /// <param name="enabled">Back on (true) or off.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Done.</response>
    [HttpPost("{id}/enabled")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetEnabledAsync(string datacenterId, string id, [FromQuery] bool enabled, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.SetReplicationEnabledAsync(datacenterId, id, enabled, users.Current, ct)));

    /// <summary>Deletes a job, its number typed again: the copy on the target is erased at the next run.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Job.</param>
    /// <param name="confirm">Job number typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deletion requested.</response>
    [HttpDelete("{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteAsync(string datacenterId, string id, [FromQuery] string? confirm, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await guests.DeleteReplicationAsync(datacenterId, id, confirm, users.Current, ct)));
}
