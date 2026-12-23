using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Restore from PBS › Content ---

    public Task<ApiResponse<PbsRestoreOptionsDto>> GetPbsRestoreOptionsAsync(string datacenterId, string serverId, string store, string ns,
        string backupType, string backupId, DateTimeOffset time, CancellationToken ct = default) =>
        GetAsync<PbsRestoreOptionsDto>($"{PbsRestore(datacenterId, serverId, store)}/options?type={E(backupType)}&id={E(backupId)}" +
                                       $"&time={time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}{(ns.Length > 0 ? $"&ns={E(ns)}" : "")}", ct);

    public Task<ApiResponse<OperationResult>> RestorePbsToNewAsync(string datacenterId, string serverId, string store, string ns, PbsRestoreRequest request,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{PbsRestore(datacenterId, serverId, store)}{(ns.Length > 0 ? $"?ns={E(ns)}" : "")}", request, ct);

    // --- Restore an archive from a file storage ---

    public Task<ApiResponse<PbsRestoreOptionsDto>> GetFileRestoreOptionsAsync(string datacenterId, string storage, string volId, CancellationToken ct = default) =>
        GetAsync<PbsRestoreOptionsDto>($"/datacenters/{E(datacenterId)}/backup-restore/options?storage={E(storage)}&volId={E(volId)}", ct);

    public Task<ApiResponse<OperationResult>> RestoreFileToNewAsync(string datacenterId, PbsRestoreRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/backup-restore", request, ct);

    // --- Test the restore of a group ---
    public Task<ApiResponse<IReadOnlyList<PbsRestoreTestDto>>> GetPbsRestoreTestsAsync(string datacenterId, string serverId, string store, string ns,
        string backupType, string backupId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PbsRestoreTestDto>>($"{PbsRestore(datacenterId, serverId, store)}/tests?type={E(backupType)}&id={E(backupId)}{(ns.Length > 0 ? $"&ns={E(ns)}" : "")}", ct);

    public Task<ApiResponse<OperationResult>> TestPbsRestoreAsync(string datacenterId, string serverId, string store, string ns, PbsRestoreTestRequest request,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{PbsRestore(datacenterId, serverId, store)}/test{(ns.Length > 0 ? $"?ns={E(ns)}" : "")}", request, ct);

    private static string PbsRestore(string datacenterId, string serverId, string store) =>
        $"/datacenters/{E(datacenterId)}/pbs-restore/{E(serverId)}/{E(store)}";
}
