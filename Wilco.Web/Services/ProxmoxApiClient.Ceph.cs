using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Ceph ---

    public Task<ApiResponse<IReadOnlyList<CephDatacenterDto>>> GetCephDatacentersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<CephDatacenterDto>>("/ceph/datacenters", ct);

    public Task<ApiResponse<CephOverviewDto>> GetCephOverviewAsync(string datacenterId, bool refresh, CancellationToken ct = default) =>
        GetAsync<CephOverviewDto>($"/datacenters/{E(datacenterId)}/ceph/overview?refresh={Bool(refresh)}", ct);

    public Task<ApiResponse<CephSetupPlanDto>> GetCephSetupPlanAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephSetupPlanDto>($"/datacenters/{E(datacenterId)}/ceph/setup", ct);

    public Task<ApiResponse<CephEncryptionDto>> GetCephEncryptionAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephEncryptionDto>($"/datacenters/{E(datacenterId)}/ceph/encryption", ct);

    public Task<ApiResponse<JobDto>> StartCephSetupAsync(string datacenterId, CephSetupRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/setup", request, ct);

    public Task<ApiResponse<CephOsdActionInfoDto>> GetCephOsdActionAsync(string datacenterId, int osdId, CancellationToken ct = default) =>
        GetAsync<CephOsdActionInfoDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}", ct);

    public Task<ApiResponse<JobDto>> RestartCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/restart{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<JobDto>> StopCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/stop{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<JobDto>> OutCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/out{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<JobDto>> InCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/in{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<CephCleanupDto>> GetCephCleanupAsync(string datacenterId, string? node = null, CancellationToken ct = default) =>
        GetAsync<CephCleanupDto>($"/datacenters/{E(datacenterId)}/ceph/cleanup{(node is null ? "" : "?node=" + E(node))}", ct);

    public Task<ApiResponse<JobDto>> StartCephCleanupAsync(string datacenterId, CephCleanupRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/cleanup", request, ct);

    public Task<ApiResponse<JobDto>> StartCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/start{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<JobDto>> RecreateCephOsdAsync(string datacenterId, int osdId, CephOsdRecreateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/recreate", request, ct);

    public Task<ApiResponse<JobDto>> RemoveCephOsdAsync(string datacenterId, int osdId, CephOsdRemoveRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds/{osdId}/remove", request, ct);

    public Task<ApiResponse<CephOrphanInfoDto>> GetCephOrphanAsync(string datacenterId, string node, string disk, CancellationToken ct = default) =>
        GetAsync<CephOrphanInfoDto>($"/datacenters/{E(datacenterId)}/ceph/orphans/{E(node)}/{E(disk)}", ct);

    public Task<ApiResponse<JobDto>> WipeCephOrphanAsync(string datacenterId, string node, string disk, CephOrphanWipeRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/orphans/{E(node)}/{E(disk)}/wipe", request, ct);

    public Task<ApiResponse<JobDto>> SetCephSitesAsync(string datacenterId, CephSitesRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/sites", request, ct);

    public Task<ApiResponse<JobDto>> AlignCephAsync(string datacenterId, CephAlignRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/align", request, ct);

    public Task<ApiResponse<CephRestartPlanDto>> GetCephRestartPlanAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<CephRestartPlanDto>($"/datacenters/{E(datacenterId)}/ceph/restart-plan?node={E(node)}", ct);

    public Task<ApiResponse<JobDto>> RestartCephNodeAsync(string datacenterId, CephRestartRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/restart", request, ct);

    public Task<ApiResponse<JobDto>> AddCephOsdsAsync(string datacenterId, CephOsdBatchRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/osds", request, ct);

    public Task<ApiResponse<CephCreatePlanDto>> GetCephCreatePlanAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephCreatePlanDto>($"/datacenters/{E(datacenterId)}/ceph/create", ct);

    public Task<ApiResponse<JobDto>> CreateCephPoolAsync(string datacenterId, CephPoolCreateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/pools", request, ct);

    public Task<ApiResponse<JobDto>> CreateCephFsAsync(string datacenterId, CephFsCreateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/filesystems", request, ct);

    public Task<ApiResponse<CephFailuresDto>> GetCephFailuresAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephFailuresDto>($"/datacenters/{E(datacenterId)}/ceph/failures", ct);

    public Task<ApiResponse<JobDto>> UnblockCephServiceAsync(string datacenterId, string service, bool ignoreConsistency = false, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/services/{E(service)}/unblock{(ignoreConsistency ? "?ignoreConsistency=true" : "")}", new { }, ct);

    public Task<ApiResponse<CephAlertsDto>> GetCephAlertsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephAlertsDto>($"/datacenters/{E(datacenterId)}/ceph/alerts", ct);

    public Task<ApiResponse<CephAlertsCleanDto>> CleanCephAlertsAsync(string datacenterId, CephAlertsCleanRequest request, CancellationToken ct = default) =>
        PostAsync<CephAlertsCleanDto>($"/datacenters/{E(datacenterId)}/ceph/alerts/clean", request, ct);

    public Task<ApiResponse<CephConsistencyDto>> GetCephConsistencyAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephConsistencyDto>($"/datacenters/{E(datacenterId)}/ceph/consistency", ct);

    public Task<ApiResponse<JobDto>> RepairCephConsistencyAsync(string datacenterId, CephRepairRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/consistency/repair", request, ct);

    public Task<ApiResponse<OperationResult>> SetCephAutoscaleAsync(string datacenterId, string pool, string mode, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/pools/{E(pool)}/autoscale", new CephAutoscaleRequest { Mode = mode }, ct);

    public Task<ApiResponse<OperationResult>> SetCephQuotaAsync(string datacenterId, string pool, CephQuotaRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/pools/{E(pool)}/quota", request, ct);

    public Task<ApiResponse<OperationResult>> ScrubCephAsync(string datacenterId, CephScrubRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/scrub", request, ct);

    public Task<ApiResponse<OperationResult>> RepairCephPgAsync(string datacenterId, CephPgRepairRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/pg-repair", request, ct);

    public Task<ApiResponse<CephLogDto>> GetCephLogAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephLogDto>($"/datacenters/{E(datacenterId)}/ceph/log", ct);

    public Task<ApiResponse<JobDto>> EditCephPoolAsync(string datacenterId, string pool, CephPoolEditRequest request, CancellationToken ct = default) =>
        PutAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/pools/{E(pool)}", request, ct);

    public Task<ApiResponse<CephDestroyPlanDto>> GetCephDestroyPlanAsync(string datacenterId, string name, bool fileSystem, CancellationToken ct = default) =>
        GetAsync<CephDestroyPlanDto>($"/datacenters/{E(datacenterId)}/ceph/{(fileSystem ? "fs" : "pools")}/{E(name)}/destroy", ct);

    public Task<ApiResponse<JobDto>> DestroyCephAsync(string datacenterId, string name, bool fileSystem, CephDestroyRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/{(fileSystem ? "fs" : "pools")}/{E(name)}/destroy", request, ct);

    public Task<ApiResponse<JobDto>> CreateCephCrushRuleAsync(string datacenterId, CephCrushRuleRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/rules", request, ct);

    public Task<ApiResponse<JobDto>> EditCephCrushRuleAsync(string datacenterId, string rule, CephCrushRuleRequest request, CancellationToken ct = default) =>
        PutAsync<JobDto>($"/datacenters/{E(datacenterId)}/ceph/rules/{E(rule)}", request, ct);

    public Task<ApiResponse<JobDto>> DeleteCephCrushRuleAsync(string datacenterId, string rule, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/ceph/rules/{E(rule)}"), ct), ct);
}
