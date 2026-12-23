using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Observability: Loki, Prometheus, Grafana in Settings ---

    public Task<ApiResponse<LokiStatusDto>> GetLokiStatusAsync(CancellationToken ct = default) => GetAsync<LokiStatusDto>("/logs/loki", ct);

    public Task<ApiResponse<LokiStatusDto>> SetLokiSecretAsync(LokiSecretRequest request, CancellationToken ct = default) =>
        SendApiAsync<LokiStatusDto>(() => http.PutAsJsonAsync(Url("/logs/loki/secret"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<LokiStatusDto>> TestLokiAsync(CancellationToken ct = default) => PostAsync<LokiStatusDto>("/logs/loki/test", new { }, ct);

    public Task<ApiResponse<PrometheusCollectDto>> GetPrometheusCollectAsync(CancellationToken ct = default) =>
        GetAsync<PrometheusCollectDto>("/prometheus/collect", ct);

    public Task<ApiResponse<PrometheusCollectCreatedDto>> CreatePrometheusCollectAsync(CancellationToken ct = default) =>
        PostAsync<PrometheusCollectCreatedDto>("/prometheus/collect", new { }, ct);

    public Task<ApiResponse<PrometheusCollectDto>> DeletePrometheusCollectAsync(CancellationToken ct = default) =>
        SendApiAsync<PrometheusCollectDto>(() => http.DeleteAsync(Url("/prometheus/collect"), ct), ct);

    public Task<ApiResponse<GrafanaStatusDto>> GetGrafanaAsync(CancellationToken ct = default) => GetAsync<GrafanaStatusDto>("/grafana", ct);

    public Task<ApiResponse<GrafanaStatusDto>> SetGrafanaTokenAsync(GrafanaTokenRequest request, CancellationToken ct = default) =>
        SendApiAsync<GrafanaStatusDto>(() => http.PutAsJsonAsync(Url("/grafana/token"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<GrafanaStatusDto>> TestGrafanaAsync(CancellationToken ct = default) => PostAsync<GrafanaStatusDto>("/grafana/test", new { }, ct);

    public Task<ApiResponse<GrafanaStatusDto>> PushGrafanaAsync(CancellationToken ct = default) => PostAsync<GrafanaStatusDto>("/grafana/push", new { }, ct);
}
