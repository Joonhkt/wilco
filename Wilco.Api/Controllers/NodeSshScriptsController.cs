using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     SSH key script outside Integrations (node page, Health, Nodes tab, Cluster menu): script version of each joined
///     host, and launch on a PBS (a datacenter: <c>all-nodes/scripts</c>). Launch: arming required, refusal audited.
/// </summary>
[ApiController]
[EnableRateLimiting("standard")]
[Produces("application/json")]
public sealed class NodeSshScriptsController(IClusterNodeOpsService ops, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Hosts joined through the key (datacenters read entirely, PBS): script version read at the last contact, nothing is read again.</summary>
    /// <param name="datacenterId">Optional: a single datacenter (its nodes, without the others or the PBS); the installation command is returned if it has no joined host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Hosts and targeted version.</response>
    [HttpGet("api/node-ssh-scripts")]
    [Authorize(Roles = UserRoles.ReadInventory)]
    [Function(Capabilities.Infrastructure)]
    [ProducesResponseType(typeof(ApiResponse<NodeSshScriptHostsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSshScriptHostsDto>>> GetAsync([FromQuery] string? datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<NodeSshScriptHostsDto>.Ok(await ops.ScriptHostsAsync(datacenterId, ct)));

    /// <summary>SSH script and banner of a PBS server (checked features): one job.</summary>
    /// <param name="serverId">PBS server.</param>
    /// <param name="request">Checked features (optional: both).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="403">PBS locked.</response>
    /// <response code="409">No key, PBS not joined, nothing to do, or already running.</response>
    [HttpPost("api/pbs/{serverId}/scripts")]
    [EnableRateLimiting("bulk")]
    [Authorize(Roles = UserRoles.OperatePbs)]
    [Function(Capabilities.PbsOperate, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> StartPbsAsync(string serverId, [FromBody] NodeScriptsRequest? request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await ops.StartPbsScriptsAsync(serverId, request, users.Current, ct)));
}
