using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- VM backups of a datacenter ---

    public Task<ApiResponse<DatacenterBackupsDto>> GetDatacenterBackupsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<DatacenterBackupsDto>($"/datacenters/{E(datacenterId)}/backups", ct);

    // --- One backup of the VM ---

    public Task<ApiResponse<BackupContentDto>> GetBackupContentAsync(string datacenterId, int vmId, string volId, CancellationToken ct = default) =>
        GetAsync<BackupContentDto>($"{Guest(datacenterId, vmId)}/backups/volume/content?volId={E(volId)}", ct);

    public Task<ApiResponse<OperationResult>> UpdateBackupVolumeAsync(string datacenterId, int vmId, BackupVolumeRequest request, CancellationToken ct = default) =>
        PutAsync<OperationResult>($"{Guest(datacenterId, vmId)}/backups/volume", request, ct);

    public Task<ApiResponse<OperationResult>> DeleteBackupVolumeAsync(string datacenterId, int vmId, string volId, string confirmName, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Guest(datacenterId, vmId)}/backups/volume?volId={E(volId)}&confirmName={E(confirmName)}"), ct), ct);
}
