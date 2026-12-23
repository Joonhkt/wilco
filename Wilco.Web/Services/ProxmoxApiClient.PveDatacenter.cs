using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Resource pools and replications of the datacenter page ---

    public Task<ApiResponse<ResourcePoolsDto>> GetPoolsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ResourcePoolsDto>($"/datacenters/{E(datacenterId)}/pools", ct);

    public Task<ApiResponse<ResourcePoolsDto>> SavePoolAsync(string datacenterId, string? id, PoolRequest request, CancellationToken ct = default) =>
        id is null
            ? PostAsync<ResourcePoolsDto>($"/datacenters/{E(datacenterId)}/pools", request, ct)
            : SendApiAsync<ResourcePoolsDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/pools/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ResourcePoolsDto>> DeletePoolAsync(string datacenterId, string id, string confirm, CancellationToken ct = default) =>
        SendApiAsync<ResourcePoolsDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/pools/{E(id)}?confirm={E(confirm)}"), ct), ct);

    public Task<ApiResponse<ReplicationJobsDto>> GetReplicationJobsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ReplicationJobsDto>($"/datacenters/{E(datacenterId)}/replication", ct);

    public Task<ApiResponse<ReplicationLogDto>> GetReplicationLogAsync(string datacenterId, string id, CancellationToken ct = default) =>
        GetAsync<ReplicationLogDto>($"/datacenters/{E(datacenterId)}/replication/{E(id)}/log", ct);

    public Task<ApiResponse<OperationResult>> RunReplicationAsync(string datacenterId, string id, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/replication/{E(id)}/run", new { }, ct);

    public Task<ApiResponse<OperationResult>> UpdateReplicationAsync(string datacenterId, string id, ReplicationJobRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/replication/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> SetReplicationEnabledAsync(string datacenterId, string id, bool enabled, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/replication/{E(id)}/enabled?enabled={(enabled ? "true" : "false")}", new { }, ct);

    public Task<ApiResponse<OperationResult>> DeleteReplicationAsync(string datacenterId, string id, string confirm, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/replication/{E(id)}?confirm={E(confirm)}"), ct), ct);
}
