using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Ordered full shutdown of the cluster (power cut) and restart, from the datacenter page: two jobs, under the datacenter's arming,
///     audited. Reserved to node maintenance.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/cluster-power")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.PowerCluster)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class ClusterPowerController(IClusterPowerService power, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>What the shutdown would do (nodes, running VMs in shutdown order), or what it stopped (VMs to restart); nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State and preview.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ClusterPowerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterPowerDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterPowerDto>.Ok(await power.GetAsync(datacenterId, ct)));

    /// <summary>
    ///     Full shutdown: VMs stopped (reverse start order), Ceph paused, nodes powered off (the API's node last). Running VMs are
    ///     remembered for the restart. Refused (audited) if an operation is running or if the application already shut the cluster down.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Refusal.</response>
    [HttpPost("shutdown")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ShutdownAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await power.ShutdownAsync(datacenterId, users.Current, ct)));

    /// <summary>
    ///     Restart, with the nodes powered back on by hand: nodes and quorum awaited, Ceph flags set by the shutdown removed, remembered VMs
    ///     restarted (start order). Refused (audited) if the application stopped nothing.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Refusal.</response>
    [HttpPost("start")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await power.StartAsync(datacenterId, users.Current, ct)));

    /// <summary>
    ///     Forgets the recorded shutdown (interrupted, or cluster brought back by hand): nothing left to restart and no flags to remove;
    ///     nothing is written to Proxmox. Audited. Refused if no shutdown is recorded or if an operation is running.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="409">Refusal.</response>
    [HttpPost("forget")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClusterPowerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterPowerDto>>> ForgetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterPowerDto>.Ok(await power.ForgetAsync(datacenterId, users.Current, ct)));
}
