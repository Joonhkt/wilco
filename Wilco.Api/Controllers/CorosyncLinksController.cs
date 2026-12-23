using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Cluster corosync links: reading (addresses, priorities, quorum), change of a link 1 to 7 one node at
///     a time, removal of a link 1 to 7. Writes through the SSH key (signed verb "corosync-link-edit"), under the datacenter's arming, audited;
///     cluster name typed again. Link 0 is never touched.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/corosync-links")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CorosyncLinksController(ICorosyncLinksService links, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Links, quorum read at this instant and reason for touching nothing; nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Links and quorum.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CorosyncLinksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CorosyncLinksDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CorosyncLinksDto>.Ok(await links.GetAsync(datacenterId, ct)));

    /// <summary>Changes a link 1 to 7 (addresses, priority): job, one node at a time, automatic rollback if the quorum drops.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Link, addresses, priority, cluster name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Address or confirmation refused.</response>
    /// <response code="409">Incomplete cluster, script too old, operation in progress.</response>
    [HttpPost("edit")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.ChangeCorosyncLinks)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> EditAsync(string datacenterId, CorosyncLinkEditRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await links.EditAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Removes a link 1 to 7: refused for link 0 and the last reachable link; automatic rollback if the quorum drops.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Link and cluster name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Removal refused.</response>
    [HttpPost("remove")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.ChangeCorosyncLinks)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RemoveAsync(string datacenterId, CorosyncLinkRemoveRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await links.RemoveAsync(datacenterId, request, users.Current, ct)));
}
