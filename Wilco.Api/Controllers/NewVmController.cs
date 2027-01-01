using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "New VM…" of the inventory: choices (VNets and proposed last number of the IP, nodes, storages, ISOs), check of the last
///     number of the IP as it is typed, then creation as a job (empty VM installed from the ISO, start). The function is checked somewhere
///     in the datacenter (a pool that is a member of an object group is enough, choices and submission narrowed to its resources, IResourceScope);
///     containers and Helper-Scripts scripts: whole datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/new-vm")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.CreateVm)]
[Function(Capabilities.VmCreate, Check = FunctionCheck.InDatacenter)]
public sealed class NewVmController(INewVmService newVm, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>SDN VNets whose network is known (start of the IP, first free number), nodes, storages, ISOs and proposed values.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Choices.</response>
    [HttpGet("options")]
    [ProducesResponseType(typeof(ApiResponse<NewVmOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NewVmOptionsDto>>> OptionsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NewVmOptionsDto>.Ok(await newVm.GetOptionsAsync(datacenterId, ct)));

    /// <summary>
    ///     Checks the last number of the IP on a VNet: VM number derived from the IP, and a short refusal if there is one (who holds the address: a VM or
    ///     a node of any datacenter, a UniFi device); if free, the address is pinged from the chosen node.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">SDN VNet.</param>
    /// <param name="octet">Last number of the entered IP.</param>
    /// <param name="node">Chosen node, from which the address is pinged (none: no ping).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Check.</response>
    /// <response code="404">Unknown VNet.</response>
    [HttpGet("check")]
    [ProducesResponseType(typeof(ApiResponse<NewVmCheckDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NewVmCheckDto>>> CheckAsync(string datacenterId, [FromQuery] string? vnet, [FromQuery] int octet,
        [FromQuery] string? node, CancellationToken ct) =>
        Ok(ApiResponse<NewVmCheckDto>.Ok(await newVm.CheckAsync(datacenterId, vnet, octet, node, users.Current, ct)));

    /// <summary>Creates the VM: everything is checked again, then a job creates the empty VM (new disk, ISO, VNet or bridge) and starts it if asked.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, VNet and last number of the IP, or bridge, node, disk storage and size, ISO, vCPU, RAM, start.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid name, IP, storage, ISO or resources.</response>
    /// <response code="409">IP or number already taken, node unavailable, storage full, datacenter locked.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateAsync(string datacenterId, [FromBody] NewVmRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await newVm.CreateAsync(datacenterId, request, users.Current, ct)));

    /// <summary>
    ///     Creates an LXC: everything is checked again, then a job downloads the template if it is missing, creates the container (fixed IP of
    ///     the VNet, or bridge, mount points) and starts it if asked.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, template, VNet and IP, or bridge, node, disks, vCPU, RAM, root access, start.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid name, template, IP, disks, resources or access.</response>
    /// <response code="409">IP or number already taken, node unavailable, storage full, datacenter locked.</response>
    [HttpPost("lxc")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateContainerAsync(string datacenterId, [FromBody] NewLxcRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await newVm.CreateContainerAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Kept Helper-Scripts catalog: LXC scripts from community-scripts, read again in the background every night, never at this reading.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Catalog (empty if it has never been read).</response>
    [HttpGet("helper-scripts")]
    [Function(Capabilities.VmCreate, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<HelperScriptCatalogDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HelperScriptCatalogDto>>> HelperScriptsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<HelperScriptCatalogDto>.Ok(await newVm.GetHelperScriptsAsync(datacenterId, ct)));
}
