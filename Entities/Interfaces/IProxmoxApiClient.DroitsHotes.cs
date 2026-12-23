using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Check rights" of a host: Proxmox node, Docker host (read-only) ---
    Task<ApiResponse<HostRightsDto>> GetNodeRightsAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<HostRightsDto>> GetDockerRightsAsync(string datacenterId, int vmId, CancellationToken ct = default);
}
