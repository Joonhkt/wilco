using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Resource pools and replications of the datacenter page ---
    Task<ApiResponse<ResourcePoolsDto>> GetPoolsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Creates (<paramref name="id" /> null) or edits a pool.</summary>
    Task<ApiResponse<ResourcePoolsDto>> SavePoolAsync(string datacenterId, string? id, PoolRequest request, CancellationToken ct = default);

    Task<ApiResponse<ResourcePoolsDto>> DeletePoolAsync(string datacenterId, string id, string confirm, CancellationToken ct = default);
    Task<ApiResponse<ReplicationJobsDto>> GetReplicationJobsAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ReplicationLogDto>> GetReplicationLogAsync(string datacenterId, string id, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> RunReplicationAsync(string datacenterId, string id, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> UpdateReplicationAsync(string datacenterId, string id, ReplicationJobRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> SetReplicationEnabledAsync(string datacenterId, string id, bool enabled, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> DeleteReplicationAsync(string datacenterId, string id, string confirm, CancellationToken ct = default);
}
