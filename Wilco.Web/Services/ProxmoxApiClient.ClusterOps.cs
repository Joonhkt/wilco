using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Cluster operations: add a node, full shutdown and restart ---

    public Task<ApiResponse<ClusterPowerDto>> GetClusterPowerAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ClusterPowerDto>($"/datacenters/{E(datacenterId)}/cluster-power", ct);

    public Task<ApiResponse<JobDto>> ShutdownClusterAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/cluster-power/shutdown", new { }, ct);

    public Task<ApiResponse<JobDto>> StartClusterAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/cluster-power/start", new { }, ct);

    public Task<ApiResponse<ClusterPowerDto>> ForgetClusterPowerAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<ClusterPowerDto>($"/datacenters/{E(datacenterId)}/cluster-power/forget", new { }, ct);

    public Task<ApiResponse<NodeJoinPreviewDto>> PreviewNodeJoinAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<NodeJoinPreviewDto>($"/datacenters/{E(datacenterId)}/node-join/preview", request with { Password = null }, ct);

    public Task<ApiResponse<bool>> ConfirmNodeJoinHostKeyAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<bool>($"/datacenters/{E(datacenterId)}/node-join/host-key", request with { Password = null }, ct);

    public Task<ApiResponse<JobDto>> JoinNodeAsync(string datacenterId, NodeJoinRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/node-join", request, ct);

    public Task<ApiResponse<JobDto>> ResumeNodeJoinAsync(string datacenterId, string jobId, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/node-join/resume/{E(jobId)}"), null, ct), ct);
}
