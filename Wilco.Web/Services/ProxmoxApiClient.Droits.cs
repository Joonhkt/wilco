using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Rights: custom roles, function catalog, scopes (pools), traced "view as" ---

    public Task<ApiResponse<IReadOnlyList<RoleDto>>> GetRolesAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<RoleDto>>("/rights/roles", ct);

    public Task<ApiResponse<RoleDto>> CreateRoleAsync(RoleUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<RoleDto>("/rights/roles", request, ct);

    public Task<ApiResponse<RoleDto>> UpdateRoleAsync(string id, RoleUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<RoleDto>(() => http.PutAsJsonAsync(Url($"/rights/roles/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<RoleDto>> ResetRoleAsync(string id, CancellationToken ct = default) =>
        PostAsync<RoleDto>($"/rights/roles/{E(id)}/reset", new { }, ct);

    public Task<ApiResponse<bool>> DeleteRoleAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/rights/roles/{E(id)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<DatacenterRef>>> GetRightsDatacentersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterRef>>("/rights/datacenters", ct);

    public Task<ApiResponse<IReadOnlyList<ClientChoiceDto>>> GetRightsClientsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientChoiceDto>>("/rights/clients", ct);

    public Task<ApiResponse<ScopeOptionsDto>> GetScopeOptionsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ScopeOptionsDto>($"/rights/datacenters/{E(datacenterId)}/scopes", ct);

    public Task<ApiResponse<EffectiveAccessDto>> StartViewAsAsync(string principal, CancellationToken ct = default) =>
        PostAsync<EffectiveAccessDto>($"/rights/view-as/{E(principal)}", new { }, ct);

    public Task<ApiResponse<bool>> StopViewAsAsync(string principal, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/rights/view-as/{E(principal)}"), ct), ct);
}
