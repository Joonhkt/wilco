using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Firewall profiles (Tools › Firewall profiles) ---
    Task<ApiResponse<IReadOnlyList<FirewallProfileDto>>> GetFirewallProfilesAsync(CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>> GetFirewallProfileApplicationsAsync(string? profileKey, IReadOnlyCollection<string>? targetIds,
        CancellationToken ct = default);

    Task<ApiResponse<FirewallProfileDto>> CreateFirewallProfileAsync(FirewallProfileRequest request, CancellationToken ct = default);
    Task<ApiResponse<FirewallProfileSaveDto>> UpdateFirewallProfileAsync(string key, FirewallProfileRequest request, CancellationToken ct = default);
    Task<ApiResponse<FirewallProfileDto>> DuplicateFirewallProfileAsync(string key, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteFirewallProfileAsync(string key, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<FirewallProfileDto>>> RestoreFirewallProfileBuiltinsAsync(CancellationToken ct = default);
    Task<ApiResponse<FirewallProfilePreviewDto>> PreviewFirewallProfilesAsync(FirewallProfileApplyRequest request, CancellationToken ct = default);
    /// <summary>"Remove from this VM": only the rules marked with this profile are deleted.</summary>
    Task<ApiResponse<OperationResult>> RemoveFirewallProfileFromGuestAsync(string key, string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<FirewallProfileJobsDto>> ApplyFirewallProfilesAsync(FirewallProfileApplyRequest request, CancellationToken ct = default);
}
