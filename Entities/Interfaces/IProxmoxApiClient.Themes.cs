using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Themes: list, catalog, files, upload of a .zip by an administrator, each person's choice.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<IReadOnlyList<ThemeDto>>> GetThemesAsync(CancellationToken ct = default);
    Task<ApiResponse<ThemeCatalogDto>> GetThemeCatalogAsync(CancellationToken ct = default);
    Task<ApiResponse<ThemeFileDto>> GetThemeFileAsync(string id, string path, CancellationToken ct = default);
    Task<ApiResponse<ThemeCheckDto>> CheckThemeAsync(byte[] zip, string fileName, CancellationToken ct = default);
    Task<ApiResponse<ThemeDto>> AddThemeAsync(byte[] zip, string fileName, CancellationToken ct = default);
    Task<ApiResponse<ThemeDto>> ReplaceThemeAsync(string id, byte[] zip, string fileName, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteThemeAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<ThemeFileDto>> DownloadThemeAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<ThemeFolderStatusDto>> GetThemeFolderAsync(CancellationToken ct = default);
    Task<ApiResponse<ThemeFolderStatusDto>> ScanThemeFolderAsync(CancellationToken ct = default);
    Task<ApiResponse<MyThemeDto>> GetMyThemeAsync(CancellationToken ct = default);
    Task<ApiResponse<MyThemeDto>> SetMyThemeAsync(string? theme, CancellationToken ct = default);
}
