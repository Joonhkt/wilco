using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Liens corosync ---

    public Task<ApiResponse<CorosyncLinksDto>> GetCorosyncLinksAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CorosyncLinksDto>($"/datacenters/{E(datacenterId)}/corosync-links", ct);

    public Task<ApiResponse<JobDto>> EditCorosyncLinkAsync(string datacenterId, CorosyncLinkEditRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/corosync-links/edit", request, ct);

    public Task<ApiResponse<JobDto>> RemoveCorosyncLinkAsync(string datacenterId, CorosyncLinkRemoveRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/corosync-links/remove", request, ct);
}
