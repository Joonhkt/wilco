using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;


/// <summary>
///     Mass actions on VMs of one or several datacenters. Each VM is checked like a single action: a VM outside the
///     caller's scope comes back as a failure (403 or 404 in its result) without stopping the others, and this refusal is recorded in the audit.
/// </summary>
[ApiController]
[Route("api/guests")]
[EnableRateLimiting("bulk")]
[Produces("application/json")]
[Authorize]
public sealed class BulkGuestsController(IGuestOperationsService guests, IGuestDeleteService deletes, IInfraScope scope, IAuditService audit,
    ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    /// <summary>
    ///     What "Delete…" would delete (VM page, Inventory): each VM, what prevents it (running, busy), its PBS backups.
    ///     Read-only; the VMs outside the scope are left out.
    /// </summary>
    /// <response code="200">Plan.</response>
    [HttpPost("delete-plan")]
    [ReadOnlyAction]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.DeleteVm)]
    [Function(Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<GuestDeletePlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestDeletePlanDto>>> GetDeletePlanAsync([FromBody] GuestDeleteRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmCreate, guests.CheckBulkTargets(request.Targets), ct, traceRefusals: false);
        return Ok(ApiResponse<GuestDeletePlanDto>.Ok(await deletes.PlanAsync(allowed, ct)));
    }

    /// <summary>
    ///     Deletes one or several stopped VMs of a single datacenter, with their disks, and optionally their PBS backups: name of the VM (or
    ///     number of VMs) typed again, datacenter armed (and PBS armed for the backups). One job, one subtask per VM.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong confirmation, or VMs of several datacenters.</response>
    /// <response code="409">VM running or busy, backups mixed or unreadable, or datacenter not armed.</response>
    [HttpPost("delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DeleteVm)]
    [Function(Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DeleteAsync([FromBody] GuestDeleteRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmCreate, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await deletes.DeleteAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>Same action on several VMs (a few at a time), result target by target.</summary>
    /// <response code="200">Results (a failed VM does not stop the others).</response>
    [HttpPost("bulk-power")]
    [Authorize(Roles = UserRoles.PowerVm)]
    [Function(Capabilities.VmPower)]
    [ProducesResponseType(typeof(ApiResponse<BulkPowerResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkPowerResult>>> BulkPowerAsync([FromBody] BulkPowerRequest request, CancellationToken ct) =>
        Ok(ApiResponse<BulkPowerResult>.Ok(await RunAsync(Capabilities.VmPower, request.Targets,
            allowed => guests.BulkPowerAsync(request with { Targets = allowed }, users.Current, ct), ct)));

    /// <summary>
    ///     Same action on several VMs of a datacenter (grouped bar of the inventory): a single job, one step per VM, each audited like
    ///     a single action; a refused VM does not stop the others. The VMs outside the scope are left out (recorded).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("bulk-power-job")]
    [Authorize(Roles = UserRoles.PowerVm)]
    [Function(Capabilities.VmPower)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkPowerJobAsync([FromBody] BulkPowerRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmPower, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkPowerJobAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>HA of several VMs of a datacenter (grouped bar of the inventory): a single job, one step per VM.</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("bulk-ha-job")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkHaJobAsync([FromBody] BulkHaRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmHa, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkHaJobAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>
    ///     Snapshot of several VMs of a datacenter (grouped bar of the inventory): a single job, one step per VM, each checked and
    ///     audited like the snapshot of a single VM; a refused VM does not stop the others. The VMs outside the scope are left out (recorded).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid name or description, or VMs of several datacenters.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("bulk-snapshot-job")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkSnapshotJobAsync([FromBody] BulkSnapshotRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmSnapshots, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkSnapshotJobAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>
    ///     Last snapshot of each of the checked VMs of a datacenter (grouped bar, ▾ menu of the Snapshot button): those that have one, and those
    ///     left aside (no snapshot, template). Read-only; the VMs outside the scope are left out.
    /// </summary>
    /// <response code="200">Plan.</response>
    [HttpPost("bulk-snapshot-last-plan")]
    [ReadOnlyAction]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots)]
    [ProducesResponseType(typeof(ApiResponse<BulkSnapshotLastPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkSnapshotLastPlanDto>>> BulkSnapshotLastPlanAsync([FromBody] BulkSnapshotLastRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmSnapshots, guests.CheckBulkTargets(request.Targets), ct, traceRefusals: false);
        return Ok(ApiResponse<BulkSnapshotLastPlanDto>.Ok(await guests.PlanSnapshotLastAsync(allowed, request.Action, ct)));
    }

    /// <summary>
    ///     "Roll back each one to its last snapshot": one job, one subtask per VM that has a snapshot; name of the VM (or "revenir sur N
    ///     VM") typed again, datacenter armed. Each rollback is audited like the rollback of a single VM (no. 42).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong confirmation, no VM has a snapshot, or VMs of several datacenters.</response>
    [HttpPost("bulk-snapshot-rollback-job")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkSnapshotRollbackJobAsync([FromBody] BulkSnapshotLastRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmSnapshots, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkSnapshotLastJobAsync(request with { Targets = allowed, Action = SnapshotLastAction.Rollback }, users.Current, ct)));
    }

    /// <summary>
    ///     "… and delete it": the rollback to the last snapshot of each VM, then its deletion; both rights (roll back, delete a
    ///     snapshot) are required. One job, one subtask per VM; each action is audited like that of a single VM (no. 42 then 43).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong confirmation, no VM has a snapshot, or VMs of several datacenters.</response>
    [HttpPost("bulk-snapshot-rollback-delete-job")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DeleteSnapshotVm)]
    [Function(Capabilities.VmSnapshotsDelete)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkSnapshotRollbackDeleteJobAsync([FromBody] BulkSnapshotLastRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmSnapshots, guests.CheckBulkTargets(request.Targets), ct);
        allowed = await AllowedAsync(Capabilities.VmSnapshotsDelete, allowed, ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkSnapshotLastJobAsync(request with { Targets = allowed, Action = SnapshotLastAction.RollbackDelete }, users.Current, ct)));
    }

    /// <summary>
    ///     "Delete each one's last snapshot": one job, one subtask per VM that has a snapshot; name of the VM (or "supprimer le
    ///     dernier snapshot de N VM") typed again, datacenter armed. Each deletion is audited like that of a single VM (no. 43).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Wrong confirmation, no VM has a snapshot, or VMs of several datacenters.</response>
    [HttpPost("bulk-snapshot-delete-job")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DeleteSnapshotVm)]
    [Function(Capabilities.VmSnapshotsDelete)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkSnapshotDeleteJobAsync([FromBody] BulkSnapshotLastRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmSnapshotsDelete, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkSnapshotLastJobAsync(request with { Targets = allowed, Action = SnapshotLastAction.Delete }, users.Current, ct)));
    }

    /// <summary>
    ///     Proxmox protection set or removed on several VMs of a datacenter (grouped bar of the inventory): a single job, one step per VM,
    ///     each audited as on the page. The VMs outside the scope are left out (recorded).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">VMs of several datacenters.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("bulk-protection-job")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkProtectionJobAsync([FromBody] BulkProtectionRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmConfig, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkProtectionJobAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>
    ///     Turns on the "agent" option of several VMs of a datacenter ("Guest agent" tool): a single job, one step per VM, each audited
    ///     as on the page; a VM that already has it is left aside. Taken into account at the next start of each VM. The VMs outside
    ///     the scope are left out (recorded).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">VMs of several datacenters.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("bulk-agent-job")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkAgentJobAsync([FromBody] BulkAgentRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmConfig, guests.CheckBulkTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkAgentJobAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>
    ///     Among the checked VMs of the inventory, those whose protection is set: greys out "Remove the protection" when none is.
    ///     Read-only; the VMs outside the scope are left out.
    /// </summary>
    /// <response code="200">Protected VMs.</response>
    [HttpPost("protected")]
    [ReadOnlyAction]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestTarget>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestTarget>>>> GetProtectedAsync([FromBody] BulkProtectionRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmConfig, guests.CheckBulkTargets(request.Targets), ct, traceRefusals: false);
        return Ok(ApiResponse<IReadOnlyList<GuestTarget>>.Ok(await guests.GetProtectedAsync(allowed, ct)));
    }

    /// <summary>
    ///     Migrates several VMs to the same node: a single job (one step per VM, n/N progress in the task banner), each checked and
    ///     audited at start like a single migration; a refused VM does not stop the others. The VMs outside the scope are left out (recorded).
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    /// <response code="404">None of these VMs is visible.</response>
    [HttpPost("bulk-migrate")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> BulkMigrateAsync([FromBody] BulkMigrateRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmMigrate, guests.CheckLotTargets(request.Targets), ct);
        return Ok(ApiResponse<JobDto>.Ok(await guests.BulkMigrateAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>
    ///     Plan of a grouped migration (same window as the migration of one VM): targets, RAM after the VMs arrive, Proxmox verdict VM by
    ///     VM, recommended target. Read-only; the VMs outside the scope are left out.
    /// </summary>
    /// <response code="200">Plan.</response>
    [HttpPost("bulk-migration-plan")]
    [ReadOnlyAction]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<BulkMigrationPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkMigrationPlanDto>>> GetBulkMigrationPlanAsync([FromBody] BulkMigrationPlanRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmMigrate, guests.CheckLotTargets(request.Targets), ct, traceRefusals: false);
        return Ok(ApiResponse<BulkMigrationPlanDto>.Ok(await guests.GetBulkMigrationPlanAsync(allowed, ct)));
    }

    /// <summary>
    ///     VMs allowed for the function; the others are recorded (access denied) and left out. None allowed: same answer as a single VM
    ///     (403 if one is visible without the function, 404 if none is visible).
    /// </summary>
    private async Task<IReadOnlyList<GuestTarget>> AllowedAsync(string function, IReadOnlyList<GuestTarget> targets, CancellationToken ct, bool traceRefusals = true)
    {
        var (allowed, refused) = await scope.SplitAsync(function, targets, ct);
        if (traceRefusals && refused.Count > 0)
            await audit.TraceAsync(users.Current, Request, function, refused);

        if (allowed.Count > 0)
            return allowed;
        throw GuestScopeRefusals.Denied(refused);
    }

    /// <summary>
    ///     Target nodes of a grouped migration on a datacenter: allowed with the "VM migration" function on at least one of the checked
    ///     VMs (a person who only sees a pool or VMs does not have the nodes in their overview). Each VM is checked again when
    ///     the migration starts.
    /// </summary>
    /// <param name="datacenterId">Datacenter of the checked VMs.</param>
    /// <param name="vmIds">Checked VMIDs.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Nodes of the datacenter, by name.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    /// <response code="404">None of these VMs is visible.</response>
    [HttpGet("migration-targets")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<MigrationTargetNodeDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<MigrationTargetNodeDto>>>> GetMigrationTargetsAsync([FromQuery] string datacenterId,
        [FromQuery] int[] vmIds, CancellationToken ct)
    {
        var targets = guests.CheckBulkTargets(vmIds.Select(id => new GuestTarget { DatacenterId = datacenterId, VmId = id }).ToList());
        // Same answer as a single VM: 403 if one is visible without the function, 404 if none is visible.
        await AllowedAsync(Capabilities.VmMigrate, targets, ct, traceRefusals: false);

        return Ok(ApiResponse<IReadOnlyList<MigrationTargetNodeDto>>.Ok(await guests.GetMigrationNodesAsync(datacenterId, ct)));
    }

    /// <summary>Backs up several VMs right away to the same storage (one vzdump task per VM).</summary>
    /// <response code="200">Results VM by VM.</response>
    [HttpPost("bulk-backup")]
    [Authorize(Roles = UserRoles.BackupVm)]
    [Function(Capabilities.VmBackups)]
    [ProducesResponseType(typeof(ApiResponse<BulkPowerResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkPowerResult>>> BulkBackupAsync([FromBody] BulkBackupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<BulkPowerResult>.Ok(await RunAsync(Capabilities.VmBackups, request.Targets,
            allowed => guests.BulkBackupAsync(request with { Targets = allowed }, users.Current, ct), ct)));

    /// <summary>
    ///     HA of several VMs: resource removed, requested state set to ignored / disabled (a VM outside HA comes back as a failure), or put under HA
    ///     (a VM already under HA is left aside, counted separately).
    /// </summary>
    /// <response code="200">Results VM by VM.</response>
    [HttpPost("bulk-ha")]
    [Authorize(Roles = UserRoles.HaVm)]
    [Function(Capabilities.VmHa)]
    [ProducesResponseType(typeof(ApiResponse<BulkPowerResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkPowerResult>>> BulkHaAsync([FromBody] BulkHaRequest request, CancellationToken ct) =>
        Ok(ApiResponse<BulkPowerResult>.Ok(await RunAsync(Capabilities.VmHa, request.Targets,
            allowed => guests.BulkHaAsync(request with { Targets = allowed }, users.Current, ct), ct)));

    /// <summary>
    ///     "Reduce RAM" of a node (Health), read-only: its running VMs that the caller can configure, their RAM used over
    ///     30 days and the proposed RAM (peak + configured margin; nothing without enough days of measurements).
    /// </summary>
    /// <param name="datacenterId">Datacenter of the node.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Measurements and proposals.</response>
    [HttpGet("ram-reduction")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<RamReductionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RamReductionDto>>> GetRamReductionAsync([FromQuery] string datacenterId, [FromQuery] string node, CancellationToken ct)
    {
        var allowed = await AllowedNodeGuestsAsync(datacenterId, node, ct);
        return Ok(ApiResponse<RamReductionDto>.Ok(await guests.GetRamReductionAsync(datacenterId, node, allowed, ct)));
    }

    /// <summary>
    ///     Reduces the RAM of several VMs of a node (Health): each one like a resource change (arming, audit), refused if it
    ///     is not a reduction or if it goes below the RAM used; a refused VM does not stop the others. "RestartNow" restarts
    ///     the VMs so that the RAM counts right away.
    /// </summary>
    /// <response code="200">Results VM by VM.</response>
    [HttpPost("bulk-ram-reduction")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<BulkPowerResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BulkPowerResult>>> BulkRamReductionAsync([FromBody] BulkMemoryRequest request, CancellationToken ct)
    {
        Task<BulkPowerResult> Reduce(IReadOnlyList<GuestTarget> allowed) => guests.BulkReduceMemoryAsync(request with
        {
            Items = [.. request.Items.Where(i => allowed.Any(a => a.DatacenterId == i.DatacenterId && a.VmId == i.VmId))]
        }, users.Current, ct);

        // "Restart now" restarts the VMs: the "Power on / off" function as well, like any other restart.
        return Ok(ApiResponse<BulkPowerResult>.Ok(await RunAsync(Capabilities.VmConfig, [.. request.Items.Select(i => new GuestTarget { DatacenterId = i.DatacenterId, VmId = i.VmId })],
            allowed => request.RestartNow ? RunAsync(Capabilities.VmPower, allowed, Reduce, ct) : Reduce(allowed), ct)));
    }

    /// <summary>
    ///     VMs that read and write the most on a node, over the last hour (Health, "I/O wait" item), read-only; those
    ///     the caller cannot configure are left out.
    /// </summary>
    /// <response code="200">The five busiest VMs.</response>
    [HttpGet("io-load")]
    [EnableRateLimiting("standard")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<NodeIoLoadDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeIoLoadDto>>> GetNodeIoLoadAsync([FromQuery] string datacenterId, [FromQuery] string node, CancellationToken ct)
    {
        var allowed = await AllowedNodeGuestsAsync(datacenterId, node, ct);
        return Ok(ApiResponse<NodeIoLoadDto>.Ok(await guests.GetNodeIoLoadAsync(datacenterId, node, allowed, ct)));
    }

    /// <summary>
    ///     Running VMs of the node that the caller can configure (the others are neither read nor shown): null when they configure the whole
    ///     datacenter (the whole node counts); none outside a datacenter they configure in full: refusal as for a single VM (404 unknown
    ///     node, or the refusal of the first VM).
    /// </summary>
    private async Task<IReadOnlyCollection<int>?> AllowedNodeGuestsAsync(string datacenterId, string node, CancellationToken ct)
    {
        if (access.Scope(Capabilities.VmConfig).CoversDatacenter(datacenterId))
            return null;
        var targets = await guests.RunningTargetsAsync(datacenterId, node, ct);
        IReadOnlyList<GuestTarget> allowed = [];
        IReadOnlyList<BulkPowerItemResult> refused = [];
        if (targets.Count > 0)
            (allowed, refused) = await scope.SplitAsync(Capabilities.VmConfig, targets, ct);
        if (allowed.Count > 0)
            return [.. allowed.Select(t => t.VmId)];
        throw GuestScopeRefusals.NodeDenied(refused);
    }

    /// <summary>Runs the action on the allowed VMs; the others come back refused, at their place in the requested list.</summary>
    private async Task<BulkPowerResult> RunAsync(string function, IReadOnlyList<GuestTarget> targets,
        Func<IReadOnlyList<GuestTarget>, Task<BulkPowerResult>> run, CancellationToken ct)
    {
        if (targets.Count == 0)
            return await run(targets);
        // Limit on the number of VMs BEFORE the scope and its traces: a long out-of-scope list does not flood the log.
        targets = guests.CheckBulkTargets(targets);
        var (allowed, refused) = await scope.SplitAsync(function, targets, ct);
        if (refused.Count == 0)
            return await run(allowed);

        // Each refused VM (out of scope, or missing function) leaves a trace, like a single access denial.
        await audit.TraceAsync(users.Current, Request, function, refused);

        IReadOnlyList<BulkPowerItemResult> done = allowed.Count == 0 ? [] : (await run(allowed)).Items;
        var items = done.Concat(refused).ToList();
        return new BulkPowerResult
        {
            Items = [.. targets.DistinctBy(t => (t.DatacenterId, t.VmId)).Select(t => items.First(i => i.DatacenterId == t.DatacenterId && i.VmId == t.VmId))]
        };
    }
}
