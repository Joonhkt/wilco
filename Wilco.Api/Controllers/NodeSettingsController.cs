using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Repositories, NTP and DNS of a node in place (node page, "Set up the host"): the checks of "Add a node" replayed
///     on it, and "Set up" through the SSH key under the datacenter's arming, audited (success and failure).
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/nodes/{node}/settings")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadNodeHardware)]
[Function(Capabilities.Infrastructure, Check = FunctionCheck.Datacenter)]
public sealed class NodeSettingsController(INodeOnboardingService onboarding, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Repositories, NTP and DNS of the node, compared with the other nodes; nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node of the cluster.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">The three checks (codes repos, clock, dns).</response>
    /// <response code="404">Unknown node.</response>
    [HttpGet]
    [Function(Capabilities.Infrastructure, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeChecksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeChecksDto>>> GetAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeChecksDto>.Ok(await onboarding.SettingsAsync(datacenterId, node, users.Current, ct)));

    /// <summary>"Set up" a setting: the fix is recomputed here and goes through the SSH key (arming, audit).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node of the cluster.</param>
    /// <param name="code">repos, clock or dns.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Set up; checks read again.</response>
    /// <response code="400">Unknown code.</response>
    /// <response code="409">Nothing to set up, datacenter not armed or command refused.</response>
    [HttpPost("{code}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.MaintainNodes)]
    [Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Node)]
    [ProducesResponseType(typeof(ApiResponse<NodeFixResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeFixResultDto>>> FixAsync(string datacenterId, string node, string code, CancellationToken ct) =>
        Ok(ApiResponse<NodeFixResultDto>.Ok(await onboarding.FixSettingAsync(datacenterId, node, code, users.Current, ct)));
}
