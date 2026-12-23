using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "PBS identities" block of a PBS server page ---
    Task<ApiResponse<IdentitiesDto>> GetPbsIdentitiesAsync(string serverId, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> RunPbsIdentitiesAsync(string serverId, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> StopPbsIdentitiesAsync(string serverId, IdentityStopRequest request, CancellationToken ct = default);
    Task<ApiResponse<IdentitiesDto>> SetPbsIdentitiesTokenAsync(string serverId, IdentityTokenRequest request, CancellationToken ct = default);
}
