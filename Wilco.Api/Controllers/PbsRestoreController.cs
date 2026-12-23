using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Restore" from PBS › Content: a backup of the PBS server restored by a datacenter that writes into this datastore.
///     The choices open with "VM creation" or "VM backups" (the service checks the scope: without creation, only the
///     "in place" restore is offered, through that of the VM page); the new VM requires creation on the whole datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/pbs-restore/{serverId}/{store}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class PbsRestoreController(IPbsRestoreService restore, IPbsRestoreTestService tests, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>PBS storage of the datacenter, volume, free number, nodes, machine that still holds the number of the backup.</summary>
    /// <param name="datacenterId">Datacenter that restores.</param>
    /// <param name="serverId">PBS server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="ns">Namespace (empty: root).</param>
    /// <param name="type">vm or ct.</param>
    /// <param name="id">Number of the backed up machine.</param>
    /// <param name="time">Time of the backup (Unix seconds).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices.</response>
    /// <response code="403">Neither creation on this datacenter, nor the backups of the machine.</response>
    /// <response code="404">Backup not found.</response>
    /// <response code="409">No storage of the datacenter writes into this datastore.</response>
    [HttpGet("options")]
    [Authorize(Roles = UserRoles.RestoreFromPbs)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.InDatacenter, Or = Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<PbsRestoreOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsRestoreOptionsDto>>> OptionsAsync(string datacenterId, string serverId, string store,
        [FromQuery] string? ns, [FromQuery] string type, [FromQuery] string id, [FromQuery] long time, CancellationToken ct) =>
        // Time outside what DateTimeOffset can read (milliseconds instead of seconds…): backup not found, not a 500 error.
        time is < 0 or > Wilco.Api.Proxmox.Upid.MaxUnixSeconds
            ? throw Wilco.Api.Exceptions.ApiException.Validation(string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.PbsRestore_NotFound, store, id))
            : Ok(ApiResponse<PbsRestoreOptionsDto>.Ok(await restore.GetOptionsAsync(datacenterId, serverId, store, ns, type, id,
                DateTimeOffset.FromUnixTimeSeconds(time), ct)));

    /// <summary>Restores the backup to a new machine: free number, online node not under maintenance, chosen name and storage (otherwise those of the backup).</summary>
    /// <param name="datacenterId">Datacenter that restores.</param>
    /// <param name="serverId">PBS server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="ns">Namespace (empty: root).</param>
    /// <param name="request">Storage, group, time, node, number, name, disk storage, start.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task started.</response>
    /// <response code="400">Invalid request.</response>
    /// <response code="409">Number taken, node unavailable, datacenter locked.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RestoreAsync(string datacenterId, string serverId, string store, [FromQuery] string? ns,
        [FromBody] PbsRestoreRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await restore.RestoreAsync(datacenterId, serverId, store, ns, request, users.Current, ct)));

    /// <summary>Last restore tests of the group by this datacenter, most recent first.</summary>
    /// <param name="datacenterId">Datacenter that tested.</param>
    /// <param name="serverId">PBS server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="ns">Namespace (empty: root).</param>
    /// <param name="type">vm or ct.</param>
    /// <param name="id">Number of the backed up machine.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tests.</response>
    [HttpGet("tests")]
    [Authorize(Roles = UserRoles.RestoreFromPbs)]
    [Function(Capabilities.VmBackups, Check = FunctionCheck.InDatacenter, Or = Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsRestoreTestDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsRestoreTestDto>>>> TestsAsync(string datacenterId, string serverId, string store,
        [FromQuery] string? ns, [FromQuery] string type, [FromQuery] string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<PbsRestoreTestDto>>.Ok(await tests.ListAsync(datacenterId, serverId, store, ns, type, id, ct)));

    /// <summary>
    ///     "Test the restore": the last backup of the group restored into a temporary VM at the free number, network cards
    ///     unplugged, started, observed, then stopped and deleted even on failure; one job, armed.
    /// </summary>
    /// <param name="datacenterId">Datacenter that restores.</param>
    /// <param name="serverId">PBS server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="ns">Namespace (empty: root).</param>
    /// <param name="request">Group (type and number).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">No backup, no node, number taken, test already running, datacenter locked.</response>
    [HttpPost("test")]
    [Authorize(Roles = UserRoles.CreateVm)]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> TestAsync(string datacenterId, string serverId, string store, [FromQuery] string? ns,
        [FromBody] PbsRestoreTestRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await tests.StartAsync(datacenterId, serverId, store, ns, request, users.Current, ct)));
}
