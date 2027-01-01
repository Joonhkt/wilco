using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     SDN of a datacenter (SDN page): zones, VNets, subnets and pending changes; create, edit, delete (configuration,
///     armed and audited), "Apply" and "New VNet" (jobs, refused if a bridge is missing on a node).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/sdn")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class SdnController(ISdnService sdn, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Zones, VNets, subnets (with the pending changes), nodes (bridges, zone state) and running SDN job. Nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Page (Error if the SDN cannot be read).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<SdnPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SdnPageDto>>> GetAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<SdnPageDto>.Ok(await sdn.GetPageAsync(datacenterId, ct)));

    /// <summary>Creates a zone (simple, vlan or vxlan): configuration only, to be applied afterwards.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Zone.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Zone written.</response>
    /// <response code="400">Invalid zone.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Zone already exists, or SDN job running.</response>
    [HttpPost("zones")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateZoneAsync(string datacenterId, [FromBody] SdnZoneRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveZoneAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Edits a zone (bridge, peers, MTU, DHCP; type unchanged).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="zone">Zone.</param>
    /// <param name="request">Values.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Zone written.</response>
    /// <response code="404">Unknown zone.</response>
    [HttpPut("zones/{zone}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateZoneAsync(string datacenterId, string zone, [FromBody] SdnZoneRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveZoneAsync(datacenterId, zone, request, users.Current, ct)));

    /// <summary>Deletes a zone without a VNet (name typed again).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="zone">Zone.</param>
    /// <param name="request">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Zone deleted from the configuration.</response>
    /// <response code="409">Zone still in use.</response>
    [HttpPost("zones/{zone}/delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteZoneAsync(string datacenterId, string zone, [FromBody] SdnDeleteRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.DeleteAsync(datacenterId, SdnKind.Zone, zone, null, request, users.Current, ct)));

    /// <summary>Creates a VNet (zone, number, alias).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">VNet.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">VNet written.</response>
    /// <response code="409">VNet already exists, number already taken, or SDN job running.</response>
    [HttpPost("vnets")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateVnetAsync(string datacenterId, [FromBody] SdnVnetRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveVnetAsync(datacenterId, null, request, users.Current, ct)));

    /// <summary>Edits a VNet.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">VNet.</param>
    /// <param name="request">Values.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">VNet written.</response>
    [HttpPut("vnets/{vnet}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateVnetAsync(string datacenterId, string vnet, [FromBody] SdnVnetRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveVnetAsync(datacenterId, vnet, request, users.Current, ct)));

    /// <summary>Deletes a VNet without a subnet (name typed again).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">VNet.</param>
    /// <param name="request">Name typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">VNet deleted from the configuration.</response>
    [HttpPost("vnets/{vnet}/delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteVnetAsync(string datacenterId, string vnet, [FromBody] SdnDeleteRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.DeleteAsync(datacenterId, SdnKind.Vnet, vnet, null, request, users.Current, ct)));

    /// <summary>Creates a subnet of a VNet (network, gateway, SNAT, DHCP range).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">VNet.</param>
    /// <param name="request">Subnet.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Subnet written.</response>
    [HttpPost("vnets/{vnet}/subnets")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> CreateSubnetAsync(string datacenterId, string vnet, [FromBody] SdnSubnetRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveSubnetAsync(datacenterId, vnet, null, request, users.Current, ct)));

    /// <summary>Edits a subnet (network unchanged).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">VNet.</param>
    /// <param name="subnet">Proxmox identifier of the subnet.</param>
    /// <param name="request">Values.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Subnet written.</response>
    [HttpPut("vnets/{vnet}/subnets/{subnet}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> UpdateSubnetAsync(string datacenterId, string vnet, string subnet,
        [FromBody] SdnSubnetRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.SaveSubnetAsync(datacenterId, vnet, subnet, request, users.Current, ct)));

    /// <summary>Deletes a subnet (network typed again).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="vnet">VNet.</param>
    /// <param name="subnet">Proxmox identifier of the subnet.</param>
    /// <param name="request">Network typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Subnet deleted from the configuration.</response>
    [HttpPost("vnets/{vnet}/subnets/{subnet}/delete")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> DeleteSubnetAsync(string datacenterId, string vnet, string subnet,
        [FromBody] SdnDeleteRequest request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.DeleteAsync(datacenterId, SdnKind.Subnet, subnet, vnet, request, users.Current, ct)));

    /// <summary>Addresses of a VNet (IPAM of its zone): reserved, used, first free one (read).</summary>
    /// <response code="200">Addresses (Error if the IPAM cannot be read or is external).</response>
    [HttpGet("vnets/{vnet}/ips")]
    [ProducesResponseType(typeof(ApiResponse<SdnVnetIpsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SdnVnetIpsDto>>> GetVnetIpsAsync(string datacenterId, string vnet, CancellationToken ct) =>
        Ok(ApiResponse<SdnVnetIpsDto>.Ok(await sdn.GetVnetIpsAsync(datacenterId, vnet, ct)));

    /// <summary>Reserves an address in the VNet's IPAM: address of the subnet, optional MAC.</summary>
    /// <response code="200">Address reserved.</response>
    /// <response code="400">Address outside the VNet or already taken.</response>
    [HttpPost("vnets/{vnet}/ips")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ReserveIpAsync(string datacenterId, string vnet, [FromBody] SdnIpRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.ReserveIpAsync(datacenterId, vnet, request, users.Current, ct)));

    /// <summary>Releases an address reserved by hand; a VM address or a gateway is refused.</summary>
    /// <response code="200">Address released.</response>
    /// <response code="409">Unknown address, or one that cannot be released.</response>
    [HttpPost("vnets/{vnet}/ips/release")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ReleaseIpAsync(string datacenterId, string vnet, [FromBody] SdnIpRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.ReleaseIpAsync(datacenterId, vnet, request, users.Current, ct)));

    /// <summary>"Apply": a job that checks the nodes and bridges, applies (PUT /cluster/sdn) then waits for each node to be up to date.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Fingerprint of the changes shown (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Bridge missing on a node, node unreachable or with network changes pending, changes other than those shown, nothing to apply, or job running.</response>
    [HttpPost("apply")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> ApplyAsync(string datacenterId, [FromBody] SdnApplyRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await sdn.ApplyAsync(datacenterId, users.Current, ct, request?.Shown)));

    /// <summary>"Discard the changes": the pending configuration set back to the one in place (POST /cluster/sdn/rollback, PVE 8.4+).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Fingerprint of the changes shown (optional).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Changes discarded.</response>
    /// <response code="409">Nothing pending, changes other than those shown, or SDN job running.</response>
    [HttpPost("rollback")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RollbackAsync(string datacenterId, [FromBody] SdnApplyRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await sdn.RollbackAsync(datacenterId, users.Current, ct, request?.Shown)));

    /// <summary>
    ///     "New VNet": existing or newly created zone (on a bridge present on every node), VNet and subnet, then applied to every
    ///     node, each one checked (one job). The network of the hosts is never changed.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Zone, VNet, subnet.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="409">Bridge missing on a node, number taken, name taken, overlapping network, gateway outside the network, or SDN job running.</response>
    [HttpPost("new-vnet")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageSdn)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateVnetJobAsync(string datacenterId, [FromBody] SdnNewVnetRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await sdn.CreateVnetAsync(datacenterId, request, users.Current, ct)));
}
