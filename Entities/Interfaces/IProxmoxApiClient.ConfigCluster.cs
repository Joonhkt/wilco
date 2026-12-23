using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Cluster configuration (datacenter page): HA, scheduled backups, options ---
    Task<ApiResponse<HaRulesDto>> GetHaRulesAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="name" /> null) or edits an HA group or rule.</summary>
    Task<ApiResponse<HaRulesDto>> SaveHaRuleAsync(string datacenterId, string? name, HaRuleRequest request, CancellationToken ct = default);

    Task<ApiResponse<HaRulesDto>> DeleteHaRuleAsync(string datacenterId, string name, string confirm, CancellationToken ct = default);
    Task<ApiResponse<BackupJobsDto>> GetBackupJobsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="id" /> null) or edits a scheduled backup.</summary>
    Task<ApiResponse<BackupJobsDto>> SaveBackupJobAsync(string datacenterId, string? id, BackupJobRequest request, CancellationToken ct = default);

    Task<ApiResponse<BackupJobsDto>> DeleteBackupJobAsync(string datacenterId, string id, string confirm, CancellationToken ct = default);

    /// <summary>Fleecing: a directory of a host, read in read-only mode with the nodes' SSH key.</summary>
    Task<ApiResponse<HostFoldersDto>> GetHostFoldersAsync(string datacenterId, string node, string path, CancellationToken ct = default);
    Task<ApiResponse<ClusterOptionsDto>> GetClusterOptionsAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ClusterOptionsDto>> SaveClusterOptionsAsync(string datacenterId, ClusterOptionsRequest request, CancellationToken ct = default);
}
