using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Run" a read command proposed by the AI in a conversation: strict allow list checked again here then on the
///     node, arming, audit (success and failure). In the VM or container: "VM command" function on the VM; on the node, in addition,
///     "Node maintenance" on the datacenter.
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/guests/{vmId:int}/ai-command")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
// Reading /etc in the guest (Kubernetes admin.conf…) amounts to root in the guest: "VM command" function.
[Authorize(Roles = UserRoles.GuestCommand)]
[Function(Capabilities.VmCommand, Check = FunctionCheck.Guest)]
public sealed class AiCommandController(IAiCommandService commands, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Runs the command (read from the allow list) and returns its output, secrets masked, 64 KB at most.</summary>
    /// <response code="200">Output and exit code.</response>
    /// <response code="400">Command outside the allow list, or conversation that does not target this VM.</response>
    /// <response code="403">Missing right (node: "Node maintenance").</response>
    /// <response code="404">Unknown conversation or another person's.</response>
    /// <response code="409">Datacenter locked, or command not run (node unreachable, old script).</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<AiCommandRunDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiCommandRunDto>>> RunAsync(string datacenterId, int vmId, [FromBody] AiCommandRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiCommandRunDto>.Ok(await commands.RunAsync(datacenterId, vmId, request, users.Current, ct)));
}
