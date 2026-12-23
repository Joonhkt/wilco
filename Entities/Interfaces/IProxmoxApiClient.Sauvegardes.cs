using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Backups of a datacenter's VMs (Backup column of the VM tab of its page) ---
    Task<ApiResponse<DatacenterBackupsDto>> GetDatacenterBackupsAsync(string datacenterId, CancellationToken ct = default);

    // --- A backup of the VM: content before restore; note, protection, deletion outside PBS ---
    Task<ApiResponse<BackupContentDto>> GetBackupContentAsync(string datacenterId, int vmId, string volId, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> UpdateBackupVolumeAsync(string datacenterId, int vmId, BackupVolumeRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> DeleteBackupVolumeAsync(string datacenterId, int vmId, string volId, string confirmName, CancellationToken ct = default);
}
