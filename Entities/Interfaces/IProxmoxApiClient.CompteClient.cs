using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Portal account of a client ("client-<name>" group of the client directory) ---
    Task<ApiResponse<ClientPortalAccountDto>> GetClientPortalAccountAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<ClientPortalAccountDto>> SetClientPortalAccountAsync(string code, ClientPortalAccountRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientPortalAccountDto>> RemoveClientPortalAccountAsync(string code, CancellationToken ct = default);
}
