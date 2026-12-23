using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Datacenter page: datacenter firewall and actions on all nodes ---

    private static string Firewall(string datacenterId) => $"/datacenters/{E(datacenterId)}/firewall";

    public Task<ApiResponse<ClusterFirewallDto>> GetClusterFirewallAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ClusterFirewallDto>(Firewall(datacenterId), ct);

    public Task<ApiResponse<ClusterFirewallDto>> SetFirewallOptionsAsync(string datacenterId, FirewallOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"{Firewall(datacenterId)}/options"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallRuleAsync(string datacenterId, FirewallRuleRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"{Firewall(datacenterId)}/rules", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallRuleAsync(string datacenterId, int pos, FirewallRuleRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"{Firewall(datacenterId)}/rules/{pos}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallRuleAsync(string datacenterId, int pos, string? digest, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"{Firewall(datacenterId)}/rules/{pos}{(digest is null ? "" : $"?digest={E(digest)}")}"), ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallAccessRulesAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PostAsync(Url($"{Firewall(datacenterId)}/access-rules"), null, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallCephRuleAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.PostAsync(Url($"{Firewall(datacenterId)}/ceph-rule"), null, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallIpSetAsync(string datacenterId, FirewallIpSetRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"{Firewall(datacenterId)}/ipsets", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallIpSetAsync(string datacenterId, string name, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"{Firewall(datacenterId)}/ipsets/{E(name)}"), ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> AddFirewallIpSetEntryAsync(string datacenterId, string name, FirewallIpSetEntryRequest request,
        CancellationToken ct = default) =>
        PostAsync<ClusterFirewallDto>($"{Firewall(datacenterId)}/ipsets/{E(name)}/entries", request, ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallIpSetEntryAsync(string datacenterId, string name, string cidr, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"{Firewall(datacenterId)}/ipsets/{E(name)}/entries?cidr={E(cidr)}"), ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> SaveFirewallAliasAsync(string datacenterId, string? name, FirewallAliasRequest request, CancellationToken ct = default) =>
        name is null
            ? PostAsync<ClusterFirewallDto>($"{Firewall(datacenterId)}/aliases", request, ct)
            : SendApiAsync<ClusterFirewallDto>(() => http.PutAsJsonAsync(Url($"{Firewall(datacenterId)}/aliases/{E(name)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallAliasAsync(string datacenterId, string name, CancellationToken ct = default) =>
        SendApiAsync<ClusterFirewallDto>(() => http.DeleteAsync(Url($"{Firewall(datacenterId)}/aliases/{E(name)}"), ct), ct);

    public Task<ApiResponse<ClusterNodeOpsPreviewDto>> GetAllNodesCertificatesAsync(string datacenterId, string? node = null, CancellationToken ct = default) =>
        GetAsync<ClusterNodeOpsPreviewDto>($"/datacenters/{E(datacenterId)}/all-nodes/certificates" + (node is null ? "" : $"?node={E(node)}"), ct);

    public Task<ApiResponse<JobDto>> RenewAllNodesCertificatesAsync(string datacenterId, string? node = null, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/all-nodes/certificates" + (node is null ? "" : $"?node={E(node)}")), null, ct), ct);

    public Task<ApiResponse<NodeSshScriptHostsDto>> GetSshScriptHostsAsync(string? datacenterId = null, CancellationToken ct = default) =>
        GetAsync<NodeSshScriptHostsDto>(string.IsNullOrEmpty(datacenterId) ? "/node-ssh-scripts" : $"/node-ssh-scripts?datacenterId={E(datacenterId)}", ct);

    public Task<ApiResponse<JobDto>> UpdateAllNodesScriptsAsync(string datacenterId, NodeScriptsRequest request, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/all-nodes/scripts"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<JobDto>> UpdatePbsScriptsAsync(string serverId, NodeScriptsRequest request, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsJsonAsync(Url($"/pbs/{E(serverId)}/scripts"), request, _PostOptions, ct), ct);
}
