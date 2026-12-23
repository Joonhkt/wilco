using Entities.Models;

namespace Wilco.Services;

/// <summary>Gatus probes: calls of the client page, the VM page and the migration.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<IReadOnlyList<ProbeDto>>> GetProbesAsync(string? clientCode = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ProbeDto>>(clientCode is null ? "/probes" : $"/probes?client={Uri.EscapeDataString(clientCode)}", ct);

    public Task<ApiResponse<ProbeDto>> AddProbeAsync(ProbeRequest request, CancellationToken ct = default) => PostAsync<ProbeDto>("/probes", request, ct);

    public Task<ApiResponse<ProbeDto>> UpdateProbeAsync(int id, ProbeRequest request, CancellationToken ct = default) =>
        SendApiAsync<ProbeDto>(() => http.PutAsJsonAsync(Url($"/probes/{id}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteProbeAsync(int id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/probes/{id}"), ct), ct);

    public Task<ApiResponse<ProbeDto>> SetProbePausedAsync(int id, bool paused, CancellationToken ct = default) =>
        SendApiAsync<ProbeDto>(() => http.PutAsync(Url($"/probes/{id}/paused?paused={(paused ? "true" : "false")}"), null, ct), ct);

    public Task<ApiResponse<IReadOnlyList<ProbeDto>>> SetVmProbesPausedAsync(string datacenterId, int vmId, bool paused, CancellationToken ct = default) =>
        SendApiAsync<IReadOnlyList<ProbeDto>>(() => http.PutAsync(Url($"/probes/vm/{E(datacenterId)}/{vmId}/paused?paused={(paused ? "true" : "false")}"), null, ct), ct);

    public Task<ApiResponse<IReadOnlyList<ProbeClientAlerts>>> GetProbeAlertsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ProbeClientAlerts>>("/probes/alerts", ct);

    public Task<ApiResponse<ProbeClientAlerts>> SetProbeAlertsAsync(ProbeClientAlerts alerts, CancellationToken ct = default) =>
        SendApiAsync<ProbeClientAlerts>(() => http.PutAsJsonAsync(Url("/probes/alerts"), alerts, _PostOptions, ct), ct);

    public Task<ApiResponse<GatusConfigDto>> GetProbeConfigAsync(CancellationToken ct = default) => GetAsync<GatusConfigDto>("/probes/config", ct);

    public Task<ApiResponse<GatusConfigDto>> WriteProbeConfigAsync(CancellationToken ct = default) =>
        PostAsync<GatusConfigDto>("/probes/config/write", new { }, ct);

    public Task<ApiResponse<IReadOnlyList<GatusEndpointDto>>> GetProbeStatusAsync(string? clientCode = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GatusEndpointDto>>(clientCode is null ? "/probes/status" : $"/probes/status?client={Uri.EscapeDataString(clientCode)}", ct);

    public Task<ApiResponse<ProbeMigrationPreview>> GetProbeMigrationAsync(CancellationToken ct = default) =>
        GetAsync<ProbeMigrationPreview>("/probes/migration", ct);

    public Task<ApiResponse<int>> MigrateProbesAsync(ProbeMigrationRequest request, CancellationToken ct = default) =>
        PostAsync<int>("/probes/migration", request, ct);
}
