using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- PBS: token rights, content, backups of a VM; default backup of a datacenter ---

    public Task<ApiResponse<PbsAccessDto>> GetPbsAccessAsync(string id, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<PbsAccessDto>($"/pbs/{E(id)}/access{(refresh ? "?refresh=true" : "")}", ct);

    public Task<ApiResponse<OperationResult>> PbsPowerAsync(string id, PbsPowerCommand command, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/power", new PbsPowerRequest { Command = command }, ct);

    public Task<ApiResponse<OperationResult>> PbsUpgradeAsync(string id, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/upgrade", new { }, ct);

    public Task<ApiResponse<PbsDatastoreContentDto>> GetPbsContentAsync(string id, string store, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<PbsDatastoreContentDto>($"/pbs/{E(id)}/datastores/{E(store)}/content{(refresh ? "?refresh=true" : "")}", ct);

    public Task<ApiResponse<IReadOnlyList<PbsSnapshotDto>>> GetPbsGroupSnapshotsAsync(string id, string store, string ns, string backupType, string backupId,
        CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PbsSnapshotDto>>(
            $"/pbs/{E(id)}/datastores/{E(store)}/snapshots?type={E(backupType)}&backupId={E(backupId)}{(ns.Length > 0 ? $"&ns={E(ns)}" : "")}", ct);

    public Task<ApiResponse<GuestPbsBackupsDto>> GetGuestPbsBackupsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestPbsBackupsDto>($"{Guest(datacenterId, vmId)}/pbs-backups", ct);

    public Task<ApiResponse<IReadOnlyList<DatacenterBackupStorageDto>>> GetBackupStoragesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterBackupStorageDto>>($"/datacenters/{E(datacenterId)}/backup-storages", ct);
}
