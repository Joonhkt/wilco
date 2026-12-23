using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- PBS: token rights, content, backups of a VM; default backup of a datacenter ---

    /// <summary>Effective rights of a PBS server's token and what it lacks (<paramref name="refresh" />: read again right away).</summary>
    Task<ApiResponse<PbsAccessDto>> GetPbsAccessAsync(string id, bool refresh = false, CancellationToken ct = default);

    /// <summary>Content of a datastore: groups of all namespaces, matched with the VMs, inconsistent owners.</summary>
    /// <summary>Reboots or shuts down the PBS server.</summary>
    Task<ApiResponse<OperationResult>> PbsPowerAsync(string id, PbsPowerCommand command, CancellationToken ct = default);

    /// <summary>Updates the packages of the PBS server with the SSH key: one job.</summary>
    Task<ApiResponse<OperationResult>> PbsUpgradeAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<PbsDatastoreContentDto>> GetPbsContentAsync(string id, string store, bool refresh = false, CancellationToken ct = default);

    /// <summary>Snapshots of a group in a namespace (" ": root).</summary>
    Task<ApiResponse<IReadOnlyList<PbsSnapshotDto>>> GetPbsGroupSnapshotsAsync(string id, string store, string ns, string backupType, string backupId,
        CancellationToken ct = default);

    /// <summary>PBS groups of a VM, per PBS storage of its datacenter (namespace, owner).</summary>
    Task<ApiResponse<GuestPbsBackupsDto>> GetGuestPbsBackupsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Storages of a datacenter that accept backups (PBS first).</summary>
    Task<ApiResponse<IReadOnlyList<DatacenterBackupStorageDto>>> GetBackupStoragesAsync(string datacenterId, CancellationToken ct = default);
}
