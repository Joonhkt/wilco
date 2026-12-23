using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "New LXC › Helper-Scripts script": the script runs as root on the host, hence node maintenance on the whole
///     datacenter (role and function checked here), in addition to VM creation (checked by the service). The catalog is read on NewVmController.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/new-vm")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.LaunchHelperScripts)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class HelperScriptController(INewVmService newVm, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>
    ///     Runs a Helper-Scripts script: everything is checked again (arming first), then a job runs the script on the node through the
    ///     maintenance SSH key, without questions, output followed live, and checks the container.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Script, name, VNet and IP, node, storage, size, vCPU, RAM.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    /// <response code="400">Unknown script, invalid name, IP, storage or resources.</response>
    /// <response code="403">Without node maintenance or VM creation on the whole datacenter.</response>
    /// <response code="409">Datacenter locked, SSH key absent or never tried on the node, IP taken, storage full.</response>
    [HttpPost("helper-script")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> LaunchHelperScriptAsync(string datacenterId, [FromBody] HelperScriptRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await newVm.LaunchHelperScriptAsync(datacenterId, request, users.Current, ct)));
}
