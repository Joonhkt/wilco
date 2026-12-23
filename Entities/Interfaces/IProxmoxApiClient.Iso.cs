using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- ISO (ISO page, CD drive of a VM) ---

    /// <summary>Upload storage and all ISOs of the datacenter; <paramref name="fresh" /> false (opening): recent content reused.</summary>
    Task<ApiResponse<IsoLibraryDto>> GetIsosAsync(string datacenterId, bool fresh = true, CancellationToken ct = default);

    /// <summary>Uploads an ISO from the workstation (streamed), with its own timeout.</summary>
    /// <summary>Checks an upload before sending the file (name, size, space, token right).</summary>
    Task<ApiResponse<string>> CheckIsoUploadAsync(string datacenterId, string fileName, string? node, long length, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> UploadIsoAsync(string datacenterId, string fileName, string? node, Stream content, long length, TimeSpan timeout,
        CancellationToken ct = default);

    /// <summary>Has Proxmox download an ISO.</summary>
    Task<ApiResponse<OperationResult>> DownloadIsoAsync(string datacenterId, IsoDownloadRequest request, CancellationToken ct = default);

    /// <summary>Deletes an ISO.</summary>
    Task<ApiResponse<OperationResult>> DeleteIsoAsync(string datacenterId, string volId, string? node, CancellationToken ct = default);

    /// <summary>Renames an ISO on the node or nodes that hold it; one row per copy.</summary>
    Task<ApiResponse<IsoRenameResultDto>> RenameIsoAsync(string datacenterId, IsoRenameRequest request, CancellationToken ct = default);

    /// <summary>ISOs that the VM's node sees, for its CD drive.</summary>
    Task<ApiResponse<IReadOnlyList<IsoFileDto>>> GetGuestIsosAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Inserts an ISO in the VM's CD drive, or ejects its CDs (<c>Iso</c> null).</summary>
    Task<ApiResponse<OperationResult>> SetCdromAsync(string datacenterId, int vmId, GuestCdromRequest request, CancellationToken ct = default);

    /// <summary>Ejects an ISO from all VMs that have it (or all ISOs, without a volume): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> EjectIsosAsync(string datacenterId, IsoEjectRequest request, CancellationToken ct = default);

    /// <summary>"Move to": ISOs moved or copied to another storage, one job.</summary>
    Task<ApiResponse<JobDto>> MoveIsosAsync(string datacenterId, IsoMoveRequest request, CancellationToken ct = default);
}
