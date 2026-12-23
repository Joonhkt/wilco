using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Gatus probes: probes, alerts per client, wilco.yaml, states read from Gatus, migration from Uptime Kuma.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<IReadOnlyList<ProbeDto>>> GetProbesAsync(string? clientCode = null, CancellationToken ct = default);
    Task<ApiResponse<ProbeDto>> AddProbeAsync(ProbeRequest request, CancellationToken ct = default);
    Task<ApiResponse<ProbeDto>> UpdateProbeAsync(int id, ProbeRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteProbeAsync(int id, CancellationToken ct = default);

    /// <summary>Pauses or resumes a probe.</summary>
    Task<ApiResponse<ProbeDto>> SetProbePausedAsync(int id, bool paused, CancellationToken ct = default);

    /// <summary>Pauses or resumes all probes of a VM.</summary>
    Task<ApiResponse<IReadOnlyList<ProbeDto>>> SetVmProbesPausedAsync(string datacenterId, int vmId, bool paused, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ProbeClientAlerts>>> GetProbeAlertsAsync(CancellationToken ct = default);
    Task<ApiResponse<ProbeClientAlerts>> SetProbeAlertsAsync(ProbeClientAlerts alerts, CancellationToken ct = default);
    Task<ApiResponse<GatusConfigDto>> GetProbeConfigAsync(CancellationToken ct = default);
    Task<ApiResponse<GatusConfigDto>> WriteProbeConfigAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<GatusEndpointDto>>> GetProbeStatusAsync(string? clientCode = null, CancellationToken ct = default);
    Task<ApiResponse<ProbeMigrationPreview>> GetProbeMigrationAsync(CancellationToken ct = default);
    Task<ApiResponse<int>> MigrateProbesAsync(ProbeMigrationRequest request, CancellationToken ct = default);
}
