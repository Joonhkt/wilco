using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Add a node" wizard ---

    private static string Onboarding(string datacenterId, string action) => $"/datacenters/{E(datacenterId)}/node-onboarding/{action}";

    public Task<ApiResponse<NodeChecksDto>> GetNodeChecksAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<NodeChecksDto>(Onboarding(datacenterId, "checks"), request with { Password = null }, ct);

    public Task<ApiResponse<NodeFixResultDto>> FixNodeCheckAsync(string datacenterId, NodeFixRequest request, CancellationToken ct = default) =>
        PostAsync<NodeFixResultDto>(Onboarding(datacenterId, "fix"), request, ct);

    public Task<ApiResponse<NodeChecksDto>> GetNodeSettingsAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeChecksDto>($"{NodePath(datacenterId, node)}/settings", ct);

    public Task<ApiResponse<NodeFixResultDto>> FixNodeSettingAsync(string datacenterId, string node, string code, CancellationToken ct = default) =>
        PostAsync<NodeFixResultDto>($"{NodePath(datacenterId, node)}/settings/{E(code)}", new { }, ct);

    public Task<ApiResponse<bool>> IsNodeReachableAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "reachable"), request with { Password = null }, ct);

    public Task<ApiResponse<NodeNetworkPlanDto>> GetNodeNetworkPlanAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default) =>
        PostAsync<NodeNetworkPlanDto>(Onboarding(datacenterId, "network/plan"), request, ct);

    public Task<ApiResponse<NodeNetworkApplyDto>> ApplyNodeNetworkAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default) =>
        PostAsync<NodeNetworkApplyDto>(Onboarding(datacenterId, "network/apply"), request, ct);

    public Task<ApiResponse<bool>> KeepNodeNetworkAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "network/keep"), request with { Password = null }, ct);

    public Task<ApiResponse<bool>> RevertNodeNetworkAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "network/revert"), request with { Password = null }, ct);

    public Task<ApiResponse<NodeIperfDto>> RunNodeIperfAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default) =>
        PostAsync<NodeIperfDto>(Onboarding(datacenterId, "network/iperf"), request, ct);

    public Task<ApiResponse<NodeClusterStateDto>> GetNodeClusterStateAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default) =>
        PostAsync<NodeClusterStateDto>(Onboarding(datacenterId, "cluster"), request, ct);

    public Task<ApiResponse<NodePbsResultDto>> AddNodePbsAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default) =>
        PostAsync<NodePbsResultDto>(Onboarding(datacenterId, "cluster/pbs"), request, ct);

    public Task<ApiResponse<bool>> UndoNodePbsAsync(string datacenterId, NodePbsUndoRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "cluster/pbs/undo"), request, ct);

    public Task<ApiResponse<NodeFirewallResultDto>> CopyNodeFirewallAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default) =>
        PostAsync<NodeFirewallResultDto>(Onboarding(datacenterId, "cluster/firewall"), request, ct);

    public Task<ApiResponse<bool>> UndoNodeFirewallAsync(string datacenterId, NodeFirewallUndoRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "cluster/firewall/undo"), request, ct);

    public Task<ApiResponse<NodeTotpResultDto>> AddRootTotpAsync(string datacenterId, NodeTotpRequest request, CancellationToken ct = default) =>
        PostAsync<NodeTotpResultDto>(Onboarding(datacenterId, "cluster/totp"), request, ct);

    public Task<ApiResponse<bool>> UndoRootTotpAsync(string datacenterId, NodeTotpUndoRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "cluster/totp/undo"), request, ct);

    public Task<ApiResponse<NodeHostExtrasDto>> AddNodeHostExtrasAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default) =>
        PostAsync<NodeHostExtrasDto>(Onboarding(datacenterId, "cluster/host"), request, ct);

    public Task<ApiResponse<bool>> UndoNodeHostExtrasAsync(string datacenterId, NodeHostExtrasUndoRequest request, CancellationToken ct = default) =>
        PostAsync<bool>(Onboarding(datacenterId, "cluster/host/undo"), request, ct);

    public Task<ApiResponse<JobDto>> StartNodeHaTestAsync(string datacenterId, NodeHaTestRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>(Onboarding(datacenterId, "cluster/ha-test"), request, ct);
}
