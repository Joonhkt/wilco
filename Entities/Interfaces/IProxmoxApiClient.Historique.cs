using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Reports in the database: "History" of each report and vulnerability history.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<IReadOnlyList<ReportRunDto>>> GetReportRunsAsync(ReportHistoryKind kind, CancellationToken ct = default);
    Task<ApiResponse<ReportRunDetailDto>> GetReportRunAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<VulnerabilityHistoryDto>> GetVulnerabilityHistoryAsync(CancellationToken ct = default);
}
