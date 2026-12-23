using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Health: last result (GetHealthAsync), manual rerun, schedule state, summary and history ---

    /// <summary>Runs all checks again, or those of a datacenter / PBS server; responds at the end with the new result.</summary>
    Task<ApiResponse<HealthReportDto>> RefreshHealthAsync(string? targetId = null, CancellationToken ct = default);

    Task<ApiResponse<HealthStatusDto>> GetHealthStatusAsync(CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<HealthRunDto>>> GetHealthHistoryAsync(int? count = null, CancellationToken ct = default);

    /// <summary>Current "Ignore" decisions, then the most recent ones already ended.</summary>
    Task<ApiResponse<IReadOnlyList<HealthDecisionDto>>> GetHealthDecisionsAsync(CancellationToken ct = default);

    /// <summary>Ignores an alert (reason, duration, scope): it leaves the counters.</summary>
    Task<ApiResponse<HealthDecisionDto>> IgnoreHealthAlertAsync(HealthIgnoreRequest request, CancellationToken ct = default);

    /// <summary>Reactivates an ignored alert.</summary>
    Task<ApiResponse<HealthDecisionDto>> ReactivateHealthAlertAsync(long decisionId, CancellationToken ct = default);
}
