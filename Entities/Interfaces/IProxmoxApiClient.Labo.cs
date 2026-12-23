using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Lab V2: VMs of the pool, capacity, access to templates, extensions and requests to administrators.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<LaboPoolDto>> GetLaboPoolAsync(CancellationToken ct = default);
    Task<ApiResponse<LaboCapacityDto?>> GetLaboCapacityAsync(CancellationToken ct = default);
    Task<ApiResponse<LaboExtensionRequestDto>> RequestLaboExtensionAsync(string id, LaboExtensionRequestCreate request, CancellationToken ct = default);
    Task<ApiResponse<LaboTemplateAccessPageDto>> GetLaboTemplateAccessAsync(CancellationToken ct = default);
    Task<ApiResponse<LaboTemplateAccessDto>> AddLaboTemplateAccessAsync(LaboTemplateAccessRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> RemoveLaboTemplateAccessAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<LaboExtensionRequestDto>>> GetLaboExtensionRequestsAsync(bool pendingOnly, CancellationToken ct = default);
    Task<ApiResponse<int>> CountLaboPendingRequestsAsync(CancellationToken ct = default);
    Task<ApiResponse<LaboExtensionRequestDto>> DecideLaboExtensionAsync(long id, bool grant, LaboExtensionDecision decision, CancellationToken ct = default);

    /// <summary>Datacenters offered in the Lab settings (without "See the infrastructure"), with their environments.</summary>
    Task<ApiResponse<IReadOnlyList<LaboDatacenterDto>>> GetLaboDatacentersAsync(CancellationToken ct = default);

    /// <summary>Storages of a datacenter that accept VM disks (full clones of the Lab).</summary>
    Task<ApiResponse<IReadOnlyList<string>>> GetLaboStoragesAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>RDP in the browser (owner only): Guacamole connection of the VM created or updated, link that opens it.</summary>
    Task<ApiResponse<LaboGuacamoleLinkDto>> OpenLaboGuacamoleAsync(string id, int vmId, CancellationToken ct = default);

    /// <summary>Connection groups read from Guacamole (Lab settings).</summary>
    Task<ApiResponse<IReadOnlyList<GuacamoleGroupDto>>> GetLaboGuacamoleGroupsAsync(CancellationToken ct = default);
}
