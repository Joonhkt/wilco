using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Cluster configuration (datacenter page): HA, scheduled backups, options ---

    public Task<ApiResponse<HaRulesDto>> GetHaRulesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<HaRulesDto>($"/datacenters/{E(datacenterId)}/cluster-config/ha", ct);

    public Task<ApiResponse<HaRulesDto>> SaveHaRuleAsync(string datacenterId, string? name, HaRuleRequest request, CancellationToken ct = default) =>
        name is null
            ? PostAsync<HaRulesDto>($"/datacenters/{E(datacenterId)}/cluster-config/ha", request, ct)
            : SendApiAsync<HaRulesDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/cluster-config/ha/{E(name)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<HaRulesDto>> DeleteHaRuleAsync(string datacenterId, string name, string confirm, CancellationToken ct = default) =>
        SendApiAsync<HaRulesDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/cluster-config/ha/{E(name)}?confirm={E(confirm)}"), ct), ct);

    public Task<ApiResponse<BackupJobsDto>> GetBackupJobsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<BackupJobsDto>($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs", ct);

    public Task<ApiResponse<BackupJobsDto>> SaveBackupJobAsync(string datacenterId, string? id, BackupJobRequest request, CancellationToken ct = default) =>
        id is null
            ? PostAsync<BackupJobsDto>($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs", request, ct)
            : SendApiAsync<BackupJobsDto>(
                () => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<BackupJobsDto>> DeleteBackupJobAsync(string datacenterId, string id, string confirm, CancellationToken ct = default) =>
        SendApiAsync<BackupJobsDto>(
            () => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs/{E(id)}?confirm={E(confirm)}"), ct), ct);

    public Task<ApiResponse<HostFoldersDto>> GetHostFoldersAsync(string datacenterId, string node, string path, CancellationToken ct = default) =>
        GetAsync<HostFoldersDto>($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs/folders?node={E(node)}&path={E(path)}", ct);

    public Task<ApiResponse<ClusterOptionsDto>> GetClusterOptionsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ClusterOptionsDto>($"/datacenters/{E(datacenterId)}/cluster-config/options", ct);

    public Task<ApiResponse<ClusterOptionsDto>> SaveClusterOptionsAsync(string datacenterId, ClusterOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClusterOptionsDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/cluster-config/options"), request, _PostOptions, ct), ct);
}
