using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Journaux : Infrastructure › Journaux ---

    /// <summary>Reads the ticked sources over the period.</summary>
    Task<ApiResponse<LogsReadDto>> ReadLogsAsync(LogsQuery query, CancellationToken ct = default);

    /// <summary>Actual steps of the <paramref name="readId" /> reading (the one in <see cref="LogsQuery.ReadId" />), like those of the Load report.</summary>
    Task<ApiResponse<LoadReportProgressDto>> GetLogsProgressAsync(string readId, CancellationToken ct = default);

    /// <summary>"Context" of a line.</summary>
    Task<ApiResponse<IReadOnlyList<LogLineDto>>> GetLogContextAsync(LogContextRequest request, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<LogAlertDto>>> GetLogAlertsAsync(CancellationToken ct = default);
    Task<ApiResponse<LogAlertPreviewDto>> PreviewLogAlertAsync(LogAlertRequest request, CancellationToken ct = default);
    Task<ApiResponse<LogAlertDto>> CreateLogAlertAsync(LogAlertRequest request, CancellationToken ct = default);
    Task<ApiResponse<LogAlertDto>> UpdateLogAlertAsync(int number, LogAlertRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteLogAlertAsync(int number, CancellationToken ct = default);
}
