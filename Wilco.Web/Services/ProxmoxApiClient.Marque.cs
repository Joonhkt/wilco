using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Settings › Branding: application logo ---

    public Task<ApiResponse<BrandDto>> UploadBrandLogoAsync(BrandLogoRequest request, CancellationToken ct = default) =>
        SendApiAsync<BrandDto>(() => http.PutAsJsonAsync(Url("/marque/logo"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<BrandDto>> RemoveBrandLogoAsync(CancellationToken ct = default) =>
        SendApiAsync<BrandDto>(() => http.DeleteAsync(Url("/marque/logo"), ct), ct);
}
