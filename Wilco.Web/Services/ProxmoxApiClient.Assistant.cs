using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Rights › "Give rights" wizard and "What does … have access to" ---

    public Task<ApiResponse<AccessExplanationDto>> GetAccessExplanationAsync(string principal, CancellationToken ct = default) =>
        GetAsync<AccessExplanationDto>($"/rights/explain/{E(principal)}", ct);

    public Task<ApiResponse<SuggestionsDto>> GetPoolSuggestionsAsync(string datacenterId, string pool, CancellationToken ct = default) =>
        GetAsync<SuggestionsDto>($"/rights/datacenters/{E(datacenterId)}/pools/{E(pool)}/suggestions", ct);
}
