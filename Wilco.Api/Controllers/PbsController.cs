using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     Proxmox Backup Server servers: configuration (like datacenters) and operation. A PBS server serves several datacenters:
///     reading and operating it are granted on "all" only.
/// </summary>
[ApiController]
[Route("api/pbs")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadPbs)]
[Function(Capabilities.Pbs, Check = FunctionCheck.Pbs)]
public sealed class PbsController(IPbsServerService servers, IPbsService pbs, IPbsHostService host, IJobRunner jobs, ICurrentUserAccessor users,
    IPbsScope reach, IAccessContext access) : ControllerBase
{
    /// <summary>Namespace outside the person's PBS scope: unknown to them (404), like a datastore that does not exist.</summary>
    private async Task NamespaceAsync(string id, string store, string? ns, CancellationToken ct)
    {
        if (!(await reach.ReachAsync(Capabilities.Pbs, ct)).CoversNamespace(id, store, ns))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_DatastoreNotFound,
                string.IsNullOrEmpty(ns) ? store : $"{store}/{ns}", (await servers.GetAsync(id, users.Current, ct)).Name));
    }

    /// <summary>Configured PBS servers (without secret).</summary>
    /// <response code="200">Servers.</response>
    [HttpGet]
    [Function(Capabilities.Pbs, Check = FunctionCheck.AnyPbs)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterDto>>.Ok(await servers.GetAllAsync(users.Current, ct)));

    /// <summary>One PBS server.</summary>
    /// <response code="200">Server.</response>
    [HttpGet("{id}")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterDto>.Ok(await servers.GetAsync(id, users.Current, ct)));

    /// <summary>Adds a PBS server (connection tested before saving).</summary>
    /// <response code="201">Created.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status201Created)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> CreateAsync([FromBody] DatacenterUpsertRequest request, CancellationToken ct)
    {
        var created = await servers.CreateAsync(request, users.Current, ct);
        return Created($"/api/pbs/{created.Id}", ApiResponse<DatacenterDto>.Ok(created));
    }

    /// <summary>Changes a PBS server (empty secret = kept).</summary>
    /// <response code="200">Changed.</response>
    [HttpPut("{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> UpdateAsync(string id, [FromBody] DatacenterUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DatacenterDto>.Ok(await servers.UpdateAsync(id, request, users.Current, ct)));

    /// <summary>"Allow the automatic tasks" on a PBS server just added: until then, wilco does nothing there by itself. The accounts of the people first.</summary>
    /// <response code="200">Allowed (nothing left to allow: unchanged).</response>
    [NotByToken]
    [HttpPost("{id}/automatic-tasks")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<DatacenterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DatacenterDto>>> AllowAutomaticTasksAsync(string id, [FromServices] IProxmoxIdentityTrigger identities, CancellationToken ct)
    {
        var allowed = await servers.AllowAutomaticTasksAsync(id, users.Current, ct);
        identities.Trigger(users.Current.Email);
        return Ok(ApiResponse<DatacenterDto>.Ok(allowed));
    }

    /// <summary>Deletes a PBS server from the application.</summary>
    /// <response code="200">Deleted.</response>
    [HttpDelete("{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await servers.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tests a PBS configuration without saving it.</summary>
    /// <response code="200">Result.</response>
    [HttpPost("test")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<ConnectionTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnectionTestResult>>> TestAsync([FromBody] ConnectionTestRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ConnectionTestResult>.Ok(await servers.TestConnectionAsync(request, users.Current, ct)));

    /// <summary>4-digit code to copy in order to arm a production PBS server.</summary>
    /// <response code="200">Code.</response>
    [NotByToken]
    [HttpPost("{id}/arming/challenge")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<ArmingChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingChallengeDto>>> ArmingChallengeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ArmingChallengeDto>.Ok(await servers.ArmingChallengeAsync(id, users.Current, ct)));

    /// <summary>Arms a production PBS server for the caller, with the copied code.</summary>
    /// <response code="200">Arming state.</response>
    /// <response code="400">Code missing, wrong or expired.</response>
    [NotByToken]
    [HttpPost("{id}/arming")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> ArmAsync(string id, [FromBody] ArmRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await servers.ArmAsync(id, users.Current, request, ct)));

    /// <summary>Disarms a PBS server.</summary>
    /// <response code="200">Arming state.</response>
    [HttpDelete("{id}/arming")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> DisarmAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await servers.DisarmAsync(id, users.Current, ct)));

    /// <summary>State of all PBS servers (an unreachable server appears in error).</summary>
    /// <response code="200">States.</response>
    [HttpGet("overview")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.Role)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsOverviewDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsOverviewDto>>>> GetOverviewsAsync([FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<IReadOnlyList<PbsOverviewDto>>.Ok(await pbs.GetOverviewsAsync(users.Current, refresh, ct)));

    /// <summary>State of a server: datastores, last GC, scheduled jobs.</summary>
    /// <response code="200">State.</response>
    [HttpGet("{id}/overview")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.InPbs)]
    [ProducesResponseType(typeof(ApiResponse<PbsOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsOverviewDto>>> GetOverviewAsync(string id, [FromQuery] bool refresh = false,
        CancellationToken ct = default) =>
        Ok(ApiResponse<PbsOverviewDto>.Ok(PbsService.Within(await reach.ReachAsync(Capabilities.Pbs, ct), await pbs.GetOverviewAsync(id, users.Current, refresh, ct))));

    /// <summary>Pending apt packages of the server, its version and kernel (Reports › Updates).</summary>
    /// <response code="200">Updates (unreadable list: its reason).</response>
    [HttpGet("{id}/updates")]
    [ProducesResponseType(typeof(ApiResponse<PbsUpdatesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsUpdatesDto>>> GetUpdatesAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PbsUpdatesDto>.Ok(await pbs.GetUpdatesAsync(id, ct)));

    /// <summary>
    ///     History of the server over 24 h (CPU, RAM, network, disk: averages of nodes/localhost/rrd) and usage of each datastore over
    ///     30 days (admin/datastore/{store}/rrd). Read-only; a refused reading leaves its part empty.
    /// </summary>
    /// <param name="id">PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">History.</response>
    [HttpGet("{id}/history")]
    [ProducesResponseType(typeof(ApiResponse<PbsHistoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsHistoryDto>>> GetHistoryAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PbsHistoryDto>.Ok(await pbs.GetHistoryAsync(id, ct)));

    /// <summary>
    ///     Effective rights of the server's token (PBS GET /access/permissions) compared with what the application needs, with the
    ///     commands that grant what is missing, to the token and to its user.
    /// </summary>
    /// <param name="id">Server.</param>
    /// <param name="refresh">Read the rights again instead of reusing the last diagnosis.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Diagnosis.</response>
    [HttpGet("{id}/access")]
    [ProducesResponseType(typeof(ApiResponse<PbsAccessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsAccessDto>>> GetAccessAsync(string id, [FromQuery] bool refresh, CancellationToken ct) =>
        Ok(ApiResponse<PbsAccessDto>.Ok(await pbs.GetAccessAsync(id, refresh, ct)));

    /// <summary>Raw backup groups of a namespace of a datastore (vm/100, ct/200...).</summary>
    /// <param name="id">Server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="ns">Namespace (empty: root).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Groups.</response>
    /// <response code="400">Invalid datastore or namespace.</response>
    [HttpGet("{id}/datastores/{store}/groups")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.InPbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsGroupDto>>>> GetGroupsAsync(string id, string store, [FromQuery] string? ns,
        CancellationToken ct)
    {
        await NamespaceAsync(id, store, ns, ct);
        return Ok(ApiResponse<IReadOnlyList<PbsGroupDto>>.Ok(await pbs.GetGroupsAsync(id, store, ns, ct)));
    }

    /// <summary>
    ///     Content of a datastore: groups of all namespaces, with the datacenter VM that matches them (namespace and PVE storage
    ///     writing into it to settle VMID collisions), inconsistent owners and the latest vzdump failures.
    /// </summary>
    /// <param name="id">Server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="refresh">Read again instead of reusing the content kept for a few minutes.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Content.</response>
    [HttpGet("{id}/datastores/{store}/content")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.InPbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<PbsDatastoreContentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsDatastoreContentDto>>> GetContentAsync(string id, string store, [FromQuery] bool refresh,
        CancellationToken ct) =>
        Ok(ApiResponse<PbsDatastoreContentDto>.Ok(PbsService.Linkable(AccessScope.Of(access.Current?.Grants ?? [], Capabilities.Infrastructure),
            PbsService.Within(await reach.ReachAsync(Capabilities.Pbs, ct), id, store, await pbs.GetContentAsync(id, store, refresh, ct)))));

    /// <summary>Snapshots of a group.</summary>
    /// <param name="id">Server.</param>
    /// <param name="store">Datastore.</param>
    /// <param name="type">vm, ct or host.</param>
    /// <param name="backupId">Group identifier (VMID, host name).</param>
    /// <param name="ns">Namespace of the group (empty: root).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Snapshots, most recent first.</response>
    [HttpGet("{id}/datastores/{store}/snapshots")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.InPbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsSnapshotDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsSnapshotDto>>>> GetSnapshotsAsync(string id, string store, [FromQuery] string type,
        [FromQuery] string backupId, [FromQuery] string? ns, CancellationToken ct)
    {
        await NamespaceAsync(id, store, ns, ct);
        return Ok(ApiResponse<IReadOnlyList<PbsSnapshotDto>>.Ok(await pbs.GetSnapshotsAsync(id, store, ns, type, backupId, ct)));
    }

    /// <summary>
    ///     PBS backups of a VM seen from PBS: for each PBS storage of its datacenter, the group, its namespace, its owner
    ///     (inconsistent: the next backups will fail) and the other datacenters that write there with the same VMID.
    /// </summary>
    /// <response code="200">Groups of the VM.</response>
    [HttpGet("~/api/datacenters/{datacenterId}/guests/{vmId:int}/pbs-backups")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<GuestPbsBackupsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestPbsBackupsDto>>> GetGuestBackupsAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestPbsBackupsDto>.Ok(await pbs.GetGuestBackupsAsync(datacenterId, vmId, ct)));

    /// <summary>Recent tasks of the server (number set in Settings; without Sys.Audit, only those of the token).</summary>
    /// <response code="200">Tasks.</response>
    [HttpGet("{id}/tasks")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<TaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<TaskDto>>>> GetTasksAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<TaskDto>>.Ok(await jobs.LinkTasksAsync(await pbs.GetTasksAsync(id, ct), ct)));

    /// <summary>Restarts or shuts down the PBS server (arming, audit).</summary>
    /// <response code="200">Command accepted.</response>
    [HttpPost("{id}/power")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> PowerAsync(string id, [FromBody] PbsPowerRequest request, CancellationToken ct)
    {
        await host.PowerAsync(id, request.Command, users.Current, ct);
        return Ok(ApiResponse<OperationResult>.Ok(new OperationResult()));
    }

    /// <summary>Updates the packages of the PBS server through the SSH key: one job (arming, audit).</summary>
    /// <response code="200">Job started.</response>
    [HttpPost("{id}/upgrade")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpgradeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(new OperationResult { Job = await host.UpgradeAsync(id, users.Current, ct) }));

    /// <summary>Starts a garbage collection on a datastore.</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("{id}/datastores/{store}/gc")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> GarbageCollectAsync(string id, string store, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.GarbageCollectAsync(id, store, users.Current, ct)));

    /// <summary>
    ///     Operation on checked groups of a datastore: delete (group or number of groups typed again, no protected backup),
    ///     verify, give back to the expected owner, protect or unprotect. One job, one step per group; PBS armed.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong confirmation, invalid group or operation.</response>
    /// <response code="404">Group not found.</response>
    /// <response code="409">Group that does not lend itself to it (protected backup…), or PBS not armed.</response>
    [HttpPost("{id}/datastores/{store}/groups/run")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RunGroupsAsync(string id, string store, [FromBody] PbsGroupsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await pbs.RunGroupsAsync(id, store, request, users.Current, ct)));

    /// <summary>
    ///     Operation on a backup of a group: delete (group typed again, not protected), protect, unprotect, change the note;
    ///     PBS armed.
    /// </summary>
    /// <response code="200">Done.</response>
    /// <response code="400">Wrong confirmation, invalid note.</response>
    /// <response code="404">Backup not found.</response>
    /// <response code="409">Protected backup, or PBS not armed.</response>
    [HttpPost("{id}/datastores/{store}/snapshots/run")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.InPbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RunSnapshotAsync(string id, string store, [FromBody] PbsSnapshotRequest request,
        CancellationToken ct)
    {
        await pbs.RunSnapshotAsync(id, store, request, users.Current, ct);
        return Ok(ApiResponse<OperationResult>.Ok(new OperationResult()));
    }

    /// <summary>Simulates "Prune": backups the active prune jobs would remove, estimated space reclaimed; nothing is written.</summary>
    /// <response code="200">Simulation.</response>
    [HttpGet("{id}/datastores/{store}/prune/simulation")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<PbsPruneSimulationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsPruneSimulationDto>>> SimulatePruneAsync(string id, string store, CancellationToken ct) =>
        Ok(ApiResponse<PbsPruneSimulationDto>.Ok(await pbs.SimulatePruneAsync(id, store, users.Current, ct)));

    /// <summary>Runs the datastore's scheduled prunes right away (their retention); PBS armed.</summary>
    /// <response code="200">Prunes started (the first task followed).</response>
    /// <response code="409">No scheduled prune on this datastore, or PBS not armed.</response>
    [HttpPost("{id}/datastores/{store}/prune")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> PruneAsync(string id, string store, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.PruneAsync(id, store, users.Current, ct)));

    /// <summary>Ctrl+K palette: PBS storages of the datacenters and backup groups of the last contents read.</summary>
    /// <response code="200">Entries.</response>
    [HttpGet("search")]
    [Function(Capabilities.Pbs, Check = FunctionCheck.Role)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsSearchItemDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsSearchItemDto>>>> SearchAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<PbsSearchItemDto>>.Ok(await pbs.SearchAsync(users.Current, ct)));

    /// <summary>Starts a verification of a datastore.</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("{id}/datastores/{store}/verify")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> VerifyAsync(string id, string store, [FromBody] PbsDatastoreActionRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.VerifyAsync(id, store, request, users.Current, ct)));

    // --- PBS configuration: Jobs and Datastores tabs ---

    /// <summary>Jobs, remotes, datastores and disks of the PBS; an unreadable part carries its reason.</summary>
    /// <response code="200">Configuration.</response>
    [HttpGet("{id}/config")]
    [ProducesResponseType(typeof(ApiResponse<PbsConfigDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsConfigDto>>> GetConfigAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<PbsConfigDto>.Ok(await pbs.GetConfigAsync(id, ct)));

    /// <summary>Creates or changes a sync, prune or verification job; PBS armed.</summary>
    /// <response code="200">Saved.</response>
    /// <response code="400">Request refused (name, schedule, remote, "remove what has disappeared" box without the job name).</response>
    [HttpPost("{id}/jobs")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SaveJobAsync(string id, [FromBody] PbsJobRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.SaveJobAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a PBS job; PBS armed.</summary>
    /// <response code="200">Deleted.</response>
    [HttpPost("{id}/jobs/{kind}/{jobId}/delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.DeleteJobAsync(id, kind, jobId, users.Current, ct)));

    /// <summary>Runs a job right away (verification, prune, sync); PBS armed, audited under the code of the action.</summary>
    /// <response code="200">Task started.</response>
    [HttpPost("{id}/jobs/{kind}/{jobId}/run")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RunJobAsync(string id, PbsJobKind kind, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.RunJobAsync(id, PbsConfigRules.Type(kind), jobId, users.Current, ct)));

    /// <summary>Preview of a prune job not saved yet; nothing is written.</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("{id}/jobs/prune-preview")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs)]
    [ProducesResponseType(typeof(ApiResponse<PbsPruneSimulationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsPruneSimulationDto>>> PreviewPruneJobAsync(string id, [FromBody] PbsPrunePreviewRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PbsPruneSimulationDto>.Ok(await pbs.PreviewPruneJobAsync(id, request, users.Current, ct)));

    /// <summary>Certificate fingerprint of a remote PBS, read by wilco (nothing is written).</summary>
    /// <response code="200">Fingerprint, or the reason why the reading failed.</response>
    [HttpGet("{id}/remotes/fingerprint")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<PbsRemoteFingerprintDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PbsRemoteFingerprintDto>>> GetRemoteFingerprintAsync(string id, [FromQuery] string host, [FromQuery] int? port,
        CancellationToken ct) =>
        Ok(ApiResponse<PbsRemoteFingerprintDto>.Ok(await pbs.ReadRemoteFingerprintAsync(id, host, port, ct)));

    /// <summary>Adds a remote (its secret is never returned or audited); PBS armed.</summary>
    /// <response code="200">Added.</response>
    [HttpPost("{id}/remotes")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AddRemoteAsync(string id, [FromBody] PbsRemoteRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.AddRemoteAsync(id, request, users.Current, ct)));

    /// <summary>Removes a remote, refused as long as a sync job uses it; PBS armed.</summary>
    /// <response code="200">Removed.</response>
    [HttpPost("{id}/remotes/{name}/delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteRemoteAsync(string id, string name, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.DeleteRemoteAsync(id, name, users.Current, ct)));

    /// <summary>Sync to or from another PBS known to wilco: reading account and token on the source, remote and job on the target; both PBS armed.</summary>
    /// <response code="200">Sync in place.</response>
    /// <response code="400">Same server, datastore absent, invalid job, job name not typed again.</response>
    /// <response code="409">PBS not armed, token rights missing, configuration unreadable.</response>
    [HttpPost("{id}/sync-pairs")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateSyncPairAsync(string id, [FromBody] PbsSyncPairRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.CreateSyncPairAsync(id, request, users.Current, ct)));

    /// <summary>Last runs of a sync job: start, duration, outcome, volume copied.</summary>
    /// <response code="200">Runs, most recent first.</response>
    [HttpGet("{id}/jobs/sync/{jobId}/runs")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<PbsSyncRunDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<PbsSyncRunDto>>>> GetSyncRunsAsync(string id, string jobId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<PbsSyncRunDto>>.Ok(await pbs.GetSyncRunsAsync(id, jobId, ct)));

    /// <summary>Creates a datastore in an existing folder or on a free disk that gets formatted (disk name typed again); one job, PBS armed.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Disk not free, partitions, name not typed again, system folder…</response>
    [HttpPost("{id}/datastores")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateDatastoreAsync(string id, [FromBody] PbsDatastoreRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.CreateDatastoreAsync(id, request, users.Current, ct)));

    /// <summary>Creates a namespace in a datastore; PBS armed.</summary>
    /// <response code="200">Created.</response>
    [HttpPost("{id}/datastores/{store}/namespaces")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Pbs, StoreRoute = "store")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateNamespaceAsync(string id, string store, [FromBody] PbsNamespaceRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await pbs.CreateNamespaceAsync(id, store, request, users.Current, ct)));
}
