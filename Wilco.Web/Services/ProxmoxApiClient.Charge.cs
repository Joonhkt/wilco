using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Reports › Load and optimization ---

    public Task<ApiResponse<LoadReportDto>> GetLoadReportAsync(string? datacenter, string? node, string timeframe = "month", string cf = "MAX",
        bool refresh = false, string? readId = null, CancellationToken ct = default) =>
        GetAsync<LoadReportDto>((refresh ? "/reports/load/refresh" : "/reports/load") + LoadQuery(datacenter, node, timeframe, cf)
            + (string.IsNullOrWhiteSpace(readId) ? "" : "&readId=" + E(readId)), ct);

    /// <summary>Real steps of the current reading: read every second by the page during loading.</summary>
    public Task<ApiResponse<LoadReportProgressDto>> GetLoadReportProgressAsync(string readId, CancellationToken ct = default) =>
        GetAsync<LoadReportProgressDto>($"/reports/load/progress?readId={E(readId)}", ct);

    /// <summary>Expected loading duration: called just before the report, for the progress bar.</summary>
    public Task<ApiResponse<LoadReportEtaDto>> GetLoadReportEtaAsync(string? datacenter, string timeframe = "month", bool refresh = false, CancellationToken ct = default) =>
        GetAsync<LoadReportEtaDto>($"/reports/load/eta?timeframe={Uri.EscapeDataString(timeframe)}&refresh={(refresh ? "true" : "false")}"
            + (string.IsNullOrEmpty(datacenter) ? "" : "&datacenter=" + Uri.EscapeDataString(datacenter)), ct);

    /// <summary>Target CPU of a node (Load report): save or remove.</summary>
    public Task<ApiResponse<LoadCpuTargetDto>> SaveLoadCpuTargetAsync(string datacenterId, string node, LoadCpuTargetRequest request, CancellationToken ct = default) =>
        SendApiAsync<LoadCpuTargetDto>(() => http.PutAsJsonAsync(Url($"/reports/load/{Uri.EscapeDataString(datacenterId)}/targets/{Uri.EscapeDataString(node)}"), request,
            _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> RemoveLoadCpuTargetAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/reports/load/{Uri.EscapeDataString(datacenterId)}/targets/{Uri.EscapeDataString(node)}"), ct), ct);

    /// <summary>"Before / after" baseline of a datacenter: save the current capacity or remove the active one.</summary>
    public Task<ApiResponse<bool>> SaveLoadReferenceAsync(string datacenterId, string timeframe, string cf, CancellationToken ct = default) =>
        PostAsync<bool>($"/reports/load/{Uri.EscapeDataString(datacenterId)}/reference?timeframe={Uri.EscapeDataString(timeframe)}&cf={Uri.EscapeDataString(cf)}", new { }, ct);

    public Task<ApiResponse<bool>> RemoveLoadReferenceAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/reports/load/{Uri.EscapeDataString(datacenterId)}/reference"), ct), ct);

    public Task<HttpResponseMessage> OpenLoadReportRawAsync(string? datacenter, string? node, string timeframe = "month", string cf = "MAX",
        CancellationToken ct = default) =>
        // A download is a request of the person themselves (like the files of a backup), relayed as a stream.
        http.SendAsync(Streaming(new HttpRequestMessage(HttpMethod.Get, Url("/reports/load/raw" + LoadQuery(datacenter, node, timeframe, cf)))),
            HttpCompletionOption.ResponseHeadersRead, ct);

    private static HttpRequestMessage Streaming(HttpRequestMessage request)
    {
        request.Options.Set(ApiTimeoutHandler.Streamed, true);
        return request;
    }

    public Task<ApiResponse<AiLoadAdviceDto>> AskLoadAdviceAsync(AiLoadAdviceRequest request, CancellationToken ct = default) =>
        PostAsync<AiLoadAdviceDto>("/ai/load-advice", request, ct);

    public Task<ApiResponse<AiCapacityAdviceDto>> AskCapacityAdviceAsync(AiCapacityAdviceRequest request, CancellationToken ct = default) =>
        PostAsync<AiCapacityAdviceDto>("/ai/load-advice/capacity", request, ct);

    private static string LoadQuery(string? datacenter, string? node, string timeframe, string cf) =>
        $"?timeframe={E(timeframe)}&cf={E(cf)}{(string.IsNullOrWhiteSpace(datacenter) ? "" : "&datacenter=" + E(datacenter))}"
        + (string.IsNullOrWhiteSpace(node) ? "" : "&node=" + E(node));
}
