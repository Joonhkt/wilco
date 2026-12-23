using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Compose an environment", network part: client number and VLANs of the zones computed and checked, then the network deployed by OpenTofu
///     (run by Semaphore or Terrakube, plan reviewed, any destruction refused). "Deploy a client" right checked again by the service on the
///     targeted datacenter; run armed and recorded, refusals included.
/// </summary>
[ApiController]
[Route("api/clients-network")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.DeployClients)]
[Function(Capabilities.ClientsDeploy)]
public sealed class ClientsNetworkController(IClientNetworkDeployService network, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>Allowed client datacenters, next free client number, launchers ready or not (read-only).</summary>
    /// <response code="200">Setup (what is missing is in <c>Error</c> or in the problem of each launcher).</response>
    [HttpGet("setup")]
    [ProducesResponseType(typeof(ApiResponse<ClientNetworkDeploySetupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientNetworkDeploySetupDto>>> GetSetupAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientNetworkDeploySetupDto>.Ok(await network.GetSetupAsync(Access, ct)));

    /// <summary>What will be created (pool, 3 VLANs, ranges, workspace) and the collisions, without writing anything.</summary>
    /// <param name="request">Datacenter, code, name, client number (empty: the next free one).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan and collisions.</response>
    /// <response code="400">Invalid input or datacenter that does not host clients.</response>
    /// <response code="403">"Deploy a client" missing on this datacenter.</response>
    [HttpPost("plan")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<ClientNetworkDeployPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientNetworkDeployPlanDto>>> PlanAsync([FromBody] ClientNetworkDeployRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientNetworkDeployPlanDto>.Ok(await network.PlanAsync(request, Access, ct)));

    /// <summary>Starts the network job: OpenTofu plan reviewed (any destruction refused), then its application; inactive page set up.</summary>
    /// <param name="request">Datacenter, code, name, client number, launcher, code typed again ("code-NN").</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Invalid input, code not typed again, launcher not ready.</response>
    /// <response code="403">Missing right or datacenter not armed.</response>
    /// <response code="409">Collision (client number, VNet, pool, code).</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DeployAsync([FromBody] ClientNetworkDeployRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await network.DeployAsync(request, users.Current, Access, ct)));
}
