using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Check rights" of a host: Proxmox node (token on this node, maintenance key) and Docker host (connection,
///     docker group, plugins, stacks folder). Read-only: nothing is written on the host; PBS keeps its own diagnosis (PBS page).
/// </summary>
[ApiController]
[Route("api/host-rights")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageDatacenters)]
[Function(Capabilities.Datacenters, Check = FunctionCheck.Datacenter)]
public sealed class HostRightsController(IHostRightsService rights, IDockerService docker, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Rights of the datacenter token on this node, then the maintenance key (tried only if the node is already joined).</summary>
    /// <response code="200">Node rights (without secret).</response>
    /// <response code="404">Unknown datacenter or node.</response>
    [HttpGet("nodes/{datacenterId}/{node}")]
    [ProducesResponseType(typeof(ApiResponse<HostRightsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostRightsDto>>> NodeAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<HostRightsDto>.Ok(await rights.NodeAsync(datacenterId, node, users.Current, ct)));

    /// <summary>Rights of the SSH account on the Docker host, function by function (read-only probe, traced like "Test").</summary>
    /// <response code="200">Host rights (without secret).</response>
    /// <response code="404">Unknown Docker host.</response>
    [HttpGet("docker/{datacenterId}/{vmId:int}")]
    [ProducesResponseType(typeof(ApiResponse<HostRightsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<HostRightsDto>>> DockerAsync(string datacenterId, int vmId, CancellationToken ct) =>
        Ok(ApiResponse<HostRightsDto>.Ok(await docker.RightsAsync(datacenterId, vmId, users.Current, ct)));
}
