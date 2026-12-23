using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Major version upgrade ---

    public Task<ApiResponse<DistUpgradeOfferDto>> GetDistUpgradeOfferAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<DistUpgradeOfferDto>($"{Guest(datacenterId, vmId)}/dist-upgrade/offer", ct);

    public Task<ApiResponse<DistUpgradeStateDto>> GetDistUpgradeAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<DistUpgradeStateDto>($"{Guest(datacenterId, vmId)}/dist-upgrade", ct);

    public Task<ApiResponse<JobDto>> StartDistUpgradeAsync(DistUpgradeRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guest-packages/dist-upgrade", request, ct);

    public Task<ApiResponse<NodeMajorUpgradeDto>> GetNodeMajorUpgradeAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeMajorUpgradeDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/major", ct);

    public Task<ApiResponse<NodeMajorUpgradeDto>> ValidateNodeMajorUpgradeAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, CancellationToken ct = default) =>
        PostAsync<NodeMajorUpgradeDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/major/validate", request, ct);

    public Task<ApiResponse<JobDto>> StartNodeMajorUpgradeAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/major", request, ct);
}
