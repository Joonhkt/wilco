using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Network report (Reports › Network): hosts, addresses, networks and gateways of the datacenters read entirely (and of the PBS for whoever
///     reads them), VMs per VLAN, open ports; devices, tunnels and VLAN names entered by hand. Read-only towards Proxmox.
/// </summary>
[ApiController]
[Route("api/network")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class NetworkController(INetworkService network, IJobRunner jobs, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Network report, readings kept for the time set in Settings. refresh=true ("Read now"): a re-read job,
    ///     in the caller's name, seen in Tasks; the response arrives when it ends.
    /// </summary>
    /// <param name="refresh">Read Proxmox and the PBS again right away.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Report.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NetworkReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkReportDto>>> GetAsync([FromQuery] bool refresh, CancellationToken ct)
    {
        if (!refresh)
            return Ok(ApiResponse<NetworkReportDto>.Ok(await network.GetReportAsync(false, ct)));
        NetworkReportDto? report = null;
        await jobs.RunReadAsync(Messages.ReportRead_Network, users.Current,
            [(Messages.ReportRead_NetworkStep, async token => report = await network.GetReportAsync(true, token))], ct);
        return Ok(ApiResponse<NetworkReportDto>.Ok(report!));
    }

    /// <summary>Adds a device (gateway, firewall, router, switch).</summary>
    /// <response code="200">Device added.</response>
    /// <response code="400">Input refused.</response>
    /// <response code="409">Address already given to another device.</response>
    [HttpPost("devices")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<NetworkDeviceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkDeviceDto>>> AddDeviceAsync(NetworkDeviceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkDeviceDto>.Ok(await network.SaveDeviceAsync(null, request, users.Current, ct)));

    /// <summary>Changes a device.</summary>
    /// <response code="200">Device changed.</response>
    /// <response code="404">Unknown device.</response>
    [HttpPut("devices/{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<NetworkDeviceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkDeviceDto>>> UpdateDeviceAsync(string id, NetworkDeviceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkDeviceDto>.Ok(await network.SaveDeviceAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a device.</summary>
    /// <response code="200">Device deleted.</response>
    /// <response code="404">Unknown device.</response>
    [HttpDelete("devices/{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteDeviceAsync(string id, CancellationToken ct)
    {
        await network.DeleteDeviceAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Declares an IPsec VPN tunnel (ends and linked networks).</summary>
    /// <response code="200">Tunnel declared.</response>
    /// <response code="400">Input refused.</response>
    [HttpPost("tunnels")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<NetworkTunnelRecordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkTunnelRecordDto>>> AddTunnelAsync(NetworkTunnelRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkTunnelRecordDto>.Ok(await network.SaveTunnelAsync(null, request, users.Current, ct)));

    /// <summary>Changes a declared tunnel.</summary>
    /// <response code="200">Tunnel changed.</response>
    /// <response code="404">Unknown tunnel.</response>
    [HttpPut("tunnels/{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<NetworkTunnelRecordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkTunnelRecordDto>>> UpdateTunnelAsync(string id, NetworkTunnelRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkTunnelRecordDto>.Ok(await network.SaveTunnelAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a declared tunnel.</summary>
    /// <response code="200">Tunnel deleted.</response>
    /// <response code="404">Unknown tunnel.</response>
    [HttpDelete("tunnels/{id}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteTunnelAsync(string id, CancellationToken ct)
    {
        await network.DeleteTunnelAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Names a VLAN of a datacenter and gives it a color; empty, it gets back the default ones.</summary>
    /// <response code="200">VLAN saved.</response>
    /// <response code="400">Input refused.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpPut("datacenters/{datacenterId}/vlans/{tag:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageNetwork)]
    [Function(Capabilities.Datacenters, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<NetworkVlanSettingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkVlanSettingDto>>> SaveVlanAsync(string datacenterId, int tag, NetworkVlanRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NetworkVlanSettingDto>.Ok(await network.SaveVlanAsync(datacenterId, tag, request, users.Current, ct)));
}
