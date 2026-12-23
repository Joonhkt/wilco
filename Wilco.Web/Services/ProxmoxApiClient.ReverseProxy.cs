using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Reverse proxy page ---

    public Task<ApiResponse<ReverseProxyPageDto>> GetReverseProxiesAsync(bool refresh = false, CancellationToken ct = default) =>
        GetAsync<ReverseProxyPageDto>(refresh ? "/reverse-proxies?refresh=true" : "/reverse-proxies", ct);

    public Task<ApiResponse<IReadOnlyList<ReverseProxyDto>>> GetReverseProxyConfigAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ReverseProxyDto>>("/reverse-proxies/config", ct);

    public Task<ApiResponse<ReverseProxyDto>> SaveReverseProxyAsync(string? id, ReverseProxyRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<ReverseProxyDto>(() => http.PostAsJsonAsync(Url("/reverse-proxies"), request, _PostOptions, ct), ct)
            : SendApiAsync<ReverseProxyDto>(() => http.PutAsJsonAsync(Url($"/reverse-proxies/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteReverseProxyAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/reverse-proxies/{E(id)}"), ct), ct);

    public Task<ApiResponse<ReverseProxyReadingDto>> ReadReverseProxyAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxyReadingDto>(() => http.PostAsync(Url($"/reverse-proxies/{E(id)}/read"), null, ct), ct);

    public Task<ApiResponse<ReverseProxyAccountProbeDto>> ProbeReverseProxyAccountAsync(string id, CancellationToken ct = default) =>
        GetAsync<ReverseProxyAccountProbeDto>($"/reverse-proxies/{E(id)}/write-account", ct);

    public Task<ApiResponse<ReverseProxyAccountResultDto>> InstallReverseProxyAccountAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxyAccountResultDto>(() => http.PostAsJsonAsync(Url($"/reverse-proxies/{E(id)}/write-account"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ReverseProxyAccountProbeDto>> ProbeReverseProxyAccessAsync(string id, ReverseProxyAccountStep step, CancellationToken ct = default) =>
        GetAsync<ReverseProxyAccountProbeDto>(AccessUrl(id, step), ct);

    public Task<ApiResponse<ReverseProxyAccountResultDto>> InstallReverseProxyAccessAsync(string id, ReverseProxyAccountStep step, ReverseProxyAccountRequest request, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxyAccountResultDto>(() => http.PostAsJsonAsync(Url(AccessUrl(id, step)), request, _PostOptions, ct), ct);

    private static string AccessUrl(string id, ReverseProxyAccountStep step) => step switch
    {
        ReverseProxyAccountStep.Read => $"/reverse-proxies/{E(id)}/read-account",
        ReverseProxyAccountStep.ReadWrite => $"/reverse-proxies/{E(id)}/write-account/with-read",
        ReverseProxyAccountStep.RemoveWrite => $"/reverse-proxies/{E(id)}/write-account/remove",
        _ => $"/reverse-proxies/{E(id)}/write-account"
    };

    public Task<ApiResponse<ReverseProxyEditOptionsDto>> GetReverseProxySiteOptionsAsync(string id, string? site, CancellationToken ct = default) =>
        GetAsync<ReverseProxyEditOptionsDto>(site is null ? $"/reverse-proxies/{E(id)}/sites/options" : $"/reverse-proxies/{E(id)}/sites/options?site={E(site)}", ct);

    public Task<ApiResponse<ReverseProxySitePreviewDto>> PreviewReverseProxySiteAsync(string id, ReverseProxySiteRequest request, string? pageHost, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxySitePreviewDto>(() => http.PostAsJsonAsync(Url($"/reverse-proxies/{E(id)}/sites/preview?pageHost={E(pageHost ?? "")}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ReverseProxySitePreviewDto>> PreviewReverseProxySitesAsync(string id, ReverseProxySiteBatchRequest request, string? pageHost, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxySitePreviewDto>(() => http.PostAsJsonAsync(Url($"/reverse-proxies/{E(id)}/sites/batch-preview?pageHost={E(pageHost ?? "")}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ReverseProxySiteResultDto>> ApplyReverseProxySiteAsync(string id, ReverseProxySiteApplyRequest request, CancellationToken ct = default) =>
        SendApiAsync<ReverseProxySiteResultDto>(() => http.PostAsJsonAsync(Url($"/reverse-proxies/{E(id)}/sites/apply"), request, _PostOptions, ct), ct);
}
