using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Tableaux de bord ---

    public Task<ApiResponse<DashboardLayoutDto>> GetDashboardLayoutAsync(string board, CancellationToken ct = default) =>
        GetAsync<DashboardLayoutDto>($"/dashboards/{E(board)}/layout", ct);

    public Task<ApiResponse<DashboardLayoutDto>> SaveDashboardLayoutAsync(string board, DashboardLayoutRequest request, CancellationToken ct = default) =>
        SendApiAsync<DashboardLayoutDto>(() => http.PutAsJsonAsync(Url($"/dashboards/{E(board)}/layout"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<DashboardLayoutDto>> ResetDashboardLayoutAsync(string board, CancellationToken ct = default) =>
        SendApiAsync<DashboardLayoutDto>(() => http.DeleteAsync(Url($"/dashboards/{E(board)}/layout"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<DashboardDefaultDto>>> GetDashboardDefaultsAsync(string board, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DashboardDefaultDto>>($"/dashboards/{E(board)}/defaults", ct);

    public Task<ApiResponse<DashboardDefaultDto>> SaveDashboardDefaultAsync(string board, string role, DashboardLayoutRequest request,
        CancellationToken ct = default) =>
        SendApiAsync<DashboardDefaultDto>(() => http.PutAsJsonAsync(Url($"/dashboards/{E(board)}/defaults/{E(role)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<DashboardDefaultDto>> ResetDashboardDefaultAsync(string board, string role, CancellationToken ct = default) =>
        SendApiAsync<DashboardDefaultDto>(() => http.DeleteAsync(Url($"/dashboards/{E(board)}/defaults/{E(role)}"), ct), ct);

    public Task<ApiResponse<PilotageDto>> GetPilotageAsync(CancellationToken ct = default) => GetAsync<PilotageDto>("/pilotage", ct);

    public Task<ApiResponse<IReadOnlyList<InfraStatusDto>>> GetConnectivityAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<InfraStatusDto>>("/connectivity", ct);
}
