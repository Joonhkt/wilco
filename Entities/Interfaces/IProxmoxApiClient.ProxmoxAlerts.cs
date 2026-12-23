using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Proxmox alerts (Settings › Notifications) ---

    /// <summary>State of a datacenter's Proxmox alerts.</summary>
    Task<ApiResponse<ProxmoxAlertsDto>> GetProxmoxAlertsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Enables: wilco target and rule set, test mail if requested.</summary>
    Task<ApiResponse<ProxmoxAlertsDto>> EnableProxmoxAlertsAsync(string datacenterId, ProxmoxAlertsRequest request, CancellationToken ct = default);

    /// <summary>Disables: wilco target and rule removed.</summary>
    Task<ApiResponse<ProxmoxAlertsDto>> DisableProxmoxAlertsAsync(string datacenterId, CancellationToken ct = default);
}
