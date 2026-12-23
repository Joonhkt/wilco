using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{

    public Task<ApiResponse<LogsReadDto>> ReadLogsAsync(LogsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = query.Sources.Select(s => $"sources={E(s)}").Concat(query.Levels.Select(l => $"levels={l}"))
            .Append($"hours={query.Hours.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(query.Search))
            parts = parts.Append($"search={E(query.Search)}");
        if (query.NodesOnly)
            parts = parts.Append("nodesOnly=true");
        // "Refresh": read again without the recent read of the VMs (otherwise the cache served it again).
        if (query.Fresh)
            parts = parts.Append("fresh=true");
        if (query.From is { } from)
            parts = parts.Append($"from={E(from.ToString("O", CultureInfo.InvariantCulture))}");
        if (query.To is { } to)
            parts = parts.Append($"to={E(to.ToString("O", CultureInfo.InvariantCulture))}");
        if (!string.IsNullOrWhiteSpace(query.ReadId))
            parts = parts.Append($"readId={E(query.ReadId)}");
        return GetAsync<LogsReadDto>($"/logs/read?{string.Join('&', parts)}", ct);
    }

    public Task<ApiResponse<LoadReportProgressDto>> GetLogsProgressAsync(string readId, CancellationToken ct = default) =>
        GetAsync<LoadReportProgressDto>($"/logs/progress?readId={E(readId)}", ct);

    public Task<ApiResponse<IReadOnlyList<LogLineDto>>> GetLogContextAsync(LogContextRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return GetAsync<IReadOnlyList<LogLineDto>>($"/logs/context?source={E(request.SourceId)}&at={E(request.At.ToString("O", CultureInfo.InvariantCulture))}" +
                                                  $"&message={E(LogRules.ClipContext(request.Message))}&hours={request.Hours.ToString(CultureInfo.InvariantCulture)}", ct);
    }

    public Task<ApiResponse<IReadOnlyList<LogAlertDto>>> GetLogAlertsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<LogAlertDto>>("/logs/alerts", ct);

    public Task<ApiResponse<LogAlertPreviewDto>> PreviewLogAlertAsync(LogAlertRequest request, CancellationToken ct = default) =>
        PostAsync<LogAlertPreviewDto>("/logs/alerts/preview", request, ct);

    public Task<ApiResponse<LogAlertDto>> CreateLogAlertAsync(LogAlertRequest request, CancellationToken ct = default) => PostAsync<LogAlertDto>("/logs/alerts", request, ct);

    public Task<ApiResponse<LogAlertDto>> UpdateLogAlertAsync(int number, LogAlertRequest request, CancellationToken ct = default) =>
        PutAsync<LogAlertDto>($"/logs/alerts/{number.ToString(CultureInfo.InvariantCulture)}", request, ct);

    public Task<ApiResponse<bool>> DeleteLogAlertAsync(int number, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/logs/alerts/{number.ToString(CultureInfo.InvariantCulture)}"), ct), ct);
}
