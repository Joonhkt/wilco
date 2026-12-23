using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Relocate: VMs from one datacenter to another (direct link or shared PBS), VMs kept stopped and their reminder. Each VM is
///     checked like a migration ("VM migration" function on it); the destination requires VM creation on its whole datacenter.
/// </summary>
[ApiController]
[Route("api/relocations")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
public sealed class RelocationsController(IRelocationService relocations, IGuestOperationsService guests, IInfraScope scope, IAuditService audit,
    ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Plan: destinations and their path, nodes, storages and networks of the destination, fate of each network card. Read-only.</summary>
    /// <response code="200">Plan.</response>
    [HttpPost("plan")]
    [ReadOnlyAction]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<RelocationPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RelocationPlanDto>>> PlanAsync([FromBody] RelocationPlanRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(request.Targets, ct, traceRefusals: false);
        return Ok(ApiResponse<RelocationPlanDto>.Ok(await relocations.PlanAsync(allowed, request.DestinationId, request.Node, ct)));
    }

    /// <summary>
    ///     Verdict on the new addresses (free, taken, outside the network) and on the number of each VM at the destination (free, taken and by whom, or
    ///     proposed); taken addresses are never sent back.
    /// </summary>
    /// <response code="200">One verdict per card and per VM.</response>
    [HttpPost("check")]
    [ReadOnlyAction]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<RelocationCheckDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RelocationCheckDto>>> CheckAsync([FromBody] RelocationIpCheckRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(request.Targets, ct, traceRefusals: false);
        return Ok(ApiResponse<RelocationCheckDto>.Ok(await relocations.CheckAsync(allowed, request, ct)));
    }

    /// <summary>Relocates the VMs: one job, one step per VM, a few at a time; each write audited. VMs out of scope are set aside.</summary>
    /// <response code="200">Job started.</response>
    [HttpPost]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartAsync([FromBody] RelocateRequest request, CancellationToken ct)
    {
        var allowed = await AllowedAsync(request.Targets, ct);
        return Ok(ApiResponse<JobDto>.Ok(await relocations.StartAsync(request with { Targets = allowed }, users.Current, ct)));
    }

    /// <summary>Relocations of a job: where each VM runs, new address, original kept and its reminder.</summary>
    /// <response code="200">Relocations.</response>
    [HttpGet("job/{jobId}")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RelocationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RelocationDto>>>> ByJobAsync(string jobId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RelocationDto>>.Ok(await relocations.ByJobAsync(jobId, users.Current, ct)));

    /// <summary>VM stopped on an error: "Resume" or "Leave" (the rest of the job continues). The one who started it, or the function on the source.</summary>
    /// <response code="200">Answer taken into account.</response>
    [HttpPost("job/{jobId}/steps/{index:int}/answer")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> AnswerAsync(string jobId, int index, [FromBody] RelocationAnswerRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await relocations.AnswerAsync(jobId, index, request.Resume, users.Current, ct)));

    /// <summary>VMs kept stopped after a relocation (inventory: "relocated to …").</summary>
    /// <response code="200">Kept VMs.</response>
    [HttpGet("kept")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RelocationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RelocationDto>>>> KeptAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RelocationDto>>.Ok(await relocations.KeptAsync(ct)));

    /// <summary>Reminders due to the person: their original VMs kept stopped since the configured delay (header bell).</summary>
    /// <response code="200">Reminders.</response>
    [HttpGet("reminders")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RelocationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RelocationDto>>>> RemindersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RelocationDto>>.Ok(await relocations.RemindersAsync(users.Current, ct)));

    /// <summary>"Keep N more days": the reminder starts over from today (audited).</summary>
    /// <response code="200">Relocations updated.</response>
    [HttpPost("keep")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RelocationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RelocationDto>>>> KeepAsync([FromBody] RelocationIdsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RelocationDto>>.Ok(await relocations.KeepAsync(request.Ids, users.Current, ct)));

    /// <summary>Deletes the kept VMs (stopped, the copy running elsewhere): one job, one step per VM.</summary>
    /// <response code="200">Job started.</response>
    [HttpPost("delete-kept")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.DeleteVm)]
    [Function(Capabilities.VmCreate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DeleteKeptAsync([FromBody] RelocationIdsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await relocations.DeleteKeptAsync(request.Ids, users.Current, ct)));

    /// <summary>Return: the copy stops at the destination, the original starts again at the source (one job, one step per VM).</summary>
    /// <response code="200">Job started.</response>
    [HttpPost("return")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.MigrateVm)]
    [Function(Capabilities.VmMigrate)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ReturnAsync([FromBody] RelocationIdsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await relocations.ReturnAsync(request.Ids, users.Current, ct)));


    /// <summary>Allowed VMs ("VM migration"); the others are traced and set aside; none: 403 or 404 as for a single VM.</summary>
    private async Task<IReadOnlyList<GuestTarget>> AllowedAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct, bool traceRefusals = true)
    {
        var (allowed, refused) = await scope.SplitAsync(Capabilities.VmMigrate, guests.CheckLotTargets(targets), ct);
        if (traceRefusals)
            await audit.TraceAsync(users.Current, Request, Capabilities.VmMigrate, refused);

        if (allowed.Count > 0)
            return allowed;
        throw GuestScopeRefusals.Denied(refused);
    }
}

