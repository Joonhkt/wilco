using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Storage tab of the datacenter: lists read on a node to fill in "Add a storage", then "Edit" (content,
///     nodes, enabled, retention) and "Remove from Proxmox" (declaration only, data kept), refused while VM disks are on it.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/storages")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.AddClusterStorage)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class StorageEditController(IStorageEditService storages, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>What a node lists for an add field (nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="kind">lvm, lvmthin, zfs, dir, iscsi, cephfs or rbd.</param>
    /// <param name="node">Node read (empty: the first one online).</param>
    /// <param name="vg">Volume group (lvmthin).</param>
    /// <param name="portal">Portal (iscsi).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Values read.</response>
    /// <response code="400">Invalid list or parameter.</response>
    [HttpGet("scan")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StorageScanItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StorageScanItemDto>>>> ScanAsync(string datacenterId, [FromQuery] string kind,
        [FromQuery] string? node, [FromQuery] string? vg, [FromQuery] string? portal, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<StorageScanItemDto>>.Ok(await storages.ScanAsync(datacenterId, kind, node, vg, portal, ct)));

    /// <summary>Shares of an SMB server, with the username entered (POST: the password in the body; nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Server, username, password, domain.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Shares.</response>
    /// <response code="400">Invalid server, or refused by the server.</response>
    [HttpPost("cifs-shares")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StorageScanItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StorageScanItemDto>>>> CifsSharesAsync(string datacenterId, [FromBody] CifsSharesRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<StorageScanItemDto>>.Ok(await storages.CifsSharesAsync(datacenterId, request, ct)));

    /// <summary>Disabled storages (absent from the Proxmox list): the Storage tab shows them so they can be enabled again (nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Disabled storages.</response>
    [HttpGet("disabled")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<StorageSummary>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StorageSummary>>>> DisabledAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<StorageSummary>>.Ok(await storages.DisabledAsync(datacenterId, ct)));

    /// <summary>"Edit": configuration, nodes of the cluster, VMs that have a disk or an ISO on it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Configuration.</response>
    [HttpGet("{storage}/edit")]
    [ProducesResponseType(typeof(ApiResponse<StorageEditFormDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StorageEditFormDto>>> GetEditAsync(string datacenterId, string storage, CancellationToken ct) =>
        Ok(ApiResponse<StorageEditFormDto>.Ok(await storages.GetEditAsync(datacenterId, storage, ct)));

    /// <summary>"Edit": content, nodes, enabled, retention (PUT /storage/{id}, armed, audited); refused if VM disks depend on it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="request">Content, nodes (empty: all), enabled, retention.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Saved.</response>
    /// <response code="400">Request invalid or refused (VM disks on it).</response>
    /// <response code="409">Production datacenter not armed.</response>
    [HttpPut("{storage}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> EditAsync(string datacenterId, string storage, [FromBody] StorageEditRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await storages.EditAsync(datacenterId, storage, request, users.Current, ct)));

    /// <summary>"Remove from Proxmox": what will no longer be visible, and the VMs that prevent it (nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    [HttpGet("{storage}/removal")]
    [ProducesResponseType(typeof(ApiResponse<StorageRemovalDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StorageRemovalDto>>> GetRemovalAsync(string datacenterId, string storage, CancellationToken ct) =>
        Ok(ApiResponse<StorageRemovalDto>.Ok(await storages.GetRemovalAsync(datacenterId, storage, ct)));

    /// <summary>"Remove from Proxmox" (DELETE /storage/{id}, armed, audited): the declaration only, the data stays; refused if VMs use it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Removed.</response>
    /// <response code="409">VM disks on it, or production datacenter not armed.</response>
    [HttpDelete("{storage}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveAsync(string datacenterId, string storage, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await storages.RemoveAsync(datacenterId, storage, users.Current, ct)));
}
