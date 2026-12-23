using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Report mail: layout, keywords, preview, test.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<ReportMailConfigDto>> GetReportMailAsync(CancellationToken ct = default);
    Task<ApiResponse<ReportMailConfigDto>> SaveReportMailAsync(ReportLayoutDto layout, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ReportKeywordValueDto>>> GetReportMailValuesAsync(ReportLayoutDto layout, CancellationToken ct = default);
    Task<ApiResponse<ReportPreviewDto>> PreviewReportMailAsync(ReportLayoutDto layout, bool shortVersion, CancellationToken ct = default);
    Task<ApiResponse<ReportTestResultDto>> TestReportMailAsync(ReportLayoutDto layout, bool shortVersion, string? recipient = null,
        CancellationToken ct = default);
}
