using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Reports › Load and optimization: read-only ---

    /// <summary>
    ///     Load report: one block per datacenter read; <paramref name="datacenter" /> and <paramref name="node" />: a single one (null: all);
    ///     <paramref name="timeframe" />: hour, day, week, month or year; <paramref name="cf" />: MAX or AVERAGE;
    ///     <paramref name="refresh" />: also reads again the hardware kept in memory by the API.
    /// </summary>
    Task<ApiResponse<LoadReportDto>> GetLoadReportAsync(string? datacenter, string? node, string timeframe = "month", string cf = "MAX",
        bool refresh = false, string? readId = null, CancellationToken ct = default);

    /// <summary>Actual steps of the <paramref name="readId" /> reading of the report, for the two loading rings.</summary>
    Task<ApiResponse<LoadReportProgressDto>> GetLoadReportProgressAsync(string readId, CancellationToken ct = default);

    /// <summary>Expected loading time of the report, in seconds.</summary>
    Task<ApiResponse<LoadReportEtaDto>> GetLoadReportEtaAsync(string? datacenter, string timeframe = "month", bool refresh = false, CancellationToken ct = default);

    /// <summary>The "raw data" zip of the same report (stream to be read by the caller, like a backup file).</summary>
    Task<HttpResponseMessage> OpenLoadReportRawAsync(string? datacenter, string? node, string timeframe = "month", string cf = "MAX",
        CancellationToken ct = default);

    /// <summary>"Ask the AI" on the Load report: leads per axis, based on the report read again on the server side.</summary>
    Task<ApiResponse<AiLoadAdviceDto>> AskLoadAdviceAsync(AiLoadAdviceRequest request, CancellationToken ct = default);

    /// <summary>"Ask the AI" on a capacity tile: advice on one axis of a cluster, based on the report read again on the server side.</summary>
    Task<ApiResponse<AiCapacityAdviceDto>> AskCapacityAdviceAsync(AiCapacityAdviceRequest request, CancellationToken ct = default);
}
