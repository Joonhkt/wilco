using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Restore from PBS › Content: to a new VM; "in its place" goes through RestoreBackupAsync ---

    Task<ApiResponse<PbsRestoreOptionsDto>> GetPbsRestoreOptionsAsync(string datacenterId, string serverId, string store, string ns, string backupType,
        string backupId, DateTimeOffset time, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> RestorePbsToNewAsync(string datacenterId, string serverId, string store, string ns, PbsRestoreRequest request,
        CancellationToken ct = default);

    /// <summary>Choices for restoring an archive from a file storage (directory, NAS) to a new machine.</summary>
    Task<ApiResponse<PbsRestoreOptionsDto>> GetFileRestoreOptionsAsync(string datacenterId, string storage, string volId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> RestoreFileToNewAsync(string datacenterId, PbsRestoreRequest request, CancellationToken ct = default);

    // --- Test the restore of a group ---
    Task<ApiResponse<IReadOnlyList<PbsRestoreTestDto>>> GetPbsRestoreTestsAsync(string datacenterId, string serverId, string store, string ns, string backupType,
        string backupId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> TestPbsRestoreAsync(string datacenterId, string serverId, string store, string ns, PbsRestoreTestRequest request,
        CancellationToken ct = default);
}
