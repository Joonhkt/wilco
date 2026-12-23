using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Check rights" of the token of a PVE datacenter ---

    public Task<ApiResponse<TokenRightsProgressDto>> StartTokenRightsAsync(string datacenterId, CancellationToken ct = default) =>
        PostAsync<TokenRightsProgressDto>($"/datacenters/{E(datacenterId)}/token-rights", new { }, ct);

    public Task<ApiResponse<TokenRightsProgressDto>> GetTokenRightsProgressAsync(string datacenterId, string runId, CancellationToken ct = default) =>
        GetAsync<TokenRightsProgressDto>($"/datacenters/{E(datacenterId)}/token-rights/{E(runId)}", ct);
}
