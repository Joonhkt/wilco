using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Cloud-init templates (ISOs and images › Templates) ---

    /// <summary>Cells of a datacenter: tracked images, number and state of their template.</summary>
    Task<ApiResponse<CloudModelColumnDto>> GetCloudModelsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Latest image of each tracked image on the nodes of all datacenters (Settings, "Latest image" column).</summary>
    Task<ApiResponse<IReadOnlyList<CloudImageLatestDto>>> GetCloudImagesLatestAsync(CancellationToken ct = default);

    /// <summary>Creates the missing template or refreshes the outdated one (job).</summary>
    Task<ApiResponse<JobDto>> StartCloudModelAsync(string datacenterId, string imageId, CancellationToken ct = default);
}
