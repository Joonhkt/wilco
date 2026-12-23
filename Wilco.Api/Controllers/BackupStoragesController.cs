using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Backup storages of a datacenter: choices of the default backup (datacenter form).</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/backup-storages")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.InDatacenter)]
public sealed class BackupStoragesController(IPbsWriterService writers, IInfraScope scope) : ControllerBase
{
    /// <summary>
    ///     Active storages that accept backups ("backup" content), PBS first, with the nodes where they are available and, for
    ///     a PBS storage, its datastore and its namespace.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Storages.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterBackupStorageDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterBackupStorageDto>>>> GetAsync(string datacenterId, CancellationToken ct)
    {
        var storages = await writers.GetBackupStoragesAsync(datacenterId, ct);
        // A member node only reads the nodes of its scope (and the hosts of its VMs).
        var mask = await scope.TextMaskAsync(datacenterId, ct);
        if (!mask.IsEmpty)
            storages = [.. storages.Select(s => s with { Nodes = [.. s.Nodes.Where(n => !mask.Names(n))], MissingOn = [.. s.MissingOn.Where(n => !mask.Names(n))] })];
        return Ok(ApiResponse<IReadOnlyList<DatacenterBackupStorageDto>>.Ok(storages));
    }
}
