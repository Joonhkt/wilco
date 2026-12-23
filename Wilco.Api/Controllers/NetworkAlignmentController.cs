using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Align names" of the nodes' network (Health, "Network with different names" item): read-only proposal;
///     application as a job (one node at a time), under the datacenter's arming, audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/network-alignment")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSdn)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class NetworkAlignmentController(INetworkAlignmentService alignment, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Proposal: for each bridge with the minority name, the target name, the affected VMs, or the reason for exclusion.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proposal.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NetworkAlignmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkAlignmentDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NetworkAlignmentDto>.Ok(await alignment.GetAsync(datacenterId, ct)));

    /// <summary>Applies the checked lines (validated again against the proposal read again): one job, one node at a time; arming, audit.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Checked lines, target name possibly edited.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Line no longer proposed, excluded, name invalid or taken.</response>
    [HttpPost("apply")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, [FromBody] NetworkAlignmentApplyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await alignment.ApplyAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Pin and restart": destination storages to choose per target node for the VMs with local disks of these nodes.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Nodes, in order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices per target node (empty: nothing to choose).</response>
    [HttpPost("nic-pin/arrivals")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ArrivalChoiceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ArrivalChoiceDto>>>> PinArrivalsAsync(string datacenterId, [FromBody] NicPinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ArrivalChoiceDto>>.Ok(await alignment.PinArrivalsAsync(datacenterId, request, ct)));

    /// <summary>
    ///     "Pin and restart": physical cards of the given nodes pinned through the SSH key, then each node emptied, rebooted and brought back,
    ///     one at a time (node maintenance); arming, audit.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Nodes, in order.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Node without a card to pin, maintenance in progress, cluster not ready.</response>
    [HttpPost("nic-pin")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> PinAsync(string datacenterId, [FromBody] NicPinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await alignment.PinAsync(datacenterId, request, users.Current, ct)));
}
