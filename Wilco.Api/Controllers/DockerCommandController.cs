using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Single command and logs of a Docker container (MCP tools run_docker_command and docker_logs): same checks as the
///     free command of a VM (Infra admin, "VM console" on the Docker host, token carrying the "commands" right ticked on purpose), arming
///     for the command, audit of both.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/docker-command")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.GuestCommand)]
[Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
public sealed class DockerCommandController(IDockerService docker, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Runs the command in the container (docker exec, without terminal) and returns its bounded output and exit code.</summary>
    /// <response code="200">Output, exit code, duration.</response>
    /// <response code="400">Invalid name or command, stopped container, unreachable host.</response>
    /// <response code="403">Missing right, or datacenter locked.</response>
    [HttpPost("exec")]
    [ProducesResponseType(typeof(ApiResponse<GuestCommandResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestCommandResultDto>>> ExecAsync(string datacenterId, int vmId, [FromBody] DockerExecRequest request, CancellationToken ct) =>
        Ok(ApiResponse<GuestCommandResultDto>.Ok(await docker.ExecAsync(datacenterId, vmId, request.Container, request.Command, users.Current, ct)));

    /// <summary>Last lines of the container logs, without following.</summary>
    /// <response code="200">Logs.</response>
    /// <response code="403">Missing right.</response>
    [HttpPost("logs")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<string>>> LogsAsync(string datacenterId, int vmId, [FromBody] DockerLogsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<string>.Ok(await docker.LogsAsync(datacenterId, vmId, request.Container, request.Lines, users.Current, ct)));
}
