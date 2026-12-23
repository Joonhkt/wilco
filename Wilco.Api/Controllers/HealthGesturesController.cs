using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Health, actions on a datacenter: ZFS replication of the VMs that cannot be relocated and rerun of a failed
///     migration. Reads without arming; writes go through the arming veto and are audited (replication: 1182, migration: 1121).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/health-gestures")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class HealthGesturesController(IHealthGestures2Service gestures, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>"Replicate to another node" window: eligible VMs (ZFS), targets and free space.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vms">VM numbers of the item, comma-separated.</param>
    /// <param name="source">Source node; empty: the one holding the most eligible VMs.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Replication plan.</response>
    [HttpGet("replication")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<ReplicationPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReplicationPlanDto>>> ReplicationPlanAsync(string datacenterId, [FromQuery] string vms, [FromQuery] string? source, CancellationToken ct) =>
        Ok(ApiResponse<ReplicationPlanDto>.Ok(await gestures.ReplicationPlanAsync(datacenterId, ParseVms(vms), source, ct)));

    /// <summary>Creates one replication per checked VM (eligibility and space read again at the time of the action), armed and audited.</summary>
    /// <response code="200">Replications created.</response>
    [HttpPost("replication")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ReplicateAsync(string datacenterId, [FromBody] ReplicationRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await gestures.ReplicateAsync(request with { DatacenterId = datacenterId }, users.Current, ct)));

    /// <summary>Failed migrations of the datacenter that can be rerun.</summary>
    /// <response code="200">Failed migrations.</response>
    [HttpGet("migrations")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FailedMigrationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FailedMigrationDto>>>> MigrationsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FailedMigrationDto>>.Ok(await gestures.FailedMigrationsAsync(datacenterId, ct)));

    /// <summary>"Rerun the migration" window: log, target and mode read from it, four checks.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="upid">Failed migration task.</param>
    /// <param name="target">Another target to check; empty: the one in the log.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Rerun plan.</response>
    [HttpGet("migrations/plan")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<MigrationRerunPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MigrationRerunPlanDto>>> MigrationPlanAsync(string datacenterId, [FromQuery] string upid, [FromQuery] string? target, CancellationToken ct) =>
        Ok(ApiResponse<MigrationRerunPlanDto>.Ok(await gestures.MigrationPlanAsync(datacenterId, upid, target, ct)));

    /// <summary>Reruns the migration (checks read again, existing migration action: arming, audit, task).</summary>
    /// <response code="200">Migration started.</response>
    [HttpPost("migrations")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RerunAsync(string datacenterId, [FromBody] MigrationRerunRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await gestures.RerunMigrationAsync(request with { DatacenterId = datacenterId }, users.Current, ct)));

    private static IReadOnlyList<int> ParseVms(string vms) =>
        [.. vms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(v => int.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1)
            .Where(n => n > 0).Distinct().Take(100)];
}

/// <summary>Silent PBS: cause and management card, "Power on" through the card, "Restart the service" through the SSH key, card declared on the page.</summary>
[ApiController]
[Route("api/pbs/{id}/mute")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadPbs)]
[Function(Capabilities.Pbs, Check = FunctionCheck.Everything)]
public sealed class PbsMuteController(IPbsMuteService mute, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Cause of the PBS silence, declared management card (without password) and power state read on the card.</summary>
    /// <response code="200">State.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<PbsMuteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsMuteDto>>> ReadAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PbsMuteDto>.Ok(await mute.ReadAsync(id, ct)));

    /// <summary>Powers on the server through its management card (arming, audit).</summary>
    /// <response code="200">Command sent; state read again.</response>
    [HttpPost("power-on")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<PbsMuteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsMuteDto>>> PowerOnAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PbsMuteDto>.Ok(await mute.PowerOnAsync(id, users.Current, ct)));

    /// <summary>Restarts the PBS service through the maintenance SSH key (arming, audit).</summary>
    /// <response code="200">Service restarted.</response>
    [HttpPost("restart-service")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RestartServiceAsync(string id, CancellationToken ct)
    {
        await mute.RestartServiceAsync(id, users.Current, ct);
        return Ok(ApiResponse<OperationResult>.Ok(new OperationResult()));
    }

    /// <summary>Declares the PBS management card (password in the vault, never sent back; empty: kept).</summary>
    /// <response code="200">Card saved.</response>
    [HttpPut("card")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<PbsMuteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsMuteDto>>> SaveCardAsync(string id, [FromBody] ManagementCardRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PbsMuteDto>.Ok(await mute.SaveCardAsync(id, request, users.Current, ct)));
}
