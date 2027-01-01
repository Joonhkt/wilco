using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Maintenance SSH key of the nodes (Integrations › Proxmox nodes): created by the application, private key never sent back; installation
///     command to paste on each node, node fingerprints retained at the first connection.
/// </summary>
[ApiController]
[Route("api/node-ssh")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class NodeSshController(INodeSshService ssh, IGuestServicesService services, ICurrentUserAccessor users, IArmingService arming,
    IDatacenterRepository datacenters) : ControllerBase
{
    /// <summary>Key (public), installation command and retained fingerprints.</summary>
    /// <response code="200">Key state.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NodeSshStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSshStatusDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<NodeSshStatusDto>.Ok(await ssh.GetStatusAsync(ct)));

    /// <summary>Creates the key (refused if it already exists); audited.</summary>
    /// <response code="200">Key created.</response>
    /// <response code="409">A key already exists.</response>
    [HttpPost("key")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeSshStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSshStatusDto>>> CreateKeyAsync(CancellationToken ct)
    {
        var status = await ssh.CreateKeyAsync(users.Current, ct);
        // The VMs unreadable for lack of a key are read again right away (not after the retry delay).
        services.RetryUnreadable();
        return Ok(ApiResponse<NodeSshStatusDto>.Ok(status));
    }

    /// <summary>Deletes the key and the retained fingerprints; audited. It still has to be removed from authorized_keys on the nodes.</summary>
    /// <response code="200">Key deleted.</response>
    /// <response code="403">API key, and no production armed for it.</response>
    [HttpDelete("key")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteKeyAsync(CancellationToken ct)
    {
        await arming.RequireOnProductionForKeyAsync(users.Current, datacenters, ct);
        await ssh.DeleteKeyAsync(users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Forgets the retained fingerprint of a node (reinstalled); audited.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fingerprint forgotten.</response>
    [HttpDelete("hosts/{datacenterId}/{node}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ForgetHostAsync(string datacenterId, string node, CancellationToken ct)
    {
        await ssh.ForgetHostAsync(datacenterId, node, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>The person compared the retained fingerprint of a node or a PBS: the changes may go through the key; audited.</summary>
    /// <param name="datacenterId">Datacenter, or PBS server.</param>
    /// <param name="node">Node ("localhost" for a PBS).</param>
    /// <param name="request">Fingerprint shown.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fingerprint confirmed, now or before.</response>
    /// <response code="403">API key.</response>
    /// <response code="409">Another fingerprint is retained.</response>
    [HttpPost("hosts/{datacenterId}/{node}/confirm")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoHostKey))]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ConfirmHostAsync(string datacenterId, string node, [FromBody] HostKeyConfirmRequest request, CancellationToken ct)
    {
        await ssh.ConfirmHostAsync(datacenterId, node, request.Fingerprint, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tries the key on a node (the script's "check" command: nothing is changed); retains the fingerprint the first time.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Result of the trial.</response>
    [HttpPost("test/{datacenterId}/{node}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeSshTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSshTestDto>>> TestAsync(string datacenterId, string node, CancellationToken ct)
    {
        var result = await ssh.TestAsync(datacenterId, node, users.Current, ct);
        // Key accepted: the VMs that remained unreadable are read again within the next minute.
        if (result.Success)
            services.RetryUnreadable();
        return Ok(ApiResponse<NodeSshTestDto>.Ok(result));
    }

    /// <summary>
    ///     Replaces the maintenance script of a joined node or PBS with the application's one ("self-update", on a recent enough script at
    ///     least); arming of the datacenter or PBS, audited.
    /// </summary>
    /// <param name="datacenterId">Datacenter, or PBS server.</param>
    /// <param name="node">Node ("localhost" for a PBS).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Result of the update.</response>
    /// <response code="403">Datacenter or PBS locked.</response>
    [HttpPost("script/{datacenterId}/{node}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeSshTestDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeSshTestDto>>> UpdateScriptAsync(string datacenterId, string node, CancellationToken ct) =>
        Ok(ApiResponse<NodeSshTestDto>.Ok(await ssh.UpdateScriptAsync(datacenterId, node, users.Current, ct)));
}
