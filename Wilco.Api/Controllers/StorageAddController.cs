using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>"Add a storage" (datacenter page): an NFS or a PBS for the whole cluster, access checked on each node.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/storages")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.AddClusterStorage)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class StorageAddController(IStorageAddService storages, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Shares offered by an NFS server, seen from a node of the cluster (nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="server">NFS server (name or IPv4).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Shares.</response>
    /// <response code="400">Invalid server.</response>
    [HttpGet("nfs-exports")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<NfsExportDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<NfsExportDto>>>> GetNfsExportsAsync(string datacenterId, [FromQuery] string server,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<NfsExportDto>>.Ok(await storages.NfsExportsAsync(datacenterId, server, ct)));

    /// <summary>Certificate fingerprint of a PBS: pinned in wilco, otherwise read on the server (nothing is changed).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="server">PBS server (name or IPv4).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fingerprint, or the reason it is missing.</response>
    /// <response code="400">Invalid server.</response>
    [HttpGet("pbs-fingerprint")]
    [ProducesResponseType(typeof(ApiResponse<StorageFingerprintDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StorageFingerprintDto>>> GetPbsFingerprintAsync(string datacenterId, [FromQuery] string server,
        CancellationToken ct) =>
        Ok(ApiResponse<StorageFingerprintDto>.Ok(await storages.PbsFingerprintAsync(datacenterId, server, ct)));

    /// <summary>
    ///     Adds an NFS or a PBS to the whole cluster (POST /storage, armed, audited without the password), then checks access to it on each
    ///     node. One job.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Type, name, server, then share and contents (NFS) or datastore, account and fingerprint (PBS).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid request (name already taken, server, share, account…).</response>
    /// <response code="409">No node online, or production datacenter not armed.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> AddAsync(string datacenterId, [FromBody] StorageAddRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await storages.AddAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Adds a PBS encrypted with a key that Proxmox generates: the key comes back in this response only (never logged nor audited),
    ///     then the job checks access on each node. Answer lost: the same request, sent again by the same person within "stockage.ajout.cle", gives
    ///     the key back and adds nothing.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">As for a PBS, "Generate a key" encryption, optional master key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Storage created, key returned, check job started.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="409">No node online, or production datacenter not armed.</response>
    [HttpPost("encrypted")]
    [EnableRateLimiting("strict")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(ApiResponse<StorageAddResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StorageAddResultDto>>> AddWithKeyAsync(string datacenterId, [FromBody] StorageAddRequest request, CancellationToken ct) =>
        Ok(ApiResponse<StorageAddResultDto>.Ok(await storages.AddWithKeyAsync(datacenterId, request, users.Current, ct)));
}
