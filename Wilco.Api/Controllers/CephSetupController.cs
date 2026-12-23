using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>"Configure Ceph" tool (installation, initialization, monitors, managers, OSDs) and actions on an OSD of the Ceph page.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/ceph")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class CephSetupController(ICephSetupService setup, ICurrentUserAccessor users, IDiskEncryptionService encryption, IInventoryService inventory)
    : ControllerBase
{
    /// <summary>
    ///     Encryption of each OSD: Ceph (dm-crypt, read in the Proxmox disk list) and hardware (SED) of its disk, read through
    ///     the SSH key (read-only). Without Ceph: empty; unreadable node: its reason in Errors.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">OSDs and their encryption (nothing is modified).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("encryption")]
    [ProducesResponseType(typeof(ApiResponse<CephEncryptionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephEncryptionDto>>> GetEncryptionAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephEncryptionDto>.Ok(await encryption.CephAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct)));

    /// <summary>Nodes, state of Ceph on each (absent, installed, initialized, ready), roles in place, free disks and choices proposed by default.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan (nothing is modified).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("setup")]
    [ProducesResponseType(typeof(ApiResponse<CephSetupPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephSetupPlanDto>>> GetPlanAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephSetupPlanDto>.Ok(await setup.PlanAsync(datacenterId, ct)));

    /// <summary>
    ///     "Configure Ceph": request validated again against the plan read again, then a job (install through the Proxmox terminal, initialize,
    ///     monitors, managers, OSDs, pool). Writes armed and audited, tasks tracked.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Nodes where to install, network, monitors, managers and disks.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid request (nothing to do, node or disk that no longer fits, network, missing monitor).</response>
    /// <response code="409">Configure Ceph already in progress, or production datacenter not armed.</response>
    [HttpPost("setup")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync(string datacenterId, [FromBody] CephSetupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.StartAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Window of an action on an OSD: disk that "Recreate" will use, Ceph health, reason of a refusal, action already in progress.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read (nothing is modified).</response>
    /// <response code="404">Unknown OSD.</response>
    [HttpGet("osds/{osdId:int}")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<CephOsdActionInfoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephOsdActionInfoDto>>> GetOsdAsync(string datacenterId, int osdId, CancellationToken ct) =>
        Ok(ApiResponse<CephOsdActionInfoDto>.Ok(await setup.OsdInfoAsync(datacenterId, osdId, ct)));

    /// <summary>"Reboot" an OSD: noout set, restart (OSD expected back), noout removed (always attempted).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Action on an OSD already in progress, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/restart")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RestartOsdAsync(string datacenterId, int osdId, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.RestartOsdAsync(datacenterId, osdId, users.Current, ignoreConsistency, ct)));

    /// <summary>"Stop" a running OSD: refused if Ceph says stopping is not safe (cmd-safety).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Action on an OSD already in progress, refusal from Ceph, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/stop")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StopOsdAsync(string datacenterId, int osdId, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.StopOsdAsync(datacenterId, osdId, users.Current, ignoreConsistency, ct)));

    /// <summary>"Start" a stopped OSD: systemd block lifted, start, return expected.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Action on an OSD already in progress, refusal from Ceph, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/start")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartOsdAsync(string datacenterId, int osdId, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.StartOsdAsync(datacenterId, osdId, users.Current, ignoreConsistency, ct)));

    /// <summary>"Take out" an OSD (out): it stays running, Ceph copies its data elsewhere; refused if a pool would drop below its min_size.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Action on an OSD already in progress, already out, pool below its min_size, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/out")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> OutOsdAsync(string datacenterId, int osdId, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.OutOsdAsync(datacenterId, osdId, users.Current, ignoreConsistency, ct)));

    /// <summary>"Enable" an OSD that is out back into the cluster (in).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Action on an OSD already in progress, OSD already in the cluster, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/in")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node, OsdRoute = "osdId")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> InOsdAsync(string datacenterId, int osdId, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.InOsdAsync(datacenterId, osdId, users.Current, ignoreConsistency, ct)));

    /// <summary>
    ///     "Make room": space alerts, pools (usage, RBD images, trash, old snapshots), monitors (database, disk) read
    ///     through the SSH key, and actions proposed with their risk. Nothing is modified.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node from which the window opens: its monitor first.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Diagnosis (nothing is modified).</response>
    /// <response code="409">Ceph unreadable.</response>
    [HttpGet("cleanup")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephCleanupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephCleanupDto>>> GetCleanupAsync(string datacenterId, [FromQuery] string? node, CancellationToken ct) =>
        Ok(ApiResponse<CephCleanupDto>.Ok(await setup.CleanupAsync(datacenterId, node, ct)));

    /// <summary>"Clean up": checked actions validated again against Ceph read again, armed, then a job (one step per action, Ceph read again at the end).
    /// Audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Identifiers of the checked actions.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Action no longer proposed as such, Ceph operation in progress, Ceph not healthy (rebalancing), or datacenter not armed.</response>
    [HttpPost("cleanup")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartCleanupAsync(string datacenterId, [FromBody] CephCleanupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.StartCleanupAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Stopped Ceph services (OSD "down", monitor out of quorum) and their classified cause (systemd state, log), read through the maintenance
    ///     SSH key in read-only; the cause stays empty when the key cannot read (the reason is given).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Stopped services (nothing is modified).</response>
    [HttpGet("failures")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephFailuresDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephFailuresDto>>> GetFailuresAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephFailuresDto>.Ok(await setup.FailuresAsync(datacenterId, ct)));

    /// <summary>
    ///     "Unblock and restart" a stopped OSD, or "Restart the monitor" out of quorum (no. 32·61): monitor quorum expected, reset-failed
    ///     and restart through the SSH key, return expected, then recovery followed until HEALTH_OK. One job; armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="service">Service: "osd.4", "mon.pve-demo3".</param>
    /// <param name="ignoreConsistency">Explicit decision to proceed despite the consistency mismatches (recorded in the audit).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">It is not an OSD or a monitor.</response>
    /// <response code="409">Not down, cause that unblocking does not fix (missing disk, key refused), SSH key not ready, Ceph operation in progress, or production datacenter not armed.</response>
    [HttpPost("services/{service}/unblock")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> UnblockAsync(string datacenterId, string service, [FromQuery] bool ignoreConsistency, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.UnblockAsync(datacenterId, service, users.Current, ignoreConsistency, ct)));

    /// <summary>
    ///     "Clean up the alerts" (no. 32·91), read-only: the recent crashes of Ceph daemons not yet archived (maintenance SSH key),
    ///     and the alerts that will remain afterwards, with their reason.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Crashes and alerts (nothing is modified); <c>Blocked</c> says why cleaning up is not possible.</response>
    [HttpGet("alerts")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephAlertsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephAlertsDto>>> GetAlertsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephAlertsDto>.Ok(await setup.AlertsAsync(datacenterId, ct)));

    /// <summary>
    ///     "Clean up the alerts" (no. 32·91): archives the recent crashes that the window showed (<c>ceph crash archive</c>, maintenance SSH
    ///     key); an alert that is still active is never touched. Armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Identifiers of the crashes shown.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Archived crashes and remaining alerts.</response>
    /// <response code="409">Nothing to clean up, list changed, SSH key not ready, Ceph operation in progress, or production datacenter not armed.</response>
    [HttpPost("alerts/clean")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephAlertsCleanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephAlertsCleanDto>>> CleanAlertsAsync(string datacenterId, [FromBody] CephAlertsCleanRequest request, CancellationToken ct) =>
        Ok(ApiResponse<CephAlertsCleanDto>.Ok(await setup.CleanAlertsAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Consistency check of Ceph (no. 32·71), read-only: the monmap against ceph.conf ([mon.X] sections, mon_host), the folders of
    ///     /var/lib/ceph and the services of the nodes (SSH key), each mismatch with its proposed repair.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Mismatches read (nothing is modified).</response>
    [HttpGet("consistency")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephConsistencyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephConsistencyDto>>> GetConsistencyAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephConsistencyDto>.Ok(await setup.ConsistencyAsync(datacenterId, ct)));

    /// <summary>
    ///     Repair a consistency mismatch (no. 32·71): ceph.conf rewritten without the leftover (the old one kept on the node), folder set aside,
    ///     monitor removed from the monmap then recreated (quorum checked first) or manager restarted. The mismatch is read and checked again. One job; armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Identifier of the mismatch ("conf", "mon-stopped:pve-demo3"…).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Mismatch gone, repair impossible (quorum, SSH key not ready), Ceph operation in progress, or production datacenter not armed.</response>
    [HttpPost("consistency/repair")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RepairAsync(string datacenterId, [FromBody] CephRepairRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.RepairAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     "Ceph sites": site of each node (CRUSH map, through the maintenance SSH key), then pool copies spread across sites
    ///     (rule created, rule and copies of each pool). One job; writes armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Site of each node, distribution of the pools, 4 copies (two sites).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid request (site name, node without a site, too few nodes per site, nothing to change).</response>
    /// <response code="409">Ceph operation already in progress, missing SSH key, or production datacenter not armed.</response>
    [HttpPost("sites")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> SitesAsync(string datacenterId, [FromBody] CephSitesRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.SitesAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     "Add disks": free disks of several nodes, one OSD each (class, encryption), created one by one through the maintenance
    ///     SSH key (otherwise manual step), each expected up and in; stops at the first failure. One job; writes armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Disks, class and encryption.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid request (no disk, disk no longer free, unknown class).</response>
    /// <response code="409">Ceph not healthy or paused, Ceph operation already in progress, or production datacenter not armed.</response>
    [HttpPost("osds")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> AddOsdsAsync(string datacenterId, [FromBody] CephOsdBatchRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.AddOsdsAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     "Align" a node whose Ceph is behind (no. 32·81): noout, Ceph packages of the node through the maintenance SSH key, then monitor,
    ///     manager and OSDs restarted one by one (each expected back, PGs healthy), noout removed, version checked. One job; writes armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Node that is behind.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Node not behind (or unknown).</response>
    /// <response code="409">Ceph not healthy, monitor out of quorum, missing SSH key, Ceph operation already in progress, or production datacenter not armed.</response>
    [HttpPost("align")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> AlignAsync(string datacenterId, [FromBody] CephAlignRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.AlignAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     "Restart Ceph on a node": daemons of the node in order (monitor, manager, OSD, MDS), what Ceph answers to "can it stop
    ///     now?" for each family, standby MDS, reasons of a refusal. Nothing is modified.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan read (nothing is modified).</response>
    /// <response code="400">Invalid node name.</response>
    [HttpGet("restart-plan")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephRestartPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephRestartPlanDto>>> RestartPlanAsync(string datacenterId, [FromQuery] string node, CancellationToken ct) =>
        Ok(ApiResponse<CephRestartPlanDto>.Ok(await setup.RestartPlanAsync(datacenterId, node, ct)));

    /// <summary>
    ///     "Restart Ceph on a node" (no. 32·13): noout, then each daemon restarted on its own, only when Ceph accepts that it stops
    ///     (ok-to-stop), the active MDS first handed over to a standby, each expected back with healthy PGs, noout removed, check. One job, armed and audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid node name.</response>
    /// <response code="409">Ceph not healthy, monitor out of quorum, no daemon, missing SSH key, safe stop not verified, Ceph operation or maintenance in progress, or production datacenter not armed.</response>
    [HttpPost("restart")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RestartNodeAsync(string datacenterId, [FromBody] CephRestartRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.RestartNodeAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Recreate" an OSD: name typed again, Ceph healthy, then out, wait until "emptied", stop, removal (disk wiped), creation, start.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="request">OSD name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong name typed again.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Ceph not healthy, disk not found or shared, action already in progress, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/recreate")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RecreateOsdAsync(string datacenterId, int osdId, [FromBody] CephOsdRecreateRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.RecreateOsdAsync(datacenterId, osdId, request, users.Current, ct)));

    /// <summary>"Remove" an OSD: name typed again, Ceph healthy and room, then out, wait until "emptied", stop, removal (disk wiped).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="osdId">OSD number.</param>
    /// <param name="request">OSD name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong name typed again.</response>
    /// <response code="404">Unknown OSD.</response>
    /// <response code="409">Ceph not healthy, not enough room, action already in progress, or production datacenter not armed.</response>
    [HttpPost("osds/{osdId:int}/remove")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> RemoveOsdAsync(string datacenterId, int osdId, [FromBody] CephOsdRemoveRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.RemoveOsdAsync(datacenterId, osdId, request, users.Current, ct)));

    /// <summary>"Wipe" window of an orphan OSD (node page): ceph-… LVM group to delete, reasons of a refusal, ongoing operation.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="disk">Whole disk ("sdd").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State read (nothing is modified).</response>
    /// <response code="400">Invalid disk.</response>
    /// <response code="404">Unknown node or disk.</response>
    [HttpGet("orphans/{node}/{disk}")]
    [ProducesResponseType(typeof(ApiResponse<CephOrphanInfoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephOrphanInfoDto>>> GetOrphanAsync(string datacenterId, string node, string disk, CancellationToken ct) =>
        Ok(ApiResponse<CephOrphanInfoDto>.Ok(await setup.OrphanInfoAsync(datacenterId, node, disk, ct)));

    /// <summary>
    ///     "Wipe" the disk of an orphan OSD: disk name typed again, Ceph group carried by this disk alone, OSD absent from the cluster, then
    ///     DELETE disks/lvm/{vg}?cleanup-disks=1. Armed, audited write, tracked task.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="disk">Whole disk ("sdd").</param>
    /// <param name="request">Disk name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid disk or wrong name typed again.</response>
    /// <response code="404">Unknown node or disk.</response>
    /// <response code="409">Wipe not safe, Ceph operation in progress, or production datacenter not armed.</response>
    [HttpPost("orphans/{node}/{disk}/wipe")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> WipeOrphanAsync(string datacenterId, string node, string disk, [FromBody] CephOrphanWipeRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.WipeOrphanAsync(datacenterId, node, disk, request, users.Current, ct)));

    /// <summary>Deep scrub of a PG or a pool (no. 32·55): refused if noscrub or nodeep-scrub is set. SSH key, armed, audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">PG or pool.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Verification started.</response>
    /// <response code="409">Flag set, Ceph operation in progress, SSH key not up to date or production datacenter not armed.</response>
    [HttpPost("scrub")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ScrubAsync(string datacenterId, [FromBody] CephScrubRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await setup.ScrubAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Repair of a PG that Ceph reports as damaged (no. 32·56). SSH key, armed, audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">PG.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Repair started.</response>
    /// <response code="409">PG no longer reported as damaged, Ceph operation in progress, SSH key not up to date or production datacenter not armed.</response>
    [HttpPost("pg-repair")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RepairPgAsync(string datacenterId, [FromBody] CephPgRepairRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await setup.RepairPgAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Size quota of a pool (no. 32·54, 0: removed). SSH key, armed, audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="pool">Ceph pool.</param>
    /// <param name="request">Bytes.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Quota set.</response>
    /// <response code="409">Ceph operation in progress, SSH key not up to date or production datacenter not armed.</response>
    [HttpPost("pools/{pool}/quota")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetQuotaAsync(string datacenterId, string pool, [FromBody] CephQuotaRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await setup.SetQuotaAsync(datacenterId, pool, request, users.Current, ct)));

    /// <summary>"New pool" and "New CephFS": node that will execute, nodes and OSDs, pools, storages, CRUSH rules, MDS and CephFS already there.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan (nothing is modified).</response>
    /// <response code="409">Ceph unreadable.</response>
    [HttpGet("create")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<CephCreatePlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CephCreatePlanDto>>> GetCreatePlanAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<CephCreatePlanDto>.Ok(await setup.CreatePlanAsync(datacenterId, ct)));

    /// <summary>"New pool" (no. 32·57): validated again against Ceph read again, then created through the API (armed, audited, tracked task).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, usage, copies, storage and advanced settings.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Name taken or invalid, minimum above the copies, not enough nodes with OSDs.</response>
    /// <response code="409">Ceph operation in progress, Ceph unreadable or production datacenter not armed.</response>
    [HttpPost("pools")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreatePoolAsync(string datacenterId, [FromBody] CephPoolCreateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.CreatePoolAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"New CephFS" (no. 32·58, 32·59): missing metadata servers, wait, then the CephFS and its storage, through the API.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, nodes of the metadata servers to create, PG, storage.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Name taken or invalid, node without Ceph, no metadata server.</response>
    /// <response code="409">Ceph operation in progress, Ceph unreadable or production datacenter not armed.</response>
    [HttpPost("filesystems")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageCeph)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateFsAsync(string datacenterId, [FromBody] CephFsCreateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.CreateFsAsync(datacenterId, request, users.Current, ct)));
}
