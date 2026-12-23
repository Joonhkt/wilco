using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Files of a PBS backup (page › Backups › Browse files) ---

    Task<ApiResponse<BackupFileListDto>> GetBackupFilesAsync(string datacenterId, int vmId, string volume, string path, CancellationToken ct = default);

    Task<ApiResponse<BackupFileSearchDto>> SearchBackupFilesAsync(string datacenterId, int vmId, string volume, string path, string query,
        CancellationToken ct = default);

    /// <summary>Token rights missing to browse the VM's PBS backups (null: nothing is missing).</summary>
    Task<ApiResponse<string?>> GetBackupFilesAccessAsync(string datacenterId, int vmId, IReadOnlyList<string> storages, CancellationToken ct = default);

    Task<ApiResponse<BackupFileRestoreResult>> RestoreBackupFileAsync(string datacenterId, int vmId, BackupFileRestoreRequest request,
        CancellationToken ct = default);

    /// <summary>
    ///     Download relayed to the browser: the API response as soon as its headers arrive (the body is read as a stream); <paramref name="query" />:
    ///     volume, items and folders, already encoded. To be disposed by the caller.
    /// </summary>
    Task<HttpResponseMessage> OpenBackupFilesDownloadAsync(string datacenterId, int vmId, string query, CancellationToken ct = default);
}
