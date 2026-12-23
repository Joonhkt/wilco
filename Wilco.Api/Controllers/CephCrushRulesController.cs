using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "CRUSH rules" tab of the Ceph page: create, edit, delete a rule. The list is read in the Ceph view
///     (<see cref="CephOverviewDto.CrushRules" />); each action is a job, validated again against Ceph read again, armed and audited.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/ceph/rules")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageCeph)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class CephCrushRulesController(ICephSetupService setup, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>"New CRUSH rule" (no. 32·76): one copy per level under a root, optional disk class.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Name, root, level, class.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Name taken or invalid, root, level or class absent from the tree.</response>
    /// <response code="409">Ceph operation in progress, unreadable map, missing SSH key or production datacenter not armed.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> CreateAsync(string datacenterId, [FromBody] CephCrushRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.CreateCrushRuleAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Edit" (no. 32·77): rule rebuilt under a temporary name, pools switched one by one, old one removed, new one renamed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="rule">Modified rule (its name stays).</param>
    /// <param name="request">Wanted root, level, class.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Read-only rule, field refused, nothing changes, or Ceph not healthy while pools are going to move.</response>
    /// <response code="409">Ceph operation in progress, unreadable map, missing SSH key or production datacenter not armed.</response>
    [HttpPut("{rule}")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> EditAsync(string datacenterId, string rule, [FromBody] CephCrushRuleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.EditCrushRuleAsync(datacenterId, rule, request, users.Current, ct)));

    /// <summary>"Delete" (no. 32·78): refused for the default rule and as long as a pool uses it.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="rule">Rule.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Unknown rule, default one, or used by a pool.</response>
    /// <response code="409">Ceph operation in progress, unreadable map, missing SSH key or production datacenter not armed.</response>
    [HttpDelete("{rule}")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> DeleteAsync(string datacenterId, string rule, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await setup.DeleteCrushRuleAsync(datacenterId, rule, users.Current, ct)));
}
