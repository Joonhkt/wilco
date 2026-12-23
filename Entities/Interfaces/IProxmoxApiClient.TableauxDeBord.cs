using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Dashboards: layouts, management (executives), connection badges ---
    Task<ApiResponse<DashboardLayoutDto>> GetDashboardLayoutAsync(string board, CancellationToken ct = default);
    Task<ApiResponse<DashboardLayoutDto>> SaveDashboardLayoutAsync(string board, DashboardLayoutRequest request, CancellationToken ct = default);
    Task<ApiResponse<DashboardLayoutDto>> ResetDashboardLayoutAsync(string board, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<DashboardDefaultDto>>> GetDashboardDefaultsAsync(string board, CancellationToken ct = default);
    Task<ApiResponse<DashboardDefaultDto>> SaveDashboardDefaultAsync(string board, string role, DashboardLayoutRequest request, CancellationToken ct = default);
    Task<ApiResponse<DashboardDefaultDto>> ResetDashboardDefaultAsync(string board, string role, CancellationToken ct = default);
    Task<ApiResponse<PilotageDto>> GetPilotageAsync(CancellationToken ct = default);

    /// <summary>Header badges: state and ping of the infrastructures visible to the person.</summary>
    Task<ApiResponse<IReadOnlyList<InfraStatusDto>>> GetConnectivityAsync(CancellationToken ct = default);
}
