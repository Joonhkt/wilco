using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Firewall and SDN: node, security groups, VNets, options and log of a VM, addresses of a VNet ---

    Task<ApiResponse<ClusterFirewallDto>> GetNodeFirewallAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> SetNodeFirewallOptionsAsync(string datacenterId, string node, NodeFirewallOptionsRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddNodeFirewallRuleAsync(string datacenterId, string node, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> UpdateNodeFirewallRuleAsync(string datacenterId, string node, int pos, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteNodeFirewallRuleAsync(string datacenterId, string node, int pos, string? digest, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddNodeFirewallAccessRulesAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<FirewallLogLineDto>>> GetNodeFirewallLogAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallGroupAsync(string datacenterId, FirewallGroupRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallGroupAsync(string datacenterId, string group, FirewallGroupRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallGroupAsync(string datacenterId, string group, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallGroupRuleAsync(string datacenterId, string group, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallGroupRuleAsync(string datacenterId, string group, int pos, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallGroupRuleAsync(string datacenterId, string group, int pos, string? digest, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>> GetFirewallGroupUsageAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> GetVnetFirewallAsync(string datacenterId, string vnet, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> SetVnetFirewallOptionsAsync(string datacenterId, string vnet, VnetFirewallOptionsRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddVnetFirewallRuleAsync(string datacenterId, string vnet, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> UpdateVnetFirewallRuleAsync(string datacenterId, string vnet, int pos, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteVnetFirewallRuleAsync(string datacenterId, string vnet, int pos, string? digest, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> SetGuestFirewallOptionsAsync(string datacenterId, int vmId, GuestFirewallOptionsRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<FirewallLogLineDto>>> GetGuestFirewallLogAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<SdnVnetIpsDto>> GetSdnVnetIpsAsync(string datacenterId, string vnet, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> ReserveSdnIpAsync(string datacenterId, string vnet, SdnIpRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> ReleaseSdnIpAsync(string datacenterId, string vnet, SdnIpRequest request, CancellationToken ct = default);
}
