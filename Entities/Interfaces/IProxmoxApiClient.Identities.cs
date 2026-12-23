using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Proxmox identities" block of a datacenter page ---
    Task<ApiResponse<IdentitiesDto>> GetIdentitiesAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> RunIdentitiesAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> StopIdentitiesAsync(string datacenterId, IdentityStopRequest request, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> SetIdentitiesTokenAsync(string datacenterId, IdentityTokenRequest request, CancellationToken ct = default);
}
