using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Liens web ---

    public Task<ApiResponse<IReadOnlyList<EndpointLinksDto>>> GetWebLinksAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<EndpointLinksDto>>("/links", ct);

    public Task<ApiResponse<EndpointLinksDto>> RegenerateWebLinksAsync(string endpointId, CancellationToken ct = default) =>
        SendApiAsync<EndpointLinksDto>(() => http.PostAsync(Url($"/links/{E(endpointId)}/generate"), null, ct), ct);
}
