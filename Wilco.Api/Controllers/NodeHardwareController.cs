using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Hardware of a host, outside Proxmox, through its management card (iDRAC, iLO, Redfish, IPMI): Hardware step of "Add a node" and node
///     page. Reading of firmwares (Redfish) and power state; saved card (password never sent back); start and clean
///     shutdown of the host, firmware update under the datacenter's arming, audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/nodes/{node}/hardware")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadNodeHardware)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NodeHardwareController(INodeHardwareService hardware, INodeSpecsService specs, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Saved card and hardware read through it (power state, model, firmwares compared with the catalog); nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node (even not yet in the cluster).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Hardware; card unreachable: its message in Error.</response>
    [HttpGet]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareDto>>> GetAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareDto>.Ok(await hardware.GetAsync(datacenterId, node, ct)));

    /// <summary>
    ///     Hardware of the host to size an upgrade: processor (model, nominal and read frequencies, cores), memory (total; type and speed
    ///     through the management card), disks (NVMe, SATA, SAS, HDD). Read-only; an unreadable part stays empty, without error.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Hardware read.</response>
    [HttpGet("specs")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareSpecs>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareSpecs>>> GetSpecsAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareSpecs>.Ok(await specs.GetAsync(datacenterId, node, ct)));

    /// <summary>Saves the management card (password encrypted; empty: kept if the address and account stay); audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Type, address, account, password.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Card saved; hardware read again.</response>
    /// <response code="400">Invalid card.</response>
    [HttpPut("card")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareDto>>> SaveCardAsync(string datacenterId, string node, [FromBody] ManagementCardRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareDto>.Ok(await hardware.SaveCardAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>"Test": reads the entered card without saving or changing anything (empty password: the saved one); audited, failure included.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Type, address, account, password.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Result: succeeded, or the reason for the failure.</response>
    /// <response code="400">Invalid card.</response>
    [HttpPost("card/test")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<ManagementCardTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ManagementCardTestDto>>> TestCardAsync(string datacenterId, string node, [FromBody] ManagementCardRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ManagementCardTestDto>.Ok(await hardware.TestCardAsync(datacenterId, node, request, users.Current, ct)));

    /// <summary>Removes the node's management card; audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Card removed.</response>
    /// <response code="404">No card.</response>
    [HttpDelete("card")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteCardAsync(string datacenterId, string node, CancellationToken ct)
    {
        await hardware.DeleteCardAsync(datacenterId, node, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Starts the powered-off host through its card (Redfish ComputerSystem.Reset "On"): arming, audit (refusals included).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Start requested; hardware read again.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No card, host already powered on, start not offered.</response>
    /// <response code="502">Card unreachable or refusal.</response>
    [HttpPost("power-on")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareDto>>> PowerOnAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareDto>.Ok(await hardware.PowerOnAsync(datacenterId, node, users.Current, ct)));

    /// <summary>
    ///     Cleanly shuts down the powered-on host through its card (Redfish ComputerSystem.Reset "GracefulShutdown", IPMI Chassis Control soft): refused
    ///     if VMs are running on it; arming, audit (refusals included).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Shutdown requested; hardware read again.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No card, host already powered off, VMs running, shutdown not offered.</response>
    /// <response code="502">Card unreachable or refusal.</response>
    [HttpPost("power-off")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareDto>>> PowerOffAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareDto>.Ok(await hardware.PowerOffAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Last entries of the card's event log, most recent first; read-only, nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Entries (empty: empty log).</response>
    /// <response code="409">No card.</response>
    /// <response code="502">Card unreachable.</response>
    [HttpGet("events")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<HardwareEventDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<HardwareEventDto>>>> GetEventsAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<HardwareEventDto>>.Ok(await hardware.EventsAsync(datacenterId, node, ct)));

    /// <summary>
    ///     Force-restarts a frozen host through its card (IPMI power cycle, Redfish PowerCycle otherwise ForceRestart): refused if it still
    ///     answers Proxmox, if it is powered off or if VMs are running on it; arming, NodePowerCycle audit (refusals included).
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Restart requested; hardware read again.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No card, node online for Proxmox, host powered off, VMs running, restart not offered.</response>
    /// <response code="502">Card unreachable or refusal.</response>
    [HttpPost("power-cycle")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareDto>>> PowerCycleAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareDto>.Ok(await hardware.PowerCycleAsync(datacenterId, node, users.Current, ct)));

    /// <summary>
    ///     Updates the chosen firmwares (otherwise all those to update): empty node, one job (one firmware at a time, host reboot if
    ///     an update is waiting for it); running VMs, refused except "Empty then update" (Drain: the node Maintenance, with firmwares instead
    ///     of packages). Arming, audit.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Lines to update (keys), or nothing: all.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">No card (or IPMI), nothing to update, update already in progress, running VMs without Drain, maintenance refused.</response>
    /// <response code="502">Card unreachable.</response>
    [HttpPost("firmware-update")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNodeHardware)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> UpdateFirmwareAsync(string datacenterId, string node, [FromBody] FirmwareUpdateRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await hardware.UpdateFirmwareAsync(datacenterId, node, request, users.Current, ct)));
}
