using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Web links (Proxmox VE and PBS interfaces) ---

    /// <summary>Web links of the caller's datacenters (those readable in full) and PBS servers, as they were generated: no reading of Proxmox.</summary>
    Task<ApiResponse<IReadOnlyList<EndpointLinksDto>>> GetWebLinksAsync(CancellationToken ct = default);

    /// <summary>Regenerates the links of a datacenter or a PBS server (nodes or datastores read again from Proxmox, then kept).</summary>
    Task<ApiResponse<EndpointLinksDto>> RegenerateWebLinksAsync(string endpointId, CancellationToken ct = default);
}
