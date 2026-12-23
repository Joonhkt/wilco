using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Rapports en base ---

    public Task<ApiResponse<IReadOnlyList<ReportRunDto>>> GetReportRunsAsync(ReportHistoryKind kind, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ReportRunDto>>("/reports/history/" + kind.ToString().ToLowerInvariant(), ct);

    public Task<ApiResponse<ReportRunDetailDto>> GetReportRunAsync(long id, CancellationToken ct = default) =>
        GetAsync<ReportRunDetailDto>("/reports/history/run/" + id.ToString(CultureInfo.InvariantCulture), ct);

    public Task<ApiResponse<VulnerabilityHistoryDto>> GetVulnerabilityHistoryAsync(CancellationToken ct = default) =>
        GetAsync<VulnerabilityHistoryDto>("/reports/history/vulnerabilities/open-fixed", ct);
}
