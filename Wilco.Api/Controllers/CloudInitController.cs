using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Cloud-init of a VM (VM page): reading, saving, regenerated image, generated configuration.</summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/cloudinit")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class CloudInitController(IGuestOperationsService guests, INewVmService newVms, IGuestLockWaiter locks, ICurrentUserAccessor users,
    ICloudInitUserDataService userData, IAccessContext access, IInventoryService inventory) : ControllerBase
{
    /// <summary>Cloud-init of the VM: drive, account, keys, addresses, DNS, changes not yet in the image.</summary>
    /// <response code="200">Cloud-init read.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<CloudInitDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudInitDto>>> GetAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var read = await guests.GetCloudInitAsync(datacenterId, vmId, ct);
        if (read.Nics.Count == 0)
            return Ok(ApiResponse<CloudInitDto>.Ok(read));
        var vnets = await newVms.GetVnetNamesAsync(datacenterId, ct);
        return Ok(ApiResponse<CloudInitDto>.Ok(read with { Nics = [.. read.Nics.Select(n => n with { Vnet = vnets.Contains(n.Bridge, StringComparer.Ordinal) })] }));
    }

    /// <summary>VNet of a network card's bridge with its free IPs: "Take .N" of the Cloud-init window.</summary>
    /// <response code="200">VNet read.</response>
    /// <response code="404">The bridge is not a known VNet.</response>
    [HttpGet("network")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<NewVmVnetDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NewVmVnetDto>>> GetNetworkAsync(string datacenterId, int vmId, [FromQuery] string bridge, CancellationToken ct) =>
        Ok(ApiResponse<NewVmVnetDto>.Ok(await newVms.GetCloudInitNetworkAsync(datacenterId, vmId, bridge, ct)));

    /// <summary>
    ///     Free user-data: wilco file in place, storages of the node that take snippets, maximum size. Reserved for
    ///     "VM configuration", like writing it; the content is never read back.
    /// </summary>
    /// <response code="200">User-data read.</response>
    [HttpGet("user-data")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<CloudInitUserDataDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudInitUserDataDto>>> GetUserDataAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<CloudInitUserDataDto>.Ok(await userData.GetAsync(datacenterId, vmId, ct)));

    /// <summary>Saves the cloud-init (the free user-data first, if it changes), then optionally regenerates the image and restarts the VM.</summary>
    /// <response code="200">Saved (restart task, if requested).</response>
    /// <response code="400">Value refused, or VM without a cloud-init drive.</response>
    /// <response code="409">Static IP already held by another machine.</response>
    [HttpPut]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> SetAsync(string datacenterId, int vmId, [FromBody] CloudInitUpdateRequest request,
        CancellationToken ct)
    {
        await RequireAccessRightAsync(datacenterId, vmId, request, ct);
        await newVms.EnsureCloudInitIpsFreeAsync(datacenterId, vmId, request, ct);
        // VM locked: the save waits for it to be released, replayed with the account of the request.
        var user = users.Current;
        return Ok(ApiResponse<OperationResult>.Ok(await locks.RunAsync(datacenterId, vmId, user, AuditActions.CloudInit,
            async token =>
            {
                var kept = await userData.ApplyAsync(datacenterId, vmId, request, user, token);
                var result = await guests.SetCloudInitAsync(datacenterId, vmId, request, user, token);
                return kept is null ? result : result with { Warning = kept };
            }, ApiHeaders.QueueAccepted(Request.Headers.ContainsKey), ct)));
    }

    /// <summary>Regenerates the cloud-init image (pending changes go into it).</summary>
    /// <response code="200">Image regenerated.</response>
    [HttpPost("regenerate")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RegenerateAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var user = users.Current;
        return Ok(ApiResponse<OperationResult>.Ok(await locks.RunAsync(datacenterId, vmId, user, AuditActions.CloudInit,
            token => guests.RegenerateCloudInitAsync(datacenterId, vmId, user, token), ApiHeaders.QueueAccepted(Request.Headers.ContainsKey), ct)));
    }

    /// <summary>
    ///     Configuration generated by Proxmox (user-data, network-config, meta-data). Reserved for "VM configuration": user-data
    ///     carries the password hash (Linux), or the password in clear text (cloudbase-init, Windows).
    /// </summary>
    /// <response code="200">The three files.</response>
    /// <response code="403">Without the "VM configuration" function on this VM.</response>
    [HttpGet("dump")]
    [Authorize(Roles = UserRoles.ConfigureVm)]
    [Function(Capabilities.VmConfig, Check = FunctionCheck.Guest)]
    [ProducesResponseType(typeof(ApiResponse<CloudInitDumpDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudInitDumpDto>>> DumpAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<CloudInitDumpDto>.Ok(await guests.DumpCloudInitAsync(datacenterId, vmId, ct)));

    /// <summary>
    ///     What lets somebody into the VM (free user-data, run as root at boot; account, password, SSH keys) requires "VM command" on it, in addition to
    ///     "Configuration", as the password set by the agent (<see cref="GuestCommandRight" />). 403 refusal audited.
    /// </summary>
    private async Task RequireAccessRightAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, CancellationToken ct)
    {
        if (access.GuestCommandRefusal(HttpContext, await inventory.FindGuestAsync(datacenterId, vmId, ct)) is { } refusal
            && (request.UserData is not null || CloudInitRules.ChangesAccess(await guests.GetCloudInitAsync(datacenterId, vmId, ct), request)))
            throw refusal;
    }
}

/// <summary>SSH keys of the team (Settings): offered in the Cloud-init window; read by everyone, managed by the administrators.</summary>
[ApiController]
[Route("api/cloudinit/keys")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class CloudInitKeysController(ICloudInitKeyService keys, ICurrentUserAccessor users, IArmingService arming, IDatacenterRepository datacenters)
    : ControllerBase
{
    /// <summary>Keys of the team.</summary>
    /// <response code="200">The keys, by name.</response>
    [HttpGet]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>.Ok(await keys.GetAllAsync(ct)));

    /// <summary>Adds a key (OpenSSH line). Ticked by default, it enters every new VM: an API key must be armed on a production.</summary>
    /// <response code="200">Key added.</response>
    /// <response code="400">Unreadable key.</response>
    /// <response code="409">Key already in the list.</response>
    [HttpPost]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<CloudInitTeamKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudInitTeamKeyDto>>> AddAsync([FromBody] CloudInitTeamKeyRequest request, CancellationToken ct)
    {
        if (request.Default)
            await arming.RequireOnProductionForKeyAsync(users.Current, datacenters, ct);
        return Ok(ApiResponse<CloudInitTeamKeyDto>.Ok(await keys.AddAsync(request, users.Current, ct)));
    }

    /// <summary>Key checked by default or not in the Cloud-init window.</summary>
    /// <response code="200">Key updated.</response>
    [HttpPut("{id:long}/default")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<CloudInitTeamKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CloudInitTeamKeyDto>>> SetDefaultAsync(long id, [FromQuery] bool value, CancellationToken ct)
    {
        await arming.RequireOnProductionForKeyAsync(users.Current, datacenters, ct);
        return Ok(ApiResponse<CloudInitTeamKeyDto>.Ok(await keys.SetDefaultAsync(id, value, users.Current, ct)));
    }

    /// <summary>Removes a key.</summary>
    /// <response code="200">Key removed.</response>
    [HttpDelete("{id:long}")]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [Function(Capabilities.SettingsManage)]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(long id, CancellationToken ct)
    {
        if ((await keys.GetAllAsync(ct)).Any(k => k.Id == id && k.Default))
            await arming.RequireOnProductionForKeyAsync(users.Current, datacenters, ct);
        await keys.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}

