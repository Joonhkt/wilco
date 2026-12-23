using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Health ---

    public Task<ApiResponse<HealthReportDto>> RefreshHealthAsync(string? targetId = null, CancellationToken ct = default) =>
        SendApiAsync<HealthReportDto>(() => http.PostAsync(Url(targetId is null ? "/health/refresh" : $"/health/{E(targetId)}/refresh"), null, ct), ct);

    public Task<ApiResponse<HealthStatusDto>> GetHealthStatusAsync(CancellationToken ct = default) => GetAsync<HealthStatusDto>("/health/status", ct);

    public Task<ApiResponse<IReadOnlyList<HealthRunDto>>> GetHealthHistoryAsync(int? count = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<HealthRunDto>>(count is null ? "/health/history" : $"/health/history?count={count.Value.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<IReadOnlyList<HealthDecisionDto>>> GetHealthDecisionsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<HealthDecisionDto>>("/health/decisions", ct);

    public Task<ApiResponse<HealthDecisionDto>> IgnoreHealthAlertAsync(HealthIgnoreRequest request, CancellationToken ct = default) =>
        PostAsync<HealthDecisionDto>("/health/decisions", request, ct);

    public Task<ApiResponse<HealthDecisionDto>> ReactivateHealthAlertAsync(long decisionId, CancellationToken ct = default) =>
        SendApiAsync<HealthDecisionDto>(() => http.DeleteAsync(Url($"/health/decisions/{decisionId.ToString(CultureInfo.InvariantCulture)}"), ct), ct);
}
