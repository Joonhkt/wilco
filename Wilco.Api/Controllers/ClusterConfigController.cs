using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Cluster configuration from a datacenter's page: HA groups (PVE 8) or node affinity rules (PVE 9), scheduled
///     backups, datacenter options (migration, rates). Writes under arming, audited; deletion with the name typed again.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/cluster-config")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class ClusterConfigController(IClusterConfigService config, IFleecingService fleecing, ICurrentUserAccessor users) : ControllerBase
{
    // ------------------------------------------------------------------ HA

    /// <summary>HA groups (PVE 8) or node affinity rules (PVE 9), and HA resources of the datacenter.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Groups or rules.</response>
    [HttpGet("ha")]
    [ProducesResponseType(typeof(ApiResponse<HaRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HaRulesDto>>> GetHaAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<HaRulesDto>.Ok(await config.GetHaAsync(datacenterId, ct)));

    /// <summary>Creates a group (PVE 8) or a node affinity rule (PVE 9): nodes and priorities, strict, failback to the preferred node, VMs (PVE 9).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, nodes, options, VMs.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Invalid input.</response>
    /// <response code="409">The name already exists.</response>
    [HttpPost("ha")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageHaRules)]
    [ProducesResponseType(typeof(ApiResponse<HaRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HaRulesDto>>> CreateHaAsync(string datacenterId, [FromBody] HaRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<HaRulesDto>.Ok(await config.SaveHaAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Edits an HA group or rule.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Group or rule.</param>
    /// <param name="request">Nodes, options, VMs.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="404">Not found.</response>
    [HttpPut("ha/{name}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageHaRules)]
    [ProducesResponseType(typeof(ApiResponse<HaRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HaRulesDto>>> UpdateHaAsync(string datacenterId, string name, [FromBody] HaRuleRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<HaRulesDto>.Ok(await config.SaveHaAsync(datacenterId, name, request, users.Current, ct)));

    /// <summary>Deletes an HA group or rule; its name typed again (<paramref name="confirm" />).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="name">Group or rule.</param>
    /// <param name="confirm">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read again.</response>
    /// <response code="400">Name typed wrong.</response>
    [HttpDelete("ha/{name}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageHaRules)]
    [ProducesResponseType(typeof(ApiResponse<HaRulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HaRulesDto>>> DeleteHaAsync(string datacenterId, string name, [FromQuery] string? confirm, CancellationToken ct) =>
        Ok(ApiResponse<HaRulesDto>.Ok(await config.DeleteHaAsync(datacenterId, name, confirm, users.Current, ct)));

    // ------------------------------------------------------------------ Scheduled backups

    /// <summary>Scheduled backups (cluster/backup), backup storages and pools offered.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Scheduled backups.</response>
    [HttpGet("backup-jobs")]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> GetBackupJobsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.GetBackupJobsAsync(datacenterId, ct)));

    /// <summary>
    ///     Fleecing: a folder of a host (exists or not, free space, disk, subfolders), read in read-only through the SSH key of the nodes;
    ///     reading impossible (missing key, node not reached, old script): the reason in the response.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Host.</param>
    /// <param name="path">Folder (absolute); empty: /var/lib/vz.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Folder read, or the reason.</response>
    /// <response code="400">Invalid path.</response>
    /// <response code="404">Host absent from the datacenter.</response>
    [HttpGet("backup-jobs/folders")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<HostFoldersDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostFoldersDto>>> GetFoldersAsync(string datacenterId, [FromQuery] string node, [FromQuery] string? path,
        CancellationToken ct) =>
        Ok(ApiResponse<HostFoldersDto>.Ok(await fleecing.FoldersAsync(datacenterId, node, path, users.Current, ct)));

    /// <summary>Creates a scheduled backup: schedule, storage, VMs (all, list, pool), mode, compression, retention.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Scheduled backup.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List read again.</response>
    /// <response code="400">Invalid input.</response>
    /// <response code="409">The identifier already exists.</response>
    [HttpPost("backup-jobs")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> CreateBackupJobAsync(string datacenterId, [FromBody] BackupJobRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.SaveBackupJobAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Edits a scheduled backup.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Scheduled backup.</param>
    /// <param name="request">Scheduled backup.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List read again.</response>
    /// <response code="404">Not found.</response>
    [HttpPut("backup-jobs/{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> UpdateBackupJobAsync(string datacenterId, string id, [FromBody] BackupJobRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.SaveBackupJobAsync(datacenterId, id, request, users.Current, ct)));

    /// <summary>Deletes a scheduled backup; its identifier typed again (<paramref name="confirm" />).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Scheduled backup.</param>
    /// <param name="confirm">Identifier typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List read again.</response>
    /// <response code="400">Identifier typed wrong.</response>
    [HttpDelete("backup-jobs/{id}")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> DeleteBackupJobAsync(string datacenterId, string id, [FromQuery] string? confirm,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.DeleteBackupJobAsync(datacenterId, id, confirm, users.Current, ct)));

    /// <summary>Runs a scheduled backup right away: one vzdump per node with its settings and the VMs it covers.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="id">Scheduled backup.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Started; list read again.</response>
    /// <response code="404">Backup not found.</response>
    /// <response code="409">No VM to back up.</response>
    [HttpPost("backup-jobs/{id}/run")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> RunBackupJobAsync(string datacenterId, string id, CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.RunBackupJobAsync(datacenterId, id, users.Current, ct)));

    /// <summary>Planner: enables, disables, changes the storage, the schedule or the comment of scheduled backups.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Change and targeted backups.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List read again.</response>
    /// <response code="400">Invalid input (nothing is written).</response>
    /// <response code="404">A backup is not found (nothing is written).</response>
    [HttpPost("backup-jobs/changes")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ManageBackupJobs)]
    [ProducesResponseType(typeof(ApiResponse<BackupJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BackupJobsDto>>> ChangeBackupJobsAsync(string datacenterId, [FromBody] BackupJobsChangeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<BackupJobsDto>.Ok(await config.ChangeBackupJobsAsync(datacenterId, request, users.Current, ct)));

    // ------------------------------------------------------------------ Datacenter options

    /// <summary>Cluster options (datacenter.cfg, seven groups) and networks present on all online nodes.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Options.</response>
    [HttpGet("options")]
    [ProducesResponseType(typeof(ApiResponse<ClusterOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterOptionsDto>>> GetOptionsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ClusterOptionsDto>.Ok(await config.GetOptionsAsync(datacenterId, ct)));

    /// <summary>Writes a group of options: only the changed keys, "delete" for those reset to default; a migration network absent from an online node is refused.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Options.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Options read again.</response>
    /// <response code="400">Invalid input or network absent from a node.</response>
    [HttpPut("options")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageClusterOptions)]
    [ProducesResponseType(typeof(ApiResponse<ClusterOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClusterOptionsDto>>> SaveOptionsAsync(string datacenterId, [FromBody] ClusterOptionsRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClusterOptionsDto>.Ok(await config.SaveOptionsAsync(datacenterId, request, users.Current, ct)));
}
