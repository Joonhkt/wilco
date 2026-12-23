using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Sign-in through OpenID Connect and through the directory: Settings › Security, Rights page ---

    /// <summary>Local accounts, OpenID providers and directory (never a secret).</summary>
    Task<ApiResponse<SignInMethodsDto>> GetSignInMethodsAsync(CancellationToken ct = default);

    Task<ApiResponse<SignInProviderDto>> AddSignInProviderAsync(SignInProviderRequest request, CancellationToken ct = default);
    Task<ApiResponse<SignInProviderDto>> UpdateSignInProviderAsync(string id, SignInProviderRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteSignInProviderAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<SignInTestResultDto>> TestSignInProviderAsync(SignInProviderTestRequest request, CancellationToken ct = default);
    Task<ApiResponse<DirectorySettingsDto>> SetDirectoryAsync(DirectorySettingsRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteDirectoryAsync(CancellationToken ct = default);
    Task<ApiResponse<DirectoryTestResultDto>> TestDirectoryAsync(DirectorySettingsRequest request, CancellationToken ct = default);

    /// <summary>Emergency account (break-glass): created with a strong password, returned only once.</summary>
    Task<ApiResponse<BreakGlassPasswordDto>> CreateBreakGlassAsync(BreakGlassRequest request, CancellationToken ct = default);

    /// <summary>New strong password of an emergency account, returned only once.</summary>
    Task<ApiResponse<BreakGlassPasswordDto>> RenewBreakGlassAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteBreakGlassAsync(string id, CancellationToken ct = default);

    /// <summary>People who came through OpenID or the directory, with their groups.</summary>
    Task<ApiResponse<IReadOnlyList<ExternalPersonDto>>> GetExternalPeopleAsync(CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<LinkedGroupDto>>> GetLinkedGroupsAsync(CancellationToken ct = default);

    /// <summary>Members of each linked Entra ID group, counted in Microsoft Graph.</summary>
    Task<ApiResponse<IReadOnlyList<LinkedGroupDirectoryCountDto>>> GetLinkedGroupDirectoryCountsAsync(CancellationToken ct = default);

    /// <summary>"See members" of a linked group.</summary>
    Task<ApiResponse<LinkedGroupMembersDto>> GetLinkedGroupDirectoryMembersAsync(string groupId, CancellationToken ct = default);

    /// <summary>"Refresh" a linked Entra ID group: members read again right away; arrivals, departures, people held back.</summary>
    Task<ApiResponse<LinkedGroupRefreshDto>> RefreshLinkedGroupAsync(string groupId, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<ExternalGroupDto>>> SearchExternalGroupsAsync(string text, CancellationToken ct = default);
    Task<ApiResponse<LinkedGroupDto>> LinkGroupAsync(LinkGroupRequest request, CancellationToken ct = default);
    Task<ApiResponse<LinkedGroupDto>> UpdateLinkedGroupAsync(string groupId, LinkGroupRequest request, CancellationToken ct = default);

    /// <summary>"What it changes" before saving a changed role or scope: the people affected, before → after.</summary>
    Task<ApiResponse<LinkedGroupChangeDto>> PreviewLinkedGroupChangeAsync(string groupId, LinkGroupRequest request, CancellationToken ct = default);

    /// <summary>"What it changes" before linking a group (full effective rights of the people who have already signed in).</summary>
    Task<ApiResponse<LinkedGroupChangeDto>> PreviewLinkedGroupLinkAsync(LinkGroupRequest request, CancellationToken ct = default);

    /// <summary>"Test an account": what a person would get when signing in.</summary>
    Task<ApiResponse<AccountPreviewDto>> PreviewAccountAsync(AccountPreviewRequest request, CancellationToken ct = default);
}
