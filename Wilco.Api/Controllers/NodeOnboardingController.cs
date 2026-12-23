using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Add a node" wizard (Nodes tab of the datacenter page), Checks, Network and Cluster steps: the new host read and
///     prepared through the maintenance SSH key, then set up like the others once in the cluster. Reserved to node maintenance; each
///     change goes through the datacenter's arming and is audited. Joining the cluster remains "node-join".
/// </summary>
[ApiController]
[Route("api/datacenters/{datacenterId}/node-onboarding")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.AddClusterNodes)]
[Function(Capabilities.NodesMaintenance, Check = FunctionCheck.Datacenter)]
public sealed class NodeOnboardingController(INodeOnboardingService onboarding, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Checks of the new host (versions, repositories, clock, DNS, cards, MTU, Corosync, PBS, 2FA); nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host: name, address, second link.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Checks.</response>
    /// <response code="400">Invalid name or address.</response>
    [HttpPost("checks")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<NodeChecksDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeChecksDto>>> ChecksAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeChecksDto>.Ok(await onboarding.ChecksAsync(datacenterId, request with { Password = null }, users.Current, ct)));

    /// <summary>"Fix" a check through the SSH key (fix recomputed by the API); one job for the package update.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and check code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fixed (checks read again), job started, or host rebooting.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Nothing to fix, or fix refused by the host.</response>
    [HttpPost("fix")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeFixResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeFixResultDto>>> FixAsync(string datacenterId, [FromBody] NodeFixRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeFixResultDto>.Ok(await onboarding.FixAsync(datacenterId, request, users.Current, ct)));

    /// <summary>The SSH key reaches the new host (after a reboot or a network change); nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">True if it answers.</response>
    [HttpPost("reachable")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ReachableAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct) =>
        Ok(ApiResponse<bool>.Ok(await onboarding.ReachableAsync(datacenterId, request with { Password = null }, users.Current, ct)));

    /// <summary>Proposed network (bond, VLAN, jumbo) copied from the model host, and what changes; nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and choices.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Plan.</response>
    [HttpPost("network/plan")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkPlanDto>>> NetworkPlanAsync(string datacenterId, [FromBody] NodeNetworkRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkPlanDto>.Ok(await onboarding.NetworkPlanAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Applies the proposed network; the host goes back to the old one on its own after the delay, unless "Keep".</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and choices.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Applied: time of the automatic rollback.</response>
    /// <response code="403">Datacenter locked.</response>
    /// <response code="409">Plan blocked, nothing to change, or refused by the host.</response>
    [HttpPost("network/apply")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeNetworkApplyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeNetworkApplyDto>>> ApplyNetworkAsync(string datacenterId, [FromBody] NodeNetworkRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeNetworkApplyDto>.Ok(await onboarding.ApplyNetworkAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Keep" the applied network.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Kept.</response>
    /// <response code="409">Nothing pending (already rolled back).</response>
    [HttpPost("network/keep")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> KeepNetworkAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct)
    {
        await onboarding.KeepNetworkAsync(datacenterId, request with { Password = null }, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>"Revert now" to the old network configuration.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Reverted.</response>
    /// <response code="409">Nothing pending (already rolled back).</response>
    [HttpPost("network/revert")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RevertNetworkAsync(string datacenterId, [FromBody] NodeJoinRequest request, CancellationToken ct)
    {
        await onboarding.RevertNetworkAsync(datacenterId, request with { Password = null }, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>iperf3 throughput from the new host to the model host (iperf3 installed if missing).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Throughput.</response>
    [HttpPost("network/iperf")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeIperfDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeIperfDto>>> IperfAsync(string datacenterId, [FromBody] NodeNetworkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeIperfDto>.Ok(await onboarding.IperfAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Cluster step: what is done and what remains; nothing is changed.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State.</response>
    [HttpPost("cluster")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<NodeClusterStateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeClusterStateDto>>> ClusterStateAsync(string datacenterId, [FromBody] NodeStepRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeClusterStateDto>.Ok(await onboarding.ClusterStateAsync(datacenterId, request, users.Current, ct)));

    /// <summary>Opens to the new host the PBS storages reserved to some nodes.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Storages opened.</response>
    [HttpPost("cluster/pbs")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodePbsResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodePbsResultDto>>> AddPbsAsync(string datacenterId, [FromBody] NodeStepRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodePbsResultDto>.Ok(await onboarding.AddPbsAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Cancel": removes the new host from the opened PBS storages.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and storages.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Cancelled.</response>
    [HttpPost("cluster/pbs/undo")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> UndoPbsAsync(string datacenterId, [FromBody] NodePbsUndoRequest request, CancellationToken ct)
    {
        await onboarding.UndoPbsAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Copies the model host's firewall (options and rules) to the new host.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Copied.</response>
    [HttpPost("cluster/firewall")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeFirewallResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeFirewallResultDto>>> CopyFirewallAsync(string datacenterId, [FromBody] NodeStepRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NodeFirewallResultDto>.Ok(await onboarding.CopyFirewallAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Cancel" the copied firewall.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host, added rules and previous state.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Cancelled.</response>
    [HttpPost("cluster/firewall/undo")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> UndoFirewallAsync(string datacenterId, [FromBody] NodeFirewallUndoRequest request, CancellationToken ct)
    {
        await onboarding.UndoFirewallAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Sets up root@pam's TOTP (address shown once as a QR code, never kept; the code read back confirms it).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host, otpauth:// address and code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Set up.</response>
    /// <response code="400">Invalid address or code.</response>
    [HttpPost("cluster/totp")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeTotpResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeTotpResultDto>>> AddTotpAsync(string datacenterId, [FromBody] NodeTotpRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeTotpResultDto>.Ok(await onboarding.AddTotpAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Cancel": removes the TOTP that was set up.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and TOTP identifier.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Removed.</response>
    [HttpPost("cluster/totp/undo")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> UndoTotpAsync(string datacenterId, [FromBody] NodeTotpUndoRequest request, CancellationToken ct)
    {
        await onboarding.UndoTotpAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Linux accounts of the @pam users, Prometheus exporter and governor as on the model host (SSH key).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Set up.</response>
    [HttpPost("cluster/host")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NodeHostExtrasDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NodeHostExtrasDto>>> HostExtrasAsync(string datacenterId, [FromBody] NodeStepRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NodeHostExtrasDto>.Ok(await onboarding.HostExtrasAsync(datacenterId, request, users.Current, ct)));

    /// <summary>"Cancel": removes the accounts and exporter that were installed, puts back the previous governor.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">What was installed.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Cancelled.</response>
    [HttpPost("cluster/host/undo")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> UndoHostExtrasAsync(string datacenterId, [FromBody] NodeHostExtrasUndoRequest request, CancellationToken ct)
    {
        await onboarding.UndoHostExtrasAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>HA test: a running VM migrated to the new host, then brought back (one job).</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">New host and VM.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Job started.</response>
    [HttpPost("cluster/ha-test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<JobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<JobDto>>> HaTestAsync(string datacenterId, [FromBody] NodeHaTestRequest request, CancellationToken ct) =>
        Ok(ApiResponse<JobDto>.Ok(await onboarding.HaTestAsync(datacenterId, request, users.Current, ct)));
}
