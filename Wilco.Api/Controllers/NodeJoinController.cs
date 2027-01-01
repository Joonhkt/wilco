using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Add a node" (Cluster tab of the datacenter page): checks, then pvecm add run on the new node through the application's SSH
///     key, in a job. Reserved to node maintenance, under the datacenter's arming, audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/node-join")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.AddClusterNodes)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class NodeJoinController(INodeJoinService join, INodeSshService ssh, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Checks (cluster, then new node through the SSH key, read-only); nothing is changed, the password is ignored.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New node: name, address, second link.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Checks.</response>
    /// <response code="400">Invalid name or address.</response>
    [HttpPost("preview")]
    [ProducesResponseType(typeof(ApiResponse<NodeJoinPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeJoinPreviewDto>>> PreviewAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeJoinPreviewDto>.Ok(await join.PreviewAsync(datacenterId, request with { Password = null }, users.Current, ct)));

    /// <summary>The person compared the SSH fingerprint of the new node (<see cref="NodeJoinRequest.HostKey" />): it may be prepared, then added; audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New node and fingerprint shown.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fingerprint confirmed, now or before.</response>
    /// <response code="403">API key.</response>
    /// <response code="409">Another fingerprint is retained.</response>
    [HttpPost("host-key")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoHostKey))]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ConfirmHostKeyAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct)
    {
        await ssh.ConfirmHostAsync(datacenterId, request.Name.Trim(), request.HostKey ?? "", users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Adds the node: checks redone, then pvecm add (cluster root password on standard input) and wait for it to arrive.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New node and cluster root password.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Refusal (blocking check, operation in progress).</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> JoinAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await join.JoinAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Resumes an addition stopped after joining the cluster: same job, same number, the wait for the arrival and what follows, without
    ///     redoing pvecm add.
    ///     Audited, refusals included.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="jobId">Job of the addition.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job resumed.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">An operation is already running on the cluster.</response>
    /// <response code="422">Job that cannot be resumed (including a join that did not succeed).</response>
    [HttpPost("resume/{jobId}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ResumeAsync(string datacenterId, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await join.ResumeAsync(datacenterId, jobId, users.Current, ct)));
}
