using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Observability: Loki, Prometheus, Grafana in Settings ---

    /// <summary>Loki: configured or not, secret in the vault or not (never the secret).</summary>
    Task<ApiResponse<LokiStatusDto>> GetLokiStatusAsync(CancellationToken ct = default);

    Task<ApiResponse<LokiStatusDto>> SetLokiSecretAsync(LokiSecretRequest request, CancellationToken ct = default);

    /// <summary>Reads the Loki labels (read-only): <see cref="LokiStatusDto.TestError" /> says why if Loki does not respond.</summary>
    Task<ApiResponse<LokiStatusDto>> TestLokiAsync(CancellationToken ct = default);

    /// <summary>Prometheus scrape token: active or not, last call (never the token).</summary>
    Task<ApiResponse<PrometheusCollectDto>> GetPrometheusCollectAsync(CancellationToken ct = default);

    /// <summary>Creates or regenerates the scrape token; the token is returned only here.</summary>
    Task<ApiResponse<PrometheusCollectCreatedDto>> CreatePrometheusCollectAsync(CancellationToken ct = default);

    Task<ApiResponse<PrometheusCollectDto>> DeletePrometheusCollectAsync(CancellationToken ct = default);

    Task<ApiResponse<GrafanaStatusDto>> GetGrafanaAsync(CancellationToken ct = default);

    Task<ApiResponse<GrafanaStatusDto>> SetGrafanaTokenAsync(GrafanaTokenRequest request, CancellationToken ct = default);

    /// <summary>Tests Grafana and reads the state of each dashboard (read-only).</summary>
    Task<ApiResponse<GrafanaStatusDto>> TestGrafanaAsync(CancellationToken ct = default);

    /// <summary>Pushes the four supplied dashboards to the "Wilco" folder.</summary>
    Task<ApiResponse<GrafanaStatusDto>> PushGrafanaAsync(CancellationToken ct = default);
}
