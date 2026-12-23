using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Backup of a host's configuration (node page) ---

    /// <summary>Where the copies go, those on the PBS, the grid of the last nights and what prevents backing up.</summary>
    Task<ApiResponse<HostBackupDto>> GetHostBackupAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Backs up the host's configuration right away (without arming); returns the state read again.</summary>
    Task<ApiResponse<HostBackupDto>> BackupHostAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Places a copy alongside on the node (/root/restauration-jj-mm), never over the existing files: arming required.</summary>
    Task<ApiResponse<HostRestoreResultDto>> RestoreHostAsync(string datacenterId, string node, HostRestoreRequest request, CancellationToken ct = default);
}
