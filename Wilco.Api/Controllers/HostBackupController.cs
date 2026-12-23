using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Backup of a host's configuration to PBS (card on the node page): copies read in PBS, "Back up now"
///     (exempt from arming through the allow list, like a VM backup) and restore placed alongside on the node (arming required, refusal audited).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/nodes/{node}/host-backup")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class HostBackupController(IHostBackupService backups, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Where the copies go, those on PBS, the grid of the last nights and what prevents backing up.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State of the host backup.</response>
    [HttpGet]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<HostBackupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostBackupDto>>> GetAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<HostBackupDto>.Ok(await backups.GetAsync(datacenterId, node, ct)));

    /// <summary>Backs up the host's configuration right away; audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Copy made; state read again.</response>
    /// <response code="409">No default PBS, PBS not declared, node not joined through the SSH key or node script too old.</response>
    /// <response code="502">The node or PBS refused the backup.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.BackupHosts)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<HostBackupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostBackupDto>>> BackupAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<HostBackupDto>.Ok(await backups.BackupAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Places a copy alongside on the node (/root/restauration-jj-mm-hhmm), never over it: arming, audit.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Copy and what is taken back.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Copy placed: the folder and the commands to compare.</response>
    /// <response code="400">Nothing to take back, or copy absent.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="502">The node or PBS refused the restore (folder already there…).</response>
    [HttpPost("restore")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.RestoreHosts)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<HostRestoreResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostRestoreResultDto>>> RestoreAsync(string datacenterId, string node, [FromBody] HostRestoreRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<HostRestoreResultDto>.Ok(await backups.RestoreAsync(datacenterId, node, request, users.Current, ct)));
}
