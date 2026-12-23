using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    /// <summary>Application address in effect, its source, the connections that depend on it.</summary>
    Task<ApiResponse<PublicAddressDto>> GetPublicAddressAsync(CancellationToken ct = default);

    /// <summary>The API calls the address: is it reachable, and is it really this {app}?</summary>
    Task<ApiResponse<PublicAddressTestDto>> TestPublicAddressAsync(string? url, CancellationToken ct = default);

    /// <summary>Changes the address (empty: back to PUBLIC_URL); the API requires arming.</summary>
    Task<ApiResponse<PublicAddressDto>> SetPublicAddressAsync(string? url, CancellationToken ct = default);
}
