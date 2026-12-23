using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Alertes de Proxmox ---

    public Task<ApiResponse<ProxmoxAlertsDto>> GetProxmoxAlertsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ProxmoxAlertsDto>($"/datacenters/{E(datacenterId)}/proxmox-alerts", ct);

    public Task<ApiResponse<ProxmoxAlertsDto>> EnableProxmoxAlertsAsync(string datacenterId, ProxmoxAlertsRequest request, CancellationToken ct = default) =>
        PutAsync<ProxmoxAlertsDto>($"/datacenters/{E(datacenterId)}/proxmox-alerts", request, ct);

    public Task<ApiResponse<ProxmoxAlertsDto>> DisableProxmoxAlertsAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<ProxmoxAlertsDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/proxmox-alerts"), ct), ct);
}
