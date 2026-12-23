using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Sign-in with OpenID Connect and through the directory ---

    public Task<ApiResponse<SignInMethodsDto>> GetSignInMethodsAsync(CancellationToken ct = default) => GetAsync<SignInMethodsDto>("/signin-methods", ct);

    public Task<ApiResponse<SignInProviderDto>> AddSignInProviderAsync(SignInProviderRequest request, CancellationToken ct = default) =>
        PostAsync<SignInProviderDto>("/signin-methods/providers", request, ct);

    public Task<ApiResponse<SignInProviderDto>> UpdateSignInProviderAsync(string id, SignInProviderRequest request, CancellationToken ct = default) =>
        SendApiAsync<SignInProviderDto>(() => http.PutAsJsonAsync(Url($"/signin-methods/providers/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteSignInProviderAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/signin-methods/providers/{E(id)}"), ct), ct);

    public Task<ApiResponse<SignInTestResultDto>> TestSignInProviderAsync(SignInProviderTestRequest request, CancellationToken ct = default) =>
        PostAsync<SignInTestResultDto>("/signin-methods/providers/test", request, ct);

    public Task<ApiResponse<DirectorySettingsDto>> SetDirectoryAsync(DirectorySettingsRequest request, CancellationToken ct = default) =>
        SendApiAsync<DirectorySettingsDto>(() => http.PutAsJsonAsync(Url("/signin-methods/directory"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteDirectoryAsync(CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url("/signin-methods/directory"), ct), ct);

    public Task<ApiResponse<DirectoryTestResultDto>> TestDirectoryAsync(DirectorySettingsRequest request, CancellationToken ct = default) =>
        PostAsync<DirectoryTestResultDto>("/signin-methods/directory/test", request, ct);

    public Task<ApiResponse<BreakGlassPasswordDto>> CreateBreakGlassAsync(BreakGlassRequest request, CancellationToken ct = default) =>
        PostAsync<BreakGlassPasswordDto>("/signin-methods/break-glass", request, ct);

    public Task<ApiResponse<BreakGlassPasswordDto>> RenewBreakGlassAsync(string id, CancellationToken ct = default) =>
        PostAsync<BreakGlassPasswordDto>($"/signin-methods/break-glass/{E(id)}/password", new { }, ct);

    public Task<ApiResponse<bool>> DeleteBreakGlassAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/signin-methods/break-glass/{E(id)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<ExternalPersonDto>>> GetExternalPeopleAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ExternalPersonDto>>("/rights/people", ct);

    public Task<ApiResponse<IReadOnlyList<LinkedGroupDto>>> GetLinkedGroupsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LinkedGroupDto>>("/rights/linked-groups", ct);

    public Task<ApiResponse<IReadOnlyList<LinkedGroupDirectoryCountDto>>> GetLinkedGroupDirectoryCountsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LinkedGroupDirectoryCountDto>>("/rights/linked-groups/directory-counts", ct);

    public Task<ApiResponse<LinkedGroupMembersDto>> GetLinkedGroupDirectoryMembersAsync(string groupId, CancellationToken ct = default) =>
        GetAsync<LinkedGroupMembersDto>($"/rights/linked-groups/{E(groupId)}/directory-members", ct);

    public Task<ApiResponse<IReadOnlyList<ExternalGroupDto>>> SearchExternalGroupsAsync(string text, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ExternalGroupDto>>($"/rights/group-search?q={E(text)}", ct);

    public Task<ApiResponse<LinkedGroupRefreshDto>> RefreshLinkedGroupAsync(string groupId, CancellationToken ct = default) =>
        PostAsync<LinkedGroupRefreshDto>($"/rights/linked-groups/{E(groupId)}/refresh", new { }, ct);

    public Task<ApiResponse<LinkedGroupDto>> LinkGroupAsync(LinkGroupRequest request, CancellationToken ct = default) =>
        PostAsync<LinkedGroupDto>("/rights/linked-groups", request, ct);

    public Task<ApiResponse<LinkedGroupDto>> UpdateLinkedGroupAsync(string groupId, LinkGroupRequest request, CancellationToken ct = default) =>
        SendApiAsync<LinkedGroupDto>(() => http.PutAsJsonAsync(Url($"/rights/linked-groups/{E(groupId)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<LinkedGroupChangeDto>> PreviewLinkedGroupChangeAsync(string groupId, LinkGroupRequest request, CancellationToken ct = default) =>
        PostAsync<LinkedGroupChangeDto>($"/rights/linked-groups/{E(groupId)}/preview", request, ct);

    public Task<ApiResponse<LinkedGroupChangeDto>> PreviewLinkedGroupLinkAsync(LinkGroupRequest request, CancellationToken ct = default) =>
        PostAsync<LinkedGroupChangeDto>("/rights/linked-groups/preview", request, ct);

    public Task<ApiResponse<AccountPreviewDto>> PreviewAccountAsync(AccountPreviewRequest request, CancellationToken ct = default) =>
        PostAsync<AccountPreviewDto>("/rights/preview-account", request, ct);
}
