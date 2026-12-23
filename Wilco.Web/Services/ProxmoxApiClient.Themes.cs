using System.Net.Http.Headers;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Themes ---

    public Task<ApiResponse<IReadOnlyList<ThemeDto>>> GetThemesAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<ThemeDto>>("/themes", ct);

    public Task<ApiResponse<ThemeCatalogDto>> GetThemeCatalogAsync(CancellationToken ct = default) => GetAsync<ThemeCatalogDto>("/themes/catalog", ct);

    public Task<ApiResponse<ThemeFileDto>> GetThemeFileAsync(string id, string path, CancellationToken ct = default) =>
        GetAsync<ThemeFileDto>($"/themes/{E(id)}/file?path={E(path)}", ct);

    public Task<ApiResponse<ThemeCheckDto>> CheckThemeAsync(byte[] zip, string fileName, CancellationToken ct = default) =>
        SendZipAsync<ThemeCheckDto>(HttpMethod.Post, $"/themes/check?fileName={E(fileName)}", zip, ct);

    public Task<ApiResponse<ThemeDto>> AddThemeAsync(byte[] zip, string fileName, CancellationToken ct = default) =>
        SendZipAsync<ThemeDto>(HttpMethod.Post, $"/themes?fileName={E(fileName)}", zip, ct);

    public Task<ApiResponse<ThemeDto>> ReplaceThemeAsync(string id, byte[] zip, string fileName, CancellationToken ct = default) =>
        SendZipAsync<ThemeDto>(HttpMethod.Put, $"/themes/{E(id)}?fileName={E(fileName)}", zip, ct);

    public Task<ApiResponse<bool>> DeleteThemeAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/themes/{E(id)}"), ct), ct);

    public Task<ApiResponse<ThemeFileDto>> DownloadThemeAsync(string id, CancellationToken ct = default) => GetAsync<ThemeFileDto>($"/themes/{E(id)}/zip", ct);

    public Task<ApiResponse<ThemeFolderStatusDto>> GetThemeFolderAsync(CancellationToken ct = default) => GetAsync<ThemeFolderStatusDto>("/themes/folder", ct);

    public Task<ApiResponse<ThemeFolderStatusDto>> ScanThemeFolderAsync(CancellationToken ct = default) =>
        SendApiAsync<ThemeFolderStatusDto>(() => http.PostAsync(Url("/themes/folder/scan"), null, ct), ct);

    public Task<ApiResponse<MyThemeDto>> GetMyThemeAsync(CancellationToken ct = default) => GetAsync<MyThemeDto>("/me/theme", ct);

    public Task<ApiResponse<MyThemeDto>> SetMyThemeAsync(string? theme, CancellationToken ct = default) =>
        SendApiAsync<MyThemeDto>(() => http.PutAsJsonAsync(Url("/me/theme"), new MyThemeRequest { Theme = theme }, _PostOptions, ct), ct);

    private Task<ApiResponse<T>> SendZipAsync<T>(HttpMethod method, string path, byte[] zip, CancellationToken ct) =>
        SendApiAsync<T>(() =>
        {
            var request = new HttpRequestMessage(method, Url(path)) { Content = new ByteArrayContent(zip) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            return http.SendAsync(request, ct);
        }, ct);
}
