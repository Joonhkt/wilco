using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Mail de rapport ---

    public Task<ApiResponse<ReportMailConfigDto>> GetReportMailAsync(CancellationToken ct = default) =>
        GetAsync<ReportMailConfigDto>("/report-mail", ct);

    public Task<ApiResponse<ReportMailConfigDto>> SaveReportMailAsync(ReportLayoutDto layout, CancellationToken ct = default) =>
        SendApiAsync<ReportMailConfigDto>(() => http.PutAsJsonAsync(Url("/report-mail"), layout, _PostOptions, ct), ct);

    public Task<ApiResponse<IReadOnlyList<ReportKeywordValueDto>>> GetReportMailValuesAsync(ReportLayoutDto layout, CancellationToken ct = default) =>
        SendApiAsync<IReadOnlyList<ReportKeywordValueDto>>(() => http.PostAsJsonAsync(Url("/report-mail/values"), layout, _PostOptions, ct), ct);

    public Task<ApiResponse<ReportPreviewDto>> PreviewReportMailAsync(ReportLayoutDto layout, bool shortVersion, CancellationToken ct = default) =>
        SendApiAsync<ReportPreviewDto>(() => http.PostAsJsonAsync(Url($"/report-mail/preview?short={Bool(shortVersion)}"), layout, _PostOptions, ct), ct);

    public Task<ApiResponse<ReportTestResultDto>> TestReportMailAsync(ReportLayoutDto layout, bool shortVersion, string? recipient = null,
        CancellationToken ct = default) =>
        SendApiAsync<ReportTestResultDto>(() => http.PostAsJsonAsync(
            Url($"/report-mail/test?short={Bool(shortVersion)}{(string.IsNullOrWhiteSpace(recipient) ? "" : $"&to={Uri.EscapeDataString(recipient.Trim())}")}"), layout, _PostOptions, ct), ct);
}
