using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Firewall profiles (Tools › Firewall profiles) ---

    private const string FirewallProfiles = "/firewall-profiles";

    public Task<ApiResponse<IReadOnlyList<FirewallProfileDto>>> GetFirewallProfilesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<FirewallProfileDto>>(FirewallProfiles, ct);

    public Task<ApiResponse<IReadOnlyList<FirewallProfileApplicationDto>>> GetFirewallProfileApplicationsAsync(string? profileKey, IReadOnlyCollection<string>? targetIds,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(profileKey))
            query.Add($"profile={E(profileKey)}");
        if (targetIds is { Count: > 0 })
            query.Add($"targets={E(string.Join(',', targetIds))}");
        return GetAsync<IReadOnlyList<FirewallProfileApplicationDto>>($"{FirewallProfiles}/applications{(query.Count == 0 ? "" : "?" + string.Join('&', query))}", ct);
    }

    public Task<ApiResponse<FirewallProfileDto>> CreateFirewallProfileAsync(FirewallProfileRequest request, CancellationToken ct = default) =>
        PostAsync<FirewallProfileDto>(FirewallProfiles, request, ct);

    public Task<ApiResponse<FirewallProfileSaveDto>> UpdateFirewallProfileAsync(string key, FirewallProfileRequest request, CancellationToken ct = default) =>
        SendApiAsync<FirewallProfileSaveDto>(() => http.PutAsJsonAsync(Url($"{FirewallProfiles}/{E(key)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<FirewallProfileDto>> DuplicateFirewallProfileAsync(string key, CancellationToken ct = default) =>
        PostAsync<FirewallProfileDto>($"{FirewallProfiles}/{E(key)}/duplicate", new { }, ct);

    public Task<ApiResponse<bool>> DeleteFirewallProfileAsync(string key, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"{FirewallProfiles}/{E(key)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<FirewallProfileDto>>> RestoreFirewallProfileBuiltinsAsync(CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<FirewallProfileDto>>($"{FirewallProfiles}/restore-builtins", new { }, ct);

    public Task<ApiResponse<FirewallProfilePreviewDto>> PreviewFirewallProfilesAsync(FirewallProfileApplyRequest request, CancellationToken ct = default) =>
        PostAsync<FirewallProfilePreviewDto>($"{FirewallProfiles}/preview", request, ct);

    public Task<ApiResponse<OperationResult>> RemoveFirewallProfileFromGuestAsync(string key, string datacenterId, int vmId, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{FirewallProfiles}/{E(key)}/guests/{E(datacenterId)}/{vmId}"), ct), ct);

    public Task<ApiResponse<FirewallProfileJobsDto>> ApplyFirewallProfilesAsync(FirewallProfileApplyRequest request, CancellationToken ct = default) =>
        PostAsync<FirewallProfileJobsDto>($"{FirewallProfiles}/apply", request, ct);
}
