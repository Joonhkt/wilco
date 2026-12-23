using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Backup of a host's configuration ---

    public Task<ApiResponse<HostBackupDto>> GetHostBackupAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<HostBackupDto>($"{NodePath(datacenterId, node)}/host-backup", ct);

    public Task<ApiResponse<HostBackupDto>> BackupHostAsync(string datacenterId, string node, CancellationToken ct = default) =>
        PostAsync<HostBackupDto>($"{NodePath(datacenterId, node)}/host-backup", new { }, ct);

    public Task<ApiResponse<HostRestoreResultDto>> RestoreHostAsync(string datacenterId, string node, HostRestoreRequest request,
        CancellationToken ct = default) =>
        PostAsync<HostRestoreResultDto>($"{NodePath(datacenterId, node)}/host-backup/restore", request, ct);
}
