using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Firewall and SDN ---

    public Task<ApiResponse<ClusterFirewallDto>> GetNodeFirewallAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}", ct);

    public Task<ApiResponse<ClusterFirewallDto>> SetNodeFirewallOptionsAsync(string datacenterId, string node, NodeFirewallOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/options"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddNodeFirewallRuleAsync(string datacenterId, string node, FirewallRuleRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/rules", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> UpdateNodeFirewallRuleAsync(string datacenterId, string node, int pos, FirewallRuleRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/rules/{pos}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteNodeFirewallRuleAsync(string datacenterId, string node, int pos, string? digest, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/rules/{pos}{(digest is null ? "" : $"?digest={E(digest)}")}"), ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddNodeFirewallAccessRulesAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/access-rules", new { }, ct);

    public Task<ApiResponse<IReadOnlyList<FirewallLogLineDto>>> GetNodeFirewallLogAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FirewallLogLineDto>>($"/datacenters/{E(datacenterId)}/firewall/nodes/{E(node)}/log", ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallGroupAsync(string datacenterId, FirewallGroupRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/groups", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallGroupAsync(string datacenterId, string group, FirewallGroupRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/groups/{E(group)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallGroupAsync(string datacenterId, string group, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/firewall/groups/{E(group)}"), ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallGroupRuleAsync(string datacenterId, string group, FirewallRuleRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/groups/{E(group)}/rules", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallGroupRuleAsync(string datacenterId, string group, int pos, FirewallRuleRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/groups/{E(group)}/rules/{pos}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallGroupRuleAsync(string datacenterId, string group, int pos, string? digest, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/firewall/groups/{E(group)}/rules/{pos}{(digest is null ? "" : $"?digest={E(digest)}")}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<FirewallGroupUsageDto>>> GetFirewallGroupUsageAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FirewallGroupUsageDto>>($"/datacenters/{E(datacenterId)}/firewall/groups-usage", ct);

    public Task<ApiResponse<ClusterFirewallDto>> GetVnetFirewallAsync(string datacenterId, string vnet, CancellationToken ct = default) =>
        GetAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/vnets/{E(vnet)}", ct);

    public Task<ApiResponse<ClusterFirewallDto>> SetVnetFirewallOptionsAsync(string datacenterId, string vnet, VnetFirewallOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/vnets/{E(vnet)}/options"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddVnetFirewallRuleAsync(string datacenterId, string vnet, FirewallRuleRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"/datacenters/{E(datacenterId)}/firewall/vnets/{E(vnet)}/rules", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> UpdateVnetFirewallRuleAsync(string datacenterId, string vnet, int pos, FirewallRuleRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/firewall/vnets/{E(vnet)}/rules/{pos}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteVnetFirewallRuleAsync(string datacenterId, string vnet, int pos, string? digest, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/firewall/vnets/{E(vnet)}/rules/{pos}{(digest is null ? "" : $"?digest={E(digest)}")}"), ct), ct);

    public Task<ApiResponse<OperationResult>> SetGuestFirewallOptionsAsync(string datacenterId, int vmId, GuestFirewallOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/firewall/options"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<IReadOnlyList<FirewallLogLineDto>>> GetGuestFirewallLogAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FirewallLogLineDto>>($"{Guest(datacenterId, vmId)}/firewall/log", ct);

    public Task<ApiResponse<SdnVnetIpsDto>> GetSdnVnetIpsAsync(string datacenterId, string vnet, CancellationToken ct = default) =>
        GetAsync<SdnVnetIpsDto>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}/ips", ct);

    public Task<ApiResponse<OperationResult>> ReserveSdnIpAsync(string datacenterId, string vnet, SdnIpRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}/ips", request, ct);

    public Task<ApiResponse<OperationResult>> ReleaseSdnIpAsync(string datacenterId, string vnet, SdnIpRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/sdn/vnets/{E(vnet)}/ips/release", request, ct);
}
