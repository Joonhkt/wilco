using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     SMART of a disk (read-only), PCI/USB hardware of a node and mappings of the datacenter. Creating a mapping
///     requires the token's Mapping.Modify right, arming, and is audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NodeDevicesController(INodeDevicesService devices, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>SMART of a disk of the node, as Proxmox reads it (no test started).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="disk">Disk (/dev/sda).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Verdict and attributes.</response>
    [HttpGet("nodes/{node}/smart")]
    [ProducesResponseType(typeof(ApiResponse<NodeSmartDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSmartDto>>> GetSmartAsync(string datacenterId, string node, [FromQuery] string disk, CancellationToken ct) =>
        Ok(ApiResponse<NodeSmartDto>.Ok(await devices.GetSmartAsync(datacenterId, node, disk, ct)));

    /// <summary>PCI and USB devices of the node, with the IOMMU state and the mappings that cover them.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Hardware.</response>
    [HttpGet("nodes/{node}/devices")]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeHardwareListDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHardwareListDto>>> GetHardwareAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeHardwareListDto>.Ok(await devices.GetHardwareAsync(datacenterId, node, ct)));

    /// <summary>PCI and USB mappings of the datacenter, and whether the token can create some.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Mappings.</response>
    [HttpGet("mappings")]
    [ProducesResponseType(typeof(ApiResponse<HardwareMappingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HardwareMappingsDto>>> GetMappingsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<HardwareMappingsDto>.Ok(await devices.GetMappingsAsync(datacenterId, ct)));

    /// <summary>Creates a PCI or USB mapping (one device per node).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, type, device per node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Mappings read again.</response>
    /// <response code="409">Mapping.Modify right missing or input refused.</response>
    [HttpPost("mappings")]
    [EnableRateLimiting("strict")]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
    [Authorize(Roles = UserRoles.ManageHardwareMappings)]
    [ProducesResponseType(typeof(ApiResponse<HardwareMappingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HardwareMappingsDto>>> CreateMappingAsync(string datacenterId, HardwareMappingCreateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<HardwareMappingsDto>.Ok(await devices.CreateMappingAsync(datacenterId, request, users.Current, ct)));
}
