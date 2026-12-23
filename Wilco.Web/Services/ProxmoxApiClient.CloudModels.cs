using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Cloud-init templates (ISOs and images › Templates) ---

    public Task<ApiResponse<CloudModelColumnDto>> GetCloudModelsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CloudModelColumnDto>($"/datacenters/{E(datacenterId)}/cloud-models", ct);

    public Task<ApiResponse<IReadOnlyList<CloudImageLatestDto>>> GetCloudImagesLatestAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<CloudImageLatestDto>>("/cloud-models/latest", ct);

    public Task<ApiResponse<JobDto>> StartCloudModelAsync(string datacenterId, string imageId, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/cloud-models/{E(imageId)}", new { }, ct);
}
