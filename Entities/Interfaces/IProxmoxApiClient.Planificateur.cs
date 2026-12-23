using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Planificateur de sauvegardes (Outils) ---

    /// <summary>Scheduled backups of all datacenters, estimated durations, runs; <paramref name="refresh" /> reads Proxmox again.</summary>
    Task<ApiResponse<BackupPlannerDto>> GetBackupPlannerAsync(bool refresh = false, CancellationToken ct = default);

    /// <summary>Enables, disables, changes the storage, the schedule or the comment of a datacenter's backups (under arming).</summary>
    Task<ApiResponse<BackupJobsDto>> ChangeBackupJobsAsync(string datacenterId, BackupJobsChangeRequest request, CancellationToken ct = default);

    /// <summary>Color of a datacenter, chosen with a click on its dot.</summary>
    Task<ApiResponse<DatacenterDto>> SetDatacenterColorAsync(string datacenterId, string color, CancellationToken ct = default);

    /// <summary>Page of a run: scheduled (backup and planned time in Unix seconds) or off schedule (UPID of a task).</summary>
    Task<ApiResponse<BackupRunReportDto>> GetBackupRunAsync(string datacenterId, string? jobId, long? at, string? upid, CancellationToken ct = default);

    /// <summary>Backup mail template suggested by the AI (nothing is saved).</summary>
    Task<ApiResponse<AiMailTemplateDto>> ProposeMailTemplateAsync(AiMailTemplateRequest request, CancellationToken ct = default);
}
