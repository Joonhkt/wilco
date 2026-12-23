using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- My account › API/MCP keys › Mandates ---
    Task<ApiResponse<ApiTokenMandateListDto>> GetMyTokenMandatesAsync(long tokenId, CancellationToken ct = default);
    Task<ApiResponse<ApiTokenMandateChallengeDto>> ChallengeMyTokenMandateAsync(long tokenId, ApiTokenMandateCreate request, CancellationToken ct = default);
    Task<ApiResponse<ApiTokenMandateDto>> CreateMyTokenMandateAsync(long tokenId, ApiTokenMandateCreate request, CancellationToken ct = default);
    Task<ApiResponse<bool>> WithdrawMyTokenMandateAsync(long tokenId, long id, CancellationToken ct = default);

    // From an arming request of the key, for whoever can decide on it.
    Task<ApiResponse<ApiTokenMandateListDto>> GetRequestMandateOptionsAsync(string datacenterId, long requestId, CancellationToken ct = default);
    Task<ApiResponse<ApiTokenMandateChallengeDto>> ChallengeRequestMandateAsync(string datacenterId, long requestId, ApiTokenMandateCreate request, CancellationToken ct = default);
    Task<ApiResponse<ApiTokenMandateDto>> CreateRequestMandateAsync(string datacenterId, long requestId, ApiTokenMandateCreate request, CancellationToken ct = default);
}
