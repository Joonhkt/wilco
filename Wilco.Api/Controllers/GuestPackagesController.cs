using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Package updates in VMs, through the QEMU agent and the maintenance SSH key: the window (targeted VMs, what
///     rules them out), the launch (one job per datacenter), the state of a VM ("reboot needed" indicator) and the report of a job. Each
///     VM is checked against the caller's scope; launching requires "VM configuration", plus "Snapshots" for the snapshot
///     before and "Lifecycle" for the reboot at the end.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class GuestPackagesController(IGuestPackagesService packages, ISnapshotExpiryService expiries, IInfraScope scope, IAuditService audit, ICurrentUserAccessor users)
    : ControllerBase
{
    /// <summary>"Update packages" window: each targeted VM and what rules it out, the name of the snapshot taken before.</summary>
    /// <response code="200">Targeted VMs.</response>
    [HttpPost("api/guest-packages/plan")]
    [Function(Capabilities.Infrastructure)]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<GuestPackagesPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestPackagesPlanDto>>> PlanAsync([FromBody] GuestPackagesPlanRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.Infrastructure, request.Targets, ct);
        return Ok(ApiResponse<GuestPackagesPlanDto>.Ok(await packages.PlanAsync(request with { Targets = allowed }, ct)));
    }

    /// <summary>Starts the package update of a datacenter's VMs (one VM: three steps; several: one step per VM).</summary>
    /// <response code="200">Job started.</response>
    /// <response code="403">Function missing on all these VMs, or production datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost("api/guest-packages")]
    [Authorize(Roles = UserRoles.UpdatePackagesVm)]
    [Function(Capabilities.VmConfig)]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync([FromBody] GuestPackagesRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmConfig, request.Targets, ct, traceRefusals: true);
        if (request.Snapshot)
            allowed = await AllowedAsync(Capabilities.VmSnapshots, allowed, ct, traceRefusals: true);
        // Automatic deletion of the snapshot: deleting a snapshot is a separate function.
        if (request.Snapshot && request.AutoDelete != SnapshotAutoDelete.Manual)
            allowed = await AllowedAsync(Capabilities.VmSnapshotsDelete, allowed, ct, traceRefusals: true);
        if (request.Reboot)
            allowed = await AllowedAsync(Capabilities.VmPower, allowed, ct, traceRefusals: true);
        return Ok(ApiResponse<JobDto>.Ok(await packages.StartAsync(request with { Targets = allowed }, users.Current, ct,
            WilcoClaimsTransformation.InputsOf(HttpContext))));
    }

    /// <summary>VM page: reboot required, possible action or its reason, pending updates.</summary>
    /// <response code="200">State.</response>
    /// <response code="404">Unknown VM (or outside the caller's scope).</response>
    [HttpGet("api/datacenters/{datacenterId}/guests/{vmId:int}/packages")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<GuestPackagesStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestPackagesStateDto>>> GetStateAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<GuestPackagesStateDto>.Ok(await packages.GetStateAsync(datacenterId, vmId, ct)));

    /// <summary>Report of a package update job: VMs to reboot, kept snapshots (VMs in the caller's scope only).</summary>
    /// <response code="200">Report (empty if the job is unknown or predates the last API start).</response>
    [HttpGet("api/guest-packages/jobs/{jobId}")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<GuestPackagesJobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestPackagesJobDto>>> GetJobAsync(string jobId, CancellationToken ct)
    {
        var job = await packages.GetJobAsync(jobId, ct);
        if (job.Guests.Count == 0 && job.AutoDeletes.Count == 0)
            return Ok(ApiResponse<GuestPackagesJobDto>.Ok(job));
        var (allowed, _) = await scope.SplitAsync(Capabilities.Infrastructure,
            [.. job.Guests.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId })
                .Concat(job.AutoDeletes.Select(a => new GuestTarget { DatacenterId = a.DatacenterId, VmId = a.VmId }))
                .DistinctBy(t => (t.DatacenterId, t.VmId))], ct);
        return Ok(ApiResponse<GuestPackagesJobDto>.Ok(job with
        {
            Guests = [.. job.Guests.Where(g => allowed.Any(a => a.DatacenterId == g.DatacenterId && a.VmId == g.VmId))],
            AutoDeletes = [.. job.AutoDeletes.Where(g => allowed.Any(a => a.DatacenterId == g.DatacenterId && a.VmId == g.VmId))]
        }));
    }

    /// <summary>
    ///     "Delete the N snapshots" of a package update job: those it kept, on the VMs where the caller has
    ///     snapshots; one job, one step per VM. The name of each snapshot comes from the job report, never from the request.
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">No snapshot kept by this job.</response>
    /// <response code="403">Function missing on all these VMs.</response>
    [HttpPost("api/guest-packages/jobs/{jobId}/snapshots/delete")]
    [Authorize(Roles = UserRoles.DeleteSnapshotVm)]
    [Function(Capabilities.VmSnapshotsDelete)]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DeleteSnapshotsAsync(string jobId, CancellationToken ct)
    {
        var kept = (await packages.GetJobAsync(jobId, ct)).Guests.Where(g => g.Snapshot is not null)
            .Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId }).ToList();
        if (kept.Count == 0)
            throw ApiException.Validation(Messages.Packages_NoSnapshotKept);
        var allowed = await AllowedAsync(Capabilities.VmSnapshotsDelete, kept, ct, traceRefusals: true);
        return Ok(ApiResponse<JobDto>.Ok(await packages.DeleteSnapshotsAsync(jobId, allowed, users.Current, ct)));
    }

    /// <summary>
    ///     Cancels the automatic deletion of a snapshot that is still scheduled: the snapshot stays, to be deleted by hand. The VM's snapshots
    ///     are checked against the caller's scope; audited.
    /// </summary>
    /// <response code="200">Cancelled.</response>
    /// <response code="403">Function missing on this VM.</response>
    /// <response code="404">Unknown deletion.</response>
    /// <response code="409">Already done, cancelled or running.</response>
    [HttpPost("api/guest-packages/snapshot-auto/{id:long}/cancel")]
    [Authorize(Roles = UserRoles.SnapshotVm)]
    [Function(Capabilities.VmSnapshots)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SnapshotAutoDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SnapshotAutoDto>>> CancelAutoDeleteAsync(long id, CancellationToken ct)
    {
        var planned = await expiries.GetAsync(id, ct);
        await AllowedAsync(Capabilities.VmSnapshots, [new GuestTarget { DatacenterId = planned.DatacenterId, VmId = planned.VmId }], ct, traceRefusals: true);
        return Ok(ApiResponse<SnapshotAutoDto>.Ok(await expiries.CancelAsync(id, users.Current, ct)));
    }

    /// <summary>VM page: "Upgrade the release" button (Debian recognized, newer version in the rules).</summary>
    /// <response code="200">Offered or not.</response>
    /// <response code="404">Unknown VM (or outside the caller's scope).</response>
    [HttpGet("api/datacenters/{datacenterId}/guests/{vmId:int}/dist-upgrade/offer")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<DistUpgradeOfferDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DistUpgradeOfferDto>>> GetDistOfferAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DistUpgradeOfferDto>.Ok(await packages.GetDistOfferAsync(datacenterId, vmId, ct)));

    /// <summary>
    ///     "Upgrade the release" window: checks read in the VM through the SSH key ("dist-check", read-only), third-party repositories and their
    ///     proposal for the target version, mandatory snapshot, reason that greys out "Run".
    /// </summary>
    /// <response code="200">State.</response>
    /// <response code="404">Unknown VM (or outside the caller's scope).</response>
    [HttpGet("api/datacenters/{datacenterId}/guests/{vmId:int}/dist-upgrade")]
    [Authorize(Roles = UserRoles.UpdatePackagesVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<DistUpgradeStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DistUpgradeStateDto>>> GetDistUpgradeAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<DistUpgradeStateDto>.Ok(await packages.GetDistUpgradeAsync(datacenterId, vmId, users.Current, ct)));

    /// <summary>
    ///     Starts the major release upgrade (Debian 12 → 13…): one VM, five steps; a batch from the Inventory, one VM at a time, stopping at the
    ///     first failure. Mandatory snapshot and reboot: "Snapshots" and "Lifecycle" required in addition to "VM configuration".
    /// </summary>
    /// <response code="200">Job started.</response>
    /// <response code="400">Blocking check, wrong check input, unknown repository.</response>
    /// <response code="403">Function missing on all these VMs, or production datacenter not armed (DATACENTER_LOCKED).</response>
    [HttpPost("api/guest-packages/dist-upgrade")]
    [Authorize(Roles = UserRoles.UpdatePackagesVm)]
    [Function(Capabilities.VmConfig)]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartDistUpgradeAsync([FromBody] DistUpgradeRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(Capabilities.VmConfig, request.Targets, ct, traceRefusals: true);
        allowed = await AllowedAsync(Capabilities.VmSnapshots, allowed, ct, traceRefusals: true);
        allowed = await AllowedAsync(Capabilities.VmPower, allowed, ct, traceRefusals: true);
        return Ok(ApiResponse<JobDto>.Ok(await packages.StartDistUpgradeAsync(request with { Targets = allowed }, users.Current, ct,
            HttpContext.Items[WilcoClaimsTransformation.AccessInputsItem] as AccessInputs)));
    }

    /// <summary>VMs of the request where the caller has this function; none: the refusal of the first (403, or 404 out of scope).</summary>
    private async Task<IReadOnlyList<GuestTarget>> AllowedAsync(string function, IReadOnlyList<GuestTarget> targets, CancellationToken ct,
        bool traceRefusals = false)
    {
        if (targets.Count == 0)
            return targets;
        var (allowed, refused) = await scope.SplitAsync(function, targets, ct);
        // Update: each refused VM (out of scope, or missing function) leaves a trace, like a group action.
        if (traceRefusals && refused.Count > 0)
            await audit.TraceAsync(users.Current, Request, function, refused);

        if (allowed.Count > 0)
            return allowed;
        throw GuestScopeRefusals.Denied(refused);
    }
}
