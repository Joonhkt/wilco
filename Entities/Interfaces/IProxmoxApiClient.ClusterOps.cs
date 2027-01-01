using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Cluster operations: add a node, full shutdown and restart ---

    /// <summary>What the full shutdown would do, or what it shut down (VMs to start again).</summary>
    Task<ApiResponse<ClusterPowerDto>> GetClusterPowerAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Starts the ordered full shutdown of the cluster (one job).</summary>
    Task<ApiResponse<JobDto>> ShutdownClusterAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Starts the restart after a full shutdown, once the nodes are powered back on (one job).</summary>
    Task<ApiResponse<JobDto>> StartClusterAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Forgets the stored full shutdown (interrupted): nothing will be started again.</summary>
    Task<ApiResponse<ClusterPowerDto>> ForgetClusterPowerAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Checks for adding a node (nothing is modified).</summary>
    Task<ApiResponse<NodeJoinPreviewDto>> PreviewNodeJoinAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);

    /// <summary>The person compared the SSH fingerprint of the new node (<see cref="NodeJoinRequest.HostKey" />).</summary>
    Task<ApiResponse<bool>> ConfirmNodeJoinHostKeyAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);

    /// <summary>Adds the node to the cluster (one job).</summary>
    Task<ApiResponse<JobDto>> JoinNodeAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default);

    /// <summary>Resumes an addition that stopped after joining the cluster (job page): the rest, without running pvecm add again.</summary>
    Task<ApiResponse<JobDto>> ResumeNodeJoinAsync(string datacenterId, string jobId, CancellationToken ct = default);
}
