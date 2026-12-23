using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Purge according to the rule" of a storage (Storage tab of the datacenter): the Proxmox preview first, then the purge confirmed
///     by typing the name again, armed and audited. Same right as "Edit" a storage.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/storages/{storage}/purge")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.AddClusterStorage)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class StoragePurgeController(IStoragePurgeService purges, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>What the rule would remove (Proxmox dry run; nothing is deleted).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<StoragePurgePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<StoragePurgePreviewDto>>> PreviewAsync(string datacenterId, string storage, CancellationToken ct) =>
        Ok(ApiResponse<StoragePurgePreviewDto>.Ok(await purges.PreviewAsync(datacenterId, storage, ct)));

    /// <summary>Purge according to the rule, storage name typed again; one job.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="storage">Storage.</param>
    /// <param name="request">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> PurgeAsync(string datacenterId, string storage, [FromBody] StoragePurgeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await purges.PurgeAsync(datacenterId, storage, request, users.Current, ct)));
}
