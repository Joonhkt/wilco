using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Network report: firewall accesses (entered on the card of their gateway) and UniFi controllers. The secret (API key, password)
///     is kept encrypted and never comes out; read-only towards firewalls and UniFi ("Read now" changes nothing on them).
/// </summary>
[ApiController]
[Route("api/network")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageNetwork)]
[Function(Capabilities.Datacenters)]
public sealed class NetworkAccessController(INetworkAccessService access, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Saves a firewall's access.</summary>
    /// <response code="200">Access saved (without its secret).</response>
    /// <response code="400">Input refused.</response>
    /// <response code="409">The gateway already has a firewall.</response>
    [HttpPost("firewalls")]
    [ProducesResponseType(typeof(ApiResponse<NetworkFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkFirewallDto>>> AddFirewallAsync(NetworkFirewallRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkFirewallDto>.Ok(await access.SaveFirewallAsync(null, request, users.Current, ct)));

    /// <summary>Changes a firewall's access; empty secret: the saved one is kept (same address).</summary>
    /// <response code="200">Access saved.</response>
    /// <response code="404">Unknown access.</response>
    [HttpPut("firewalls/{id}")]
    [ProducesResponseType(typeof(ApiResponse<NetworkFirewallDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkFirewallDto>>> UpdateFirewallAsync(string id, NetworkFirewallRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkFirewallDto>.Ok(await access.SaveFirewallAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a firewall's access.</summary>
    /// <response code="200">Access deleted.</response>
    /// <response code="404">Unknown access.</response>
    [HttpDelete("firewalls/{id}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteFirewallAsync(string id, CancellationToken ct)
    {
        await access.DeleteFirewallAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Reads the firewall's tunnels right away (read-only).</summary>
    /// <response code="200">Outcome of the reading.</response>
    /// <response code="404">Unknown access.</response>
    [HttpPost("firewalls/{id}/read")]
    [ProducesResponseType(typeof(ApiResponse<NetworkAccessTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkAccessTestDto>>> ReadFirewallAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<NetworkAccessTestDto>.Ok(await access.ReadFirewallAsync(id, ct)));

    /// <summary>Saves a UniFi controller.</summary>
    /// <response code="200">Controller saved (without its key).</response>
    /// <response code="400">Input refused.</response>
    [HttpPost("unifi")]
    [ProducesResponseType(typeof(ApiResponse<NetworkUnifiControllerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkUnifiControllerDto>>> AddUnifiAsync(NetworkUnifiRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkUnifiControllerDto>.Ok(await access.SaveUnifiAsync(null, request, users.Current, ct)));

    /// <summary>Changes a UniFi controller; empty key: the saved one is kept (same address).</summary>
    /// <response code="200">Controller saved.</response>
    /// <response code="404">Unknown controller.</response>
    [HttpPut("unifi/{id}")]
    [ProducesResponseType(typeof(ApiResponse<NetworkUnifiControllerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkUnifiControllerDto>>> UpdateUnifiAsync(string id, NetworkUnifiRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NetworkUnifiControllerDto>.Ok(await access.SaveUnifiAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a UniFi controller.</summary>
    /// <response code="200">Controller deleted.</response>
    /// <response code="404">Unknown controller.</response>
    [HttpDelete("unifi/{id}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteUnifiAsync(string id, CancellationToken ct)
    {
        await access.DeleteUnifiAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Reads the UniFi controller right away (read-only).</summary>
    /// <response code="200">Outcome of the reading.</response>
    /// <response code="404">Unknown controller.</response>
    [HttpPost("unifi/{id}/read")]
    [ProducesResponseType(typeof(ApiResponse<NetworkAccessTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NetworkAccessTestDto>>> ReadUnifiAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<NetworkAccessTestDto>.Ok(await access.ReadUnifiAsync(id, ct)));
}
