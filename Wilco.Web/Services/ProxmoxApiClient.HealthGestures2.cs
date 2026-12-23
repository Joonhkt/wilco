using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<ReplicationPlanDto>> GetReplicationPlanAsync(string datacenterId, IEnumerable<int> vmIds, CancellationToken ct = default) =>
        GetAsync<ReplicationPlanDto>($"/datacenters/{E(datacenterId)}/health-gestures/replication?vms={string.Join(',', vmIds)}", ct);

    public Task<ApiResponse<OperationResult>> CreateReplicationsAsync(string datacenterId, ReplicationRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/health-gestures/replication", request, ct);

    public Task<ApiResponse<IReadOnlyList<FailedMigrationDto>>> GetFailedMigrationsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FailedMigrationDto>>($"/datacenters/{E(datacenterId)}/health-gestures/migrations", ct);

    public Task<ApiResponse<MigrationRerunPlanDto>> GetMigrationRerunPlanAsync(string datacenterId, string upid, string? target = null, CancellationToken ct = default) =>
        GetAsync<MigrationRerunPlanDto>($"/datacenters/{E(datacenterId)}/health-gestures/migrations/plan?upid={E(upid)}{(string.IsNullOrEmpty(target) ? "" : $"&target={E(target)}")}", ct);

    public Task<ApiResponse<OperationResult>> RerunMigrationAsync(string datacenterId, MigrationRerunRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/health-gestures/migrations", request, ct);

    public Task<ApiResponse<PbsMuteDto>> GetPbsMuteAsync(string id, CancellationToken ct = default) => GetAsync<PbsMuteDto>($"/pbs/{E(id)}/mute", ct);

    public Task<ApiResponse<PbsMuteDto>> PbsPowerOnAsync(string id, CancellationToken ct = default) => PostAsync<PbsMuteDto>($"/pbs/{E(id)}/mute/power-on", new { }, ct);

    public Task<ApiResponse<OperationResult>> PbsRestartServiceAsync(string id, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/mute/restart-service", new { }, ct);

    public Task<ApiResponse<PbsMuteDto>> SavePbsCardAsync(string id, ManagementCardRequest request, CancellationToken ct = default) =>
        PutAsync<PbsMuteDto>($"/pbs/{E(id)}/mute/card", request, ct);
}
