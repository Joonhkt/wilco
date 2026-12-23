using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Check rights" of a PVE datacenter's token (read-only) ---
    Task<ApiResponse<TokenRightsProgressDto>> StartTokenRightsAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<TokenRightsProgressDto>> GetTokenRightsProgressAsync(string datacenterId, string runId, CancellationToken ct = default);
}
