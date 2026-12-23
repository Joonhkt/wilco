using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<PublicAddressDto>> GetPublicAddressAsync(CancellationToken ct = default) => GetAsync<PublicAddressDto>("/public-address", ct);

    public Task<ApiResponse<PublicAddressTestDto>> TestPublicAddressAsync(string? url, CancellationToken ct = default) =>
        PostAsync<PublicAddressTestDto>("/public-address/test", new PublicAddressRequest { Url = url }, ct);

    public Task<ApiResponse<PublicAddressDto>> SetPublicAddressAsync(string? url, CancellationToken ct = default) =>
        PutAsync<PublicAddressDto>("/public-address", new PublicAddressRequest { Url = url }, ct);
}
