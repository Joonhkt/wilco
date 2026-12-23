using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Add a node" wizard: Checks, Network, Cluster (joining the cluster remains PreviewNodeJoinAsync / JoinNodeAsync) ---

    Task<ApiResponse<NodeChecksDto>> GetNodeChecksAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeFixResultDto>> FixNodeCheckAsync(string datacenterId, NodeFixRequest request, CancellationToken ct = default);

    /// <summary>Node page, "Set up the host": repositories, NTP and DNS of the node in place, compared with the other nodes.</summary>
    Task<ApiResponse<NodeChecksDto>> GetNodeSettingsAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>"Set up" the repositories (repos), NTP (clock) or DNS (dns) of a node in place, with the SSH key (arming).</summary>
    Task<ApiResponse<NodeFixResultDto>> FixNodeSettingAsync(string datacenterId, string node, string code, CancellationToken ct = default);
    Task<ApiResponse<bool>> IsNodeReachableAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeNetworkPlanDto>> GetNodeNetworkPlanAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeNetworkApplyDto>> ApplyNodeNetworkAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> KeepNodeNetworkAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> RevertNodeNetworkAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeIperfDto>> RunNodeIperfAsync(string datacenterId, NodeNetworkRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeClusterStateDto>> GetNodeClusterStateAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodePbsResultDto>> AddNodePbsAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> UndoNodePbsAsync(string datacenterId, NodePbsUndoRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeFirewallResultDto>> CopyNodeFirewallAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> UndoNodeFirewallAsync(string datacenterId, NodeFirewallUndoRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeTotpResultDto>> AddRootTotpAsync(string datacenterId, NodeTotpRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> UndoRootTotpAsync(string datacenterId, NodeTotpUndoRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeHostExtrasDto>> AddNodeHostExtrasAsync(string datacenterId, NodeStepRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> UndoNodeHostExtrasAsync(string datacenterId, NodeHostExtrasUndoRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> StartNodeHaTestAsync(string datacenterId, NodeHaTestRequest request, CancellationToken ct = default);
}
