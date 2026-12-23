using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Datacenter page: datacenter firewall (Firewall tab) ---

    Task<ApiResponse<ClusterFirewallDto>> GetClusterFirewallAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> SetFirewallOptionsAsync(string datacenterId, FirewallOptionsRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallRuleAsync(string datacenterId, FirewallRuleRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> UpdateFirewallRuleAsync(string datacenterId, int pos, FirewallRuleRequest request, CancellationToken ct = default);
    /// <summary>Deletes the rule at this position; <paramref name="digest" />: version read with the list (refused if it has changed).</summary>
    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallRuleAsync(string datacenterId, int pos, string? digest, CancellationToken ct = default);

    /// <summary>Adds at the top the missing wilco access rules (8006, 22).</summary>
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallAccessRulesAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Adds at the top the rule that opens Ceph from the cluster network.</summary>
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallCephRuleAsync(string datacenterId, CancellationToken ct = default);

    Task<ApiResponse<ClusterFirewallDto>> AddFirewallIpSetAsync(string datacenterId, FirewallIpSetRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallIpSetAsync(string datacenterId, string name, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> AddFirewallIpSetEntryAsync(string datacenterId, string name, FirewallIpSetEntryRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallIpSetEntryAsync(string datacenterId, string name, string cidr, CancellationToken ct = default);

    /// <summary>Adds (<paramref name="name" /> null) or edits an alias.</summary>
    Task<ApiResponse<ClusterFirewallDto>> SaveFirewallAliasAsync(string datacenterId, string? name, FirewallAliasRequest request, CancellationToken ct = default);

    Task<ApiResponse<ClusterFirewallDto>> DeleteFirewallAliasAsync(string datacenterId, string name, CancellationToken ct = default);

    // --- Datacenter page: actions on all nodes (jobs) ---

    Task<ApiResponse<ClusterNodeOpsPreviewDto>> GetAllNodesCertificatesAsync(string datacenterId, string? node = null, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> RenewAllNodesCertificatesAsync(string datacenterId, string? node = null, CancellationToken ct = default);

    // --- SSH key script ("SSH script" window: node page, Health, Cluster menu) ---

    /// <summary>Hosts joined with the key and the version of their script (read at the last contact).</summary>
    Task<ApiResponse<NodeSshScriptHostsDto>> GetSshScriptHostsAsync(string? datacenterId = null, CancellationToken ct = default);

    /// <summary>Script and banner on the ticked nodes of a datacenter: one job.</summary>
    Task<ApiResponse<JobDto>> UpdateAllNodesScriptsAsync(string datacenterId, NodeScriptsRequest request, CancellationToken ct = default);

    /// <summary>Script and banner of a PBS server: one job.</summary>
    Task<ApiResponse<JobDto>> UpdatePbsScriptsAsync(string serverId, NodeScriptsRequest request, CancellationToken ct = default);
}
