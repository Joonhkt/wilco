using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- My account: personal API tokens (API, Claude Code) ---

    Task<ApiResponse<ApiTokenListDto>> GetMyTokensAsync(CancellationToken ct = default);

    /// <summary>Creates a token; its secret is returned only here, only once.</summary>
    Task<ApiResponse<ApiTokenCreatedDto>> CreateMyTokenAsync(ApiTokenCreateRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> RevokeMyTokenAsync(long id, CancellationToken ct = default);

    /// <summary>Renews one of my tokens: same name and same duration, new secret shown once; the old one is revoked.</summary>
    Task<ApiResponse<ApiTokenCreatedDto>> RenewMyTokenAsync(long id, CancellationToken ct = default);

    Task<ApiResponse<ApiTokenDto>> UpdateMyTokenScopeAsync(long id, string scope, string? allowedIps = null, IReadOnlyList<string>? perimeter = null, CancellationToken ct = default);

    // --- Rights: tokens of all people (administration) ---

    Task<ApiResponse<List<ApiTokenAdminDto>>> GetAllTokensAsync(CancellationToken ct = default);

    Task<ApiResponse<bool>> RevokeTokenAsync(long id, CancellationToken ct = default);

    Task<ApiResponse<ApiTokenDto>> UpdateTokenScopeAsync(long id, string scope, IReadOnlyList<string>? perimeter = null, CancellationToken ct = default);
}
