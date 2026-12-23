using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Major version upgrade: Debian VMs, Proxmox VE 8 → 9 ---

    Task<ApiResponse<DistUpgradeOfferDto>> GetDistUpgradeOfferAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<DistUpgradeStateDto>> GetDistUpgradeAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> StartDistUpgradeAsync(DistUpgradeRequest request, CancellationToken ct = default);
    Task<ApiResponse<NodeMajorUpgradeDto>> GetNodeMajorUpgradeAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<NodeMajorUpgradeDto>> ValidateNodeMajorUpgradeAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> StartNodeMajorUpgradeAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, CancellationToken ct = default);
}
