using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Planificateur de sauvegardes (Outils) ---

    public Task<ApiResponse<BackupPlannerDto>> GetBackupPlannerAsync(bool refresh = false, CancellationToken ct = default) =>
        GetAsync<BackupPlannerDto>(refresh ? "/backup-planner?refresh=true" : "/backup-planner", ct);

    public Task<ApiResponse<BackupJobsDto>> ChangeBackupJobsAsync(string datacenterId, BackupJobsChangeRequest request, CancellationToken ct = default) =>
        PostAsync<BackupJobsDto>($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs/changes", request, ct);

    public Task<ApiResponse<DatacenterDto>> SetDatacenterColorAsync(string datacenterId, string color, CancellationToken ct = default) =>
        SendApiAsync<DatacenterDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/color"), new DatacenterColorRequest { Color = color }, _PostOptions, ct), ct);

    public Task<ApiResponse<BackupRunReportDto>> GetBackupRunAsync(string datacenterId, string? jobId, long? at, string? upid, CancellationToken ct = default) =>
        GetAsync<BackupRunReportDto>(jobId is null
            ? $"/backup-planner/run?dc={E(datacenterId)}&upid={E(upid ?? "")}"
            : $"/backup-planner/run?dc={E(datacenterId)}&job={E(jobId)}&at={at?.ToString(System.Globalization.CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<AiMailTemplateDto>> ProposeMailTemplateAsync(AiMailTemplateRequest request, CancellationToken ct = default) =>
        PostAsync<AiMailTemplateDto>("/ai/mail-template", request, ct);
}
