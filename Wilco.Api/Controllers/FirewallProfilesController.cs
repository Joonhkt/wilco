using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Firewall profiles (Tools › Firewall profiles): list, creation, change (with the automatic update
///     of its targets), copy, deletion, restored templates, preview and application to VMs, LXCs, nodes or datacenters. The
///     actions that write to Proxmox require the function on the whole infrastructure (targets on several datacenters) and go through the
///     arming veto of each datacenter; preview, application and removal on VMs are also open to a profile that is a member of an object
///     group (checked by the service).
/// </summary>
[ApiController]
[Route("api/firewall-profiles")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
public sealed class FirewallProfilesController(IFirewallProfileService profiles, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Profiles, shipped templates first, with their number of targets.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Profiles.</response>
    [HttpGet]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallProfileDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallProfileDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallProfileDto>>.Ok(await profiles.ListAsync(ct)));

    /// <summary>Applied profiles: on these targets ("targets", comma-separated), or the targets of a profile ("profile").</summary>
    /// <param name="profile">Profile key.</param>
    /// <param name="targets">Target identifiers.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Applications.</response>
    [HttpGet("applications")]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>>> ApplicationsAsync([FromQuery] string? profile,
        [FromQuery] string? targets, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>.Ok(await profiles.ApplicationsAsync(profile,
            targets?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), ct)));

    /// <summary>Creates a profile (nothing to Proxmox).</summary>
    /// <param name="request">Profile.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Profile created.</response>
    /// <response code="400">Invalid profile.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<FirewallProfileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirewallProfileDto>>> CreateAsync([FromBody] FirewallProfileRequest request, CancellationToken ct) =>
        Ok(ApiResponse<FirewallProfileDto>.Ok(await profiles.CreateAsync(request, users.Current, ct)));

    /// <summary>Changes a profile (version +1) and updates all its targets: one job per datacenter.</summary>
    /// <param name="key">Profile key.</param>
    /// <param name="request">Profile.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Profile saved, jobs started.</response>
    /// <response code="400">Invalid profile, or new mandatory answer without a proposed value.</response>
    [HttpPut("{key}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<FirewallProfileSaveDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirewallProfileSaveDto>>> UpdateAsync(string key, [FromBody] FirewallProfileRequest request, CancellationToken ct) =>
        Ok(ApiResponse<FirewallProfileSaveDto>.Ok(await profiles.UpdateAsync(key, request, users.Current, ct)));

    /// <summary>Copies a profile under a new name.</summary>
    /// <param name="key">Key of the copied profile.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Copy.</response>
    [HttpPost("{key}/duplicate")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<FirewallProfileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirewallProfileDto>>> DuplicateAsync(string key, CancellationToken ct) =>
        Ok(ApiResponse<FirewallProfileDto>.Ok(await profiles.DuplicateAsync(key, users.Current, ct)));

    /// <summary>Deletes a profile; its applied rules stay in Proxmox.</summary>
    /// <param name="key">Profile key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deleted.</response>
    [HttpDelete("{key}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string key, CancellationToken ct)
    {
        await profiles.DeleteAsync(key, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Reseeds the missing shipped templates (those present, even modified, do not change).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Templates added.</response>
    [HttpPost("restore-builtins")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageFirewall)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FirewallProfileDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<FirewallProfileDto>>>> RestoreBuiltinsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<FirewallProfileDto>>.Ok(await profiles.RestoreBuiltinsAsync(users.Current, ct)));

    /// <summary>Preview of the application: per target, rules added, replaced, kept, warnings and refusals; nothing is written.</summary>
    /// <param name="request">Targets and profiles chosen with their answers.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Preview.</response>
    /// <response code="400">Missing answer, or two profiles set a policy differently.</response>
    [HttpPost("preview")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ApplyFirewall)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<FirewallProfilePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirewallProfilePreviewDto>>> PreviewAsync([FromBody] FirewallProfileApplyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<FirewallProfilePreviewDto>.Ok(await profiles.PreviewAsync(request, ct)));

    /// <summary>Removes a profile from a VM or an LXC: only its marked rules are deleted (never those written by hand).</summary>
    /// <param name="key">Profile key.</param>
    /// <param name="datacenterId">Datacenter of the VM.</param>
    /// <param name="vmId">VM number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Removed (operation without number if no rule of this profile was applied).</response>
    /// <response code="404">Unknown profile or VM.</response>
    [HttpDelete("{key}/guests/{datacenterId}/{vmId:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ApplyFirewall)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest, Or = Capabilities.NodesMaintenance)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RemoveFromGuestAsync(string key, string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await profiles.RemoveFromGuestAsync(key, datacenterId, vmId, users.Current, ct) ?? new OperationResult()));

    /// <summary>Applies the profiles to the targets: one job per datacenter, one step per target.</summary>
    /// <param name="request">Targets and profiles chosen with their answers.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Jobs started.</response>
    [HttpPost("apply")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.ApplyFirewall)]
    [Function(Capabilities.VmConfig)]
    [ProducesResponseType(typeof(ApiResponse<FirewallProfileJobsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<FirewallProfileJobsDto>>> ApplyAsync([FromBody] FirewallProfileApplyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<FirewallProfileJobsDto>.Ok(await profiles.ApplyAsync(request, users.Current, ct)));
}
