using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- My account: personal API tokens (API, Claude Code) ---

    public Task<ApiResponse<ApiTokenListDto>> GetMyTokensAsync(CancellationToken ct = default) => GetAsync<ApiTokenListDto>("/me/tokens", ct);

    public Task<ApiResponse<ApiTokenCreatedDto>> CreateMyTokenAsync(ApiTokenCreateRequest request, CancellationToken ct = default) =>
        PostAsync<ApiTokenCreatedDto>("/me/tokens", request, ct);

    public Task<ApiResponse<ApiTokenCreatedDto>> RenewMyTokenAsync(long id, CancellationToken ct = default) =>
        PostAsync<ApiTokenCreatedDto>($"/me/tokens/{id.ToString(CultureInfo.InvariantCulture)}/renew", new { }, ct);

    public Task<ApiResponse<ApiTokenDto>> UpdateMyTokenScopeAsync(long id, string scope, string? allowedIps = null, IReadOnlyList<string>? perimeter = null, CancellationToken ct = default) =>
        PutAsync<ApiTokenDto>($"/me/tokens/{id.ToString(CultureInfo.InvariantCulture)}/scope", new ApiTokenScopeRequest { Scope = scope, AllowedIps = allowedIps, Perimeter = perimeter }, ct);

    public Task<ApiResponse<bool>> RevokeMyTokenAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/me/tokens/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);

    // --- Rights: tokens of all people (administration) ---

    public Task<ApiResponse<List<ApiTokenAdminDto>>> GetAllTokensAsync(CancellationToken ct = default) => GetAsync<List<ApiTokenAdminDto>>("/admin/tokens", ct);

    public Task<ApiResponse<ApiTokenDto>> UpdateTokenScopeAsync(long id, string scope, IReadOnlyList<string>? perimeter = null, CancellationToken ct = default) =>
        PutAsync<ApiTokenDto>($"/admin/tokens/{id.ToString(CultureInfo.InvariantCulture)}/scope", new ApiTokenScopeRequest { Scope = scope, Perimeter = perimeter }, ct);

    public Task<ApiResponse<bool>> RevokeTokenAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/admin/tokens/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);
}
