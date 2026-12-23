using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Accounts: creation and reset with a temporary password (Rights page), "My account" ---

    public Task<ApiResponse<TemporaryPasswordDto>> CreateUserAsync(UserUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<TemporaryPasswordDto>("/rights/users", request, ct);

    public Task<ApiResponse<TemporaryPasswordDto>> ResetPasswordAsync(string id, CancellationToken ct = default) =>
        PostAsync<TemporaryPasswordDto>($"/rights/users/{E(id)}/password-reset", new { }, ct);

    public Task<ApiResponse<MyAccountDto>> GetMyAccountAsync(CancellationToken ct = default) => GetAsync<MyAccountDto>("/me/account", ct);

    public Task<ApiResponse<MyAccountDto>> UpdateMyAccountAsync(MyAccountUpdateRequest request, CancellationToken ct = default) =>
        SendApiAsync<MyAccountDto>(() => http.PutAsJsonAsync(Url("/me/account"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> ChangeMyPasswordAsync(PasswordChangeRequest request, CancellationToken ct = default) =>
        PostAsync<bool>("/me/password", request, ct);

    public Task<ApiResponse<EmailCodeSentDto>> SendEmailCodeAsync(EmailCodeRequest request, CancellationToken ct = default) =>
        PostAsync<EmailCodeSentDto>("/me/email/code", request, ct);

    public Task<ApiResponse<MyAccountDto>> VerifyEmailAsync(EmailVerifyRequest request, CancellationToken ct = default) =>
        PostAsync<MyAccountDto>("/me/email/verify", request, ct);

    public Task<ApiResponse<MyPreferencesDto>> GetMyPreferencesAsync(CancellationToken ct = default) => GetAsync<MyPreferencesDto>("/me/preferences", ct);

    public Task<ApiResponse<MyLanguageDto>> GetMyLanguageAsync(CancellationToken ct = default) => GetAsync<MyLanguageDto>("/me/language", ct);

    public Task<ApiResponse<MyLanguageDto>> SetMyLanguageAsync(string? language, CancellationToken ct = default) =>
        SendApiAsync<MyLanguageDto>(() => http.PutAsJsonAsync(Url("/me/language"), new MyLanguageRequest { Language = language }, _PostOptions, ct), ct);

    public Task<ApiResponse<MyDisplayScaleDto>> GetMyDisplayScaleAsync(CancellationToken ct = default) => GetAsync<MyDisplayScaleDto>("/me/display-scale", ct);

    public Task<ApiResponse<MyDisplayScaleDto>> SetMyDisplayScaleAsync(string? scale, CancellationToken ct = default) =>
        SendApiAsync<MyDisplayScaleDto>(() => http.PutAsJsonAsync(Url("/me/display-scale"), new MyDisplayScaleRequest { Scale = scale }, _PostOptions, ct), ct);

    public Task<ApiResponse<MyHiddenOperationsDto>> GetMyHiddenOperationsAsync(CancellationToken ct = default) => GetAsync<MyHiddenOperationsDto>("/me/hidden-operations", ct);

    public Task<ApiResponse<MyHiddenOperationsDto>> SetMyHiddenOperationAsync(string? kind, string? operation, bool hidden, CancellationToken ct = default) =>
        SendApiAsync<MyHiddenOperationsDto>(() => http.PutAsJsonAsync(Url("/me/hidden-operations"), new MyHideOperationRequest { Kind = kind, Operation = operation, Hidden = hidden }, _PostOptions, ct), ct);

    public Task<ApiResponse<MyTileStyleDto>> GetMyTileStyleAsync(CancellationToken ct = default) => GetAsync<MyTileStyleDto>("/me/tile-style", ct);

    public Task<ApiResponse<MyTileStyleDto>> SetMyTileStyleAsync(int? style, bool? showDetails, CancellationToken ct = default) =>
        SendApiAsync<MyTileStyleDto>(() => http.PutAsJsonAsync(Url("/me/tile-style"), new MyTileStyleRequest { Style = style, ShowDetails = showDetails }, _PostOptions, ct), ct);

    public Task<ApiResponse<MyBulkBarDto>> GetMyBulkBarAsync(CancellationToken ct = default) => GetAsync<MyBulkBarDto>("/me/bulk-bar", ct);

    public Task<ApiResponse<MyBulkBarDto>> SetMyBulkBarAsync(string? position, CancellationToken ct = default) =>
        SendApiAsync<MyBulkBarDto>(() => http.PutAsJsonAsync(Url("/me/bulk-bar"), new MyBulkBarRequest { Position = position }, _PostOptions, ct), ct);

    public Task<ApiResponse<MySnapshotBeforeUpdateDto>> GetMySnapshotBeforeUpdateAsync(CancellationToken ct = default) =>
        GetAsync<MySnapshotBeforeUpdateDto>("/me/snapshot-before-update", ct);

    public Task<ApiResponse<MySnapshotBeforeUpdateDto>> SetMySnapshotBeforeUpdateAsync(bool enabled, CancellationToken ct = default) =>
        SendApiAsync<MySnapshotBeforeUpdateDto>(() => http.PutAsJsonAsync(Url("/me/snapshot-before-update"), new MySnapshotBeforeUpdateRequest { Enabled = enabled }, _PostOptions, ct), ct);
}
