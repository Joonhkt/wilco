using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Settings › Branding: application logo ---

    /// <summary>Replaces the logo (PNG or SVG, 1 MB at most); returns its new marker.</summary>
    Task<ApiResponse<BrandDto>> UploadBrandLogoAsync(BrandLogoRequest request, CancellationToken ct = default);

    /// <summary>Removes the logo: back to the default logo.</summary>
    Task<ApiResponse<BrandDto>> RemoveBrandLogoAsync(CancellationToken ct = default);
}
