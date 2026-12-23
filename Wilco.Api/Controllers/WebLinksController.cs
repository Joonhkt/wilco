using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Web links to the Proxmox VE and PBS interfaces: generated when each datacenter and PBS server is added (nodes and their IP,
///     datastores), then read from the database; the page never reads Proxmox again. A datacenter of which the caller only sees a pool or VMs is
///     not there (its address is not given to them), PBS servers require their reading.
/// </summary>
[ApiController]
[Route("api/links")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadInventory)]
[Function(Capabilities.Infrastructure)]
public sealed class WebLinksController(IWebLinksService links, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Kept links of the caller's datacenters and PBS servers (no call to Proxmox).</summary>
    /// <response code="200">Links, per datacenter then per PBS server.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<EndpointLinksDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<EndpointLinksDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<EndpointLinksDto>>.Ok(await links.GetAsync(users.Current, ct)));

    /// <summary>Regenerates the links of a datacenter or PBS server: nodes or datastores read again from Proxmox, then kept.</summary>
    /// <param name="id">Datacenter or PBS server.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Links regenerated.</response>
    /// <response code="404">Unknown access point.</response>
    [HttpPost("{id}/generate")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.ManageDatacenters)]
    [Function(Capabilities.Datacenters)]
    [ProducesResponseType(typeof(ApiResponse<EndpointLinksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EndpointLinksDto>>> GenerateAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<EndpointLinksDto>.Ok(await links.RegenerateAsync(id, users.Current, ct)));
}
