using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>Lab: the caller's self-service test environments (an admin sees and operates everyone's).</summary>
[ApiController]
[Route("api/labo")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseLabo)]
[Function(Capabilities.LaboUse)]
[LaboArming]
public sealed class LaboController(ILaboService labo, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>Lab home: my environments, my quota, the models I can create.</summary>
    /// <response code="200">The Lab home.</response>
    [HttpGet("accueil")]
    [ProducesResponseType(typeof(ApiResponse<AccueilLaboDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccueilLaboDto>>> GetAccueilAsync(CancellationToken ct) =>
        Ok(ApiResponse<AccueilLaboDto>.Ok(await labo.GetAccueilAsync(users.Current, Access, ct)));

    /// <summary>Real names of the VMs of a new environment, those of the creation (already taken names included).</summary>
    /// <param name="name">Environment name.</param>
    /// <param name="count">Number of VMs (1 for a template).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Names, empty if the name is invalid.</response>
    [HttpGet("vm-names")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<string>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<string>>>> GetVmNamesAsync([FromQuery] string name, [FromQuery] int count, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<string>>.Ok(await labo.PreviewVmNamesAsync(name, count, users.Current, Access, ct)));

    /// <summary>
    ///     VMs of the lab's Proxmox pool: mine first, the others' read-only (without VMID or link, except for an admin), and the
    ///     shared VMs placed by hand by the infra team.
    /// </summary>
    /// <response code="200">VMs of the pool.</response>
    [HttpGet("pool")]
    [ProducesResponseType(typeof(ApiResponse<LaboPoolDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboPoolDto>>> GetPoolAsync(CancellationToken ct) =>
        Ok(ApiResponse<LaboPoolDto>.Ok(await labo.GetPoolAsync(users.Current, Access, ct)));

    /// <summary>Capacity of the cluster and of the lab, and guard rail caps (null if the lab is not configured).</summary>
    /// <response code="200">Capacity.</response>
    [HttpGet("capacity")]
    [ProducesResponseType(typeof(ApiResponse<LaboCapacityDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboCapacityDto?>>> GetCapacityAsync(CancellationToken ct) =>
        Ok(ApiResponse<LaboCapacityDto?>.Ok(await labo.GetCapacityAsync(Access, ct)));

    /// <summary>An environment (mine, or any one for an admin).</summary>
    /// <response code="200">Environment.</response>
    [HttpGet("environments/{id}")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.GetEnvironmentAsync(id, users.Current, Access, ct)));

    /// <summary>
    ///     Creates an environment from a model, or a VM from a template open to the caller (job: clones spread over the nodes,
    ///     cloudbase-init, start, end of first boot, clean state).
    /// </summary>
    /// <response code="200">Environment being created, with its job.</response>
    /// <response code="400">Invalid name, duration or quota exceeded.</response>
    /// <response code="403">Model or template not open to the caller.</response>
    /// <response code="409">Refused by the capacity guard rails, or no free VLAN left.</response>
    [HttpPost("environments")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> CreateAsync([FromBody] LaboCreateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.CreateAsync(request, users.Current, Access, ct)));

    /// <summary>Starts, shuts down, restarts or powers off all the VMs of the environment.</summary>
    /// <response code="200">Environment.</response>
    [HttpPost("environments/{id}/power")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> PowerAsync(string id, [FromBody] LaboPowerRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.PowerAsync(id, request.Action, users.Current, Access, ct)));

    /// <summary>Goes back to the clean state (all VMs).</summary>
    /// <response code="200">Environment, with the job.</response>
    [HttpPost("environments/{id}/reset")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> ResetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.ResetAsync(id, users.Current, Access, ct)));

    /// <summary>Keeps the current state as the new clean state.</summary>
    /// <response code="200">Environment, with the job.</response>
    [HttpPost("environments/{id}/promote")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> PromoteAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.PromoteAsync(id, users.Current, Access, ct)));

    /// <summary>Takes a personal snapshot (maximum number set in Settings, 3 by default).</summary>
    /// <response code="200">Environment, with the job.</response>
    [HttpPost("environments/{id}/snapshots")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> CreateSnapshotAsync(string id, [FromBody] LaboSnapshotRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.CreateSnapshotAsync(id, request.Name, users.Current, Access, ct)));

    /// <summary>Rolls back to a personal snapshot.</summary>
    /// <response code="200">Environment, with the job.</response>
    [HttpPost("environments/{id}/snapshots/{name}/restore")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> RestoreSnapshotAsync(string id, string name, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.RestoreSnapshotAsync(id, name, users.Current, Access, ct)));

    /// <summary>Deletes a personal snapshot.</summary>
    /// <response code="200">Environment, with the job.</response>
    [HttpDelete("environments/{id}/snapshots/{name}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> DeleteSnapshotAsync(string id, string name, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.DeleteSnapshotAsync(id, name, users.Current, Access, ct)));

    /// <summary>
    ///     Extends by one extension, from the current expiry, within the limit of self-service extensions: the chosen duration
    ///     (+1 d, +3 d, +7 d, without exceeding the configured duration), otherwise the configured duration.
    /// </summary>
    /// <response code="200">Environment.</response>
    /// <response code="400">Duration not offered.</response>
    /// <response code="409">Self-service extensions used up: ask the administrators.</response>
    [HttpPost("environments/{id}/extend")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> ExtendAsync(string id, [FromBody] LaboExtendRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.ExtendAsync(id, request?.Days, users.Current, Access, ct)));

    /// <summary>Asks the administrators for an extension (mail, Odoo ticket, Teams depending on the integrations), once self-service is used up.</summary>
    /// <response code="200">Request recorded.</response>
    /// <response code="400">Reason missing.</response>
    /// <response code="409">Self-service extensions still possible, or a request is already pending.</response>
    [HttpPost("environments/{id}/extension-requests")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboExtensionRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboExtensionRequestDto>>> RequestExtensionAsync(string id, [FromBody] LaboExtensionRequestCreate request,
        CancellationToken ct) =>
        Ok(ApiResponse<LaboExtensionRequestDto>.Ok(await labo.RequestExtensionAsync(id, request, users.Current, Access, ct)));

    /// <summary>"Not tonight": skips tonight's shutdown; it resumes automatically the next day.</summary>
    /// <response code="200">Environment.</response>
    [HttpPost("environments/{id}/skip-shutdown")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> SkipShutdownAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.SkipShutdownAsync(id, users.Current, Access, ct)));

    /// <summary>Automatic shutdown and return to the clean state at night.</summary>
    /// <response code="200">Environment.</response>
    [HttpPut("environments/{id}/options")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> SetOptionsAsync(string id, [FromBody] LaboOptionsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.SetOptionsAsync(id, request, users.Current, Access, ct)));

    /// <summary>Note of the environment (why, ticket); empty: removed.</summary>
    /// <response code="200">Environment.</response>
    [HttpPut("environments/{id}/note")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> SetNoteAsync(string id, [FromBody] LaboNoteRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.SetNoteAsync(id, request, users.Current, Access, ct)));

    /// <summary>Deletes the environment and its VMs.</summary>
    /// <response code="200">Environment being deleted, with the job.</response>
    [HttpDelete("environments/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboEnvironmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboEnvironmentDto>>> DeleteAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<LaboEnvironmentDto>.Ok(await labo.DeleteAsync(id, users.Current, Access, ct)));

    /// <summary>Adds one of my SSH keys: installed, with the team keys ticked by default, in my lab Linux VMs.</summary>
    /// <response code="200">Key added.</response>
    /// <response code="400">Line that is not an OpenSSH public key.</response>
    /// <response code="409">Key already saved.</response>
    [HttpPost("keys")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Entities.Resources.Messages.Error_ApiToken_NoSshKey))]
    [ProducesResponseType(typeof(ApiResponse<LaboSshKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboSshKeyDto>>> AddKeyAsync([FromBody] LaboSshKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboSshKeyDto>.Ok(await labo.AddKeyAsync(request, users.Current, ct)));

    /// <summary>Removes one of my SSH keys (VMs already created keep it).</summary>
    /// <response code="200">Key removed.</response>
    [HttpDelete("keys/{id:long}")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Entities.Resources.Messages.Error_ApiToken_NoSshKey))]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteKeyAsync(long id, CancellationToken ct)
    {
        await labo.DeleteKeyAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Administrator credentials of a VM (audited).</summary>
    /// <response code="200">Account and password.</response>
    [HttpGet("environments/{id}/vms/{vmId:int}/credentials")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboCredentialsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboCredentialsDto>>> GetCredentialsAsync(string id, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<LaboCredentialsDto>.Ok(await labo.GetCredentialsAsync(id, vmId, users.Current, Access, ct)));

    /// <summary>.rdp file of a VM (address read by the QEMU agent).</summary>
    /// <response code="200">File content.</response>
    [HttpGet("environments/{id}/vms/{vmId:int}/rdp")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string>>> GetRdpAsync(string id, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<string>.Ok(await labo.GetRdpFileAsync(id, vmId, users.Current, Access, ct)));

    /// <summary>
    ///     RDP in the browser, for the owner only (not an admin either): creates the VM's Guacamole connection, or updates it
    ///     if its address changed (local account and password of the VM, never sent back), grants read access to it to the owner's Guacamole
    ///     account only and returns the link that opens it. Audited, refusals included; refused in "view as".
    /// </summary>
    /// <response code="200">Opening link and Guacamole account.</response>
    /// <response code="403">Not the owner of the environment, or "view as".</response>
    /// <response code="409">Guacamole not configured (CONNECTOR_NOT_CONFIGURED), option off, VM powered off or without address, Guacamole account not found.</response>
    /// <response code="502">Guacamole unreachable, or insufficient rights of the service account.</response>
    [HttpPost("environments/{id}/vms/{vmId:int}/guacamole")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboGuacamoleLinkDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboGuacamoleLinkDto>>> OpenGuacamoleAsync(string id, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<LaboGuacamoleLinkDto>.Ok(await labo.OpenGuacamoleAsync(id, vmId, users.Current, Access, ct)));

    /// <summary>Last job of the environment (lab profiles do not have the general job list).</summary>
    /// <response code="200">Job, or null.</response>
    [HttpGet("environments/{id}/job")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto?>>> GetJobAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<JobDto?>.Ok(await labo.GetJobAsync(id, users.Current, Access, ct)));

    /// <summary>Arming of the lab datacenter for the caller.</summary>
    /// <response code="200">Arming state.</response>
    [HttpGet("arming")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> GetArmingAsync(CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await labo.GetArmingAsync(users.Current, ct)));

    /// <summary>4-digit code to copy in order to arm the lab datacenter.</summary>
    /// <response code="200">Code.</response>
    [NotByToken]
    [HttpPost("arming/challenge")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ArmingChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingChallengeDto>>> ArmingChallengeAsync(CancellationToken ct) =>
        Ok(ApiResponse<ArmingChallengeDto>.Ok(await labo.ArmingChallengeAsync(users.Current, Access, ct)));

    /// <summary>Arms the lab datacenter for the caller (audited), with the copied code: necessary if it is a production datacenter.</summary>
    /// <response code="200">Arming state.</response>
    /// <response code="400">Code missing, wrong or expired.</response>
    [NotByToken]
    [HttpPost("arming")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> ArmAsync([FromBody] ArmRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await labo.ArmAsync(users.Current, Access, request, ct)));

    /// <summary>Disarms the lab datacenter for the caller, before the end of their arming (audited).</summary>
    /// <response code="200">Arming state.</response>
    [HttpDelete("arming")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ArmingStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingStatusDto>>> DisarmAsync(CancellationToken ct) =>
        Ok(ApiResponse<ArmingStatusDto>.Ok(await labo.DisarmAsync(users.Current, ct)));
}

/// <summary>Lab settings (admin): datacenter, network, templates, environment models, quotas, view of all environments.</summary>
[ApiController]
[Route("api/labo/admin")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageLabo)]
[Function(Capabilities.Administration)]
public sealed class LaboAdminController(ILaboService labo, IRoleCatalog roles, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Settings.</summary>
    /// <response code="200">Settings.</response>
    [HttpGet("settings")]
    [ProducesResponseType(typeof(ApiResponse<LaboSettingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboSettingsDto>>> GetSettingsAsync(CancellationToken ct) =>
        Ok(ApiResponse<LaboSettingsDto>.Ok(await labo.GetSettingsAsync(ct)));

    /// <summary>Saves the settings; creates the lab's Proxmox pool if it is missing.</summary>
    /// <response code="200">Settings.</response>
    /// <response code="403">Pool to be created on a production datacenter that is not armed.</response>
    /// <response code="409">Datacenter change while environments remain on the current one.</response>
    [HttpPut("settings")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboSettingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboSettingsDto>>> SaveSettingsAsync([FromBody] LaboSettingsDto settings, CancellationToken ct) =>
        Ok(ApiResponse<LaboSettingsDto>.Ok(await labo.SaveSettingsAsync(settings, users.Current, ct)));

    /// <summary>
    ///     Datacenters offered for the lab (name, protection, environments of each): readable by whoever administers the lab, without "View
    ///     the infrastructure".
    /// </summary>
    /// <response code="200">Datacenters.</response>
    [HttpGet("datacenters")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboDatacenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboDatacenterDto>>>> GetDatacentersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboDatacenterDto>>.Ok(await labo.GetDatacentersAsync(ct)));

    /// <summary>Storages of a datacenter that accept VM disks (full clones of the lab).</summary>
    /// <response code="200">Storages.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{id}/storages")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<string>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<string>>>> GetStoragesAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<string>>.Ok(await labo.GetStoragesAsync(id, ct)));

    /// <summary>Connection groups read in Guacamole, to choose the lab's one (RDP in the browser).</summary>
    /// <response code="200">Groups, by path.</response>
    /// <response code="409">Guacamole is not configured.</response>
    /// <response code="502">Guacamole unreachable or service account refused.</response>
    [HttpGet("guacamole-groups")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuacamoleGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuacamoleGroupDto>>>> GetGuacamoleGroupsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuacamoleGroupDto>>.Ok(await labo.GetGuacamoleGroupsAsync(ct)));

    /// <summary>Access to templates: all templates of the lab datacenter, the "template → who" lines, people and groups offered.</summary>
    /// <response code="200">Access page.</response>
    [HttpGet("template-access")]
    [ProducesResponseType(typeof(ApiResponse<LaboTemplateAccessPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboTemplateAccessPageDto>>> GetTemplateAccessAsync(CancellationToken ct) =>
        Ok(ApiResponse<LaboTemplateAccessPageDto>.Ok(await labo.GetTemplateAccessAsync(ct)));

    /// <summary>Opens a template to a person, a group or everyone (the template becomes selected for the lab).</summary>
    /// <response code="200">Line added.</response>
    /// <response code="409">Line already present.</response>
    [HttpPost("template-access")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboTemplateAccessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboTemplateAccessDto>>> AddTemplateAccessAsync([FromBody] LaboTemplateAccessRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<LaboTemplateAccessDto>.Ok(await labo.AddTemplateAccessAsync(request, users.Current, ct)));

    /// <summary>Removes an access line (the template stays selected, visible to admins only if it has no line left).</summary>
    /// <response code="200">Removed.</response>
    [HttpDelete("template-access/{id:long}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveTemplateAccessAsync(long id, CancellationToken ct)
    {
        await labo.RemoveTemplateAccessAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Templates retenus.</summary>
    /// <response code="200">Templates.</response>
    [HttpGet("templates")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboTemplateDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboTemplateDto>>>> GetTemplatesAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboTemplateDto>>.Ok(await labo.GetTemplatesAsync(ct)));

    /// <summary>Selects a template of the lab datacenter.</summary>
    /// <response code="200">Template.</response>
    [HttpPost("templates")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboTemplateDto>>> AddTemplateAsync([FromBody] LaboTemplateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboTemplateDto>.Ok(await labo.AddTemplateAsync(request, users.Current, ct)));

    /// <summary>Removes a template from the lab along with its access lines (the Proxmox VM stays).</summary>
    /// <response code="200">Removed.</response>
    [HttpDelete("templates/{id:long}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveTemplateAsync(long id, CancellationToken ct)
    {
        await labo.RemoveTemplateAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Environment models.</summary>
    /// <response code="200">Models.</response>
    [HttpGet("models")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboModelDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboModelDto>>>> GetModelsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboModelDto>>.Ok(await labo.GetModelsAsync(ct)));

    /// <summary>Creates a model.</summary>
    /// <response code="200">Model.</response>
    [HttpPost("models")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboModelDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboModelDto>>> CreateModelAsync([FromBody] LaboModelRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboModelDto>.Ok(await labo.SaveModelAsync(null, await KnownRolesAsync(request, ct), users.Current, ct)));

    /// <summary>Changes a model (environments already created do not change).</summary>
    /// <response code="200">Model.</response>
    [HttpPut("models/{id:long}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboModelDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboModelDto>>> UpdateModelAsync(long id, [FromBody] LaboModelRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LaboModelDto>.Ok(await labo.SaveModelAsync(id, await KnownRolesAsync(request, ct), users.Current, ct)));

    /// <summary>Deletes a model.</summary>
    /// <response code="200">Deleted.</response>
    [HttpDelete("models/{id:long}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteModelAsync(long id, CancellationToken ct)
    {
        await labo.DeleteModelAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>
    ///     Quotas by role: one per role that has use of the lab (custom roles included; default quota from Settings, marked
    ///     <c>IsDefault</c>, as long as it is not set), with the role name.
    /// </summary>
    /// <response code="200">Quotas.</response>
    [HttpGet("quotas")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboQuotaDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboQuotaDto>>>> GetQuotasAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboQuotaDto>>.Ok(await WithRolesAsync(await labo.GetQuotasAsync(ct), ct)));

    /// <summary>Replaces the quotas (each for an existing role); a quota sent back with <c>IsDefault</c> is not set.</summary>
    /// <response code="200">Quotas.</response>
    [HttpPut("quotas")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboQuotaDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboQuotaDto>>>> SaveQuotasAsync([FromBody] IReadOnlyList<LaboQuotaDto> quotas,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboQuotaDto>>.Ok(await WithRolesAsync(await labo.SaveQuotasAsync(await KnownRolesAsync(quotas, ct), users.Current, ct),
            ct)));

    /// <summary>Quotas (set ones, and default ones for each lab role that has none: see the service), with the name of each role.</summary>
    private async Task<IReadOnlyList<LaboQuotaDto>> WithRolesAsync(IReadOnlyList<LaboQuotaDto> quotas, CancellationToken ct)
    {
        var known = await roles.GetAsync(ct);
        var builtIn = Profiles.All.ToList();
        // Same name as on the Permissions page: a built-in role with its original name is read in the person's language ("Developer"), any other as is.
        var names = known.ToDictionary(r => r.Key, r => r.Value.Name, StringComparer.Ordinal);
        return quotas.Select(q => q with { RoleName = known.ContainsKey(q.Profile) ? Entities.Services.RightsLabelRules.RoleLabel(q.Profile, names) : q.Profile })
            .OrderBy(q => builtIn.IndexOf(q.Profile) is var rank and >= 0 ? rank : int.MaxValue)
            .ThenBy(q => q.RoleName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>A model is only reserved to roles that exist (built-in or custom).</summary>
    private async Task<LaboModelRequest> KnownRolesAsync(LaboModelRequest request, CancellationToken ct)
    {
        var known = await roles.GetAsync(ct);
        return request.Profiles.FirstOrDefault(p => !known.ContainsKey(p)) is { } unknown
            ? throw ApiException.Validation(F(Entities.Resources.Messages.Roles_Error_NotFound,
                unknown))
            : request;
    }

    /// <summary>A quota only applies to a role that exists (built-in or custom).</summary>
    private async Task<IReadOnlyList<LaboQuotaDto>> KnownRolesAsync(IReadOnlyList<LaboQuotaDto> quotas, CancellationToken ct)
    {
        var known = await roles.GetAsync(ct);
        return quotas.FirstOrDefault(q => !known.ContainsKey(q.Profile)) is { } unknown
            ? throw ApiException.Validation(F(Entities.Resources.Messages.Roles_Error_NotFound,
                unknown.Profile))
            : quotas;
    }

    /// <summary>All environments, of all people.</summary>
    /// <response code="200">Environments.</response>
    [HttpGet("environments")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboEnvironmentDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboEnvironmentDto>>>> GetEnvironmentsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboEnvironmentDto>>.Ok(await labo.GetAllEnvironmentsAsync(ct)));
}

/// <summary>
///     Lab extension requests beyond self-service: read them, grant or refuse them. Separate function ("Grant
///     extensions"): it is given without lab administration. Same address as before, under /api/labo/admin.
/// </summary>
[ApiController]
[Route("api/labo/admin/extension-requests")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ApproveLaboExtensions)]
[Function(Capabilities.LaboExtensions)]
[LaboArming]
public sealed class LaboExtensionRequestsController(ILaboService labo, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Extension requests: pending ones first, then the latest decisions.</summary>
    /// <param name="pending">True: only the pending ones.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Requests.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>>> GetExtensionRequestsAsync([FromQuery] bool pending,
        CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>.Ok(await labo.GetExtensionRequestsAsync(pending, ct)));

    /// <summary>Number of pending extension requests (sidebar counter).</summary>
    /// <response code="200">Number.</response>
    [HttpGet("pending-count")]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> CountPendingRequestsAsync(CancellationToken ct) =>
        Ok(ApiResponse<int>.Ok(await labo.CountPendingRequestsAsync(ct)));

    /// <summary>Grants a request: one more extension, the requester is notified by mail.</summary>
    /// <response code="200">Request granted.</response>
    /// <response code="409">Request already processed, or environment deleted.</response>
    [HttpPost("{id:long}/grant")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboExtensionRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboExtensionRequestDto>>> GrantAsync(long id, [FromBody] LaboExtensionDecision decision, CancellationToken ct) =>
        Ok(ApiResponse<LaboExtensionRequestDto>.Ok(await labo.DecideExtensionAsync(id, true, decision, users.Current, ct)));

    /// <summary>Refuses a request (reason mandatory); the requester is notified by mail.</summary>
    /// <response code="200">Request refused.</response>
    /// <response code="400">Reason missing.</response>
    [HttpPost("{id:long}/refuse")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<LaboExtensionRequestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LaboExtensionRequestDto>>> RefuseAsync(long id, [FromBody] LaboExtensionDecision decision, CancellationToken ct) =>
        Ok(ApiResponse<LaboExtensionRequestDto>.Ok(await labo.DecideExtensionAsync(id, false, decision, users.Current, ct)));
}
