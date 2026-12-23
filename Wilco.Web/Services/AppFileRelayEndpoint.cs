using Entities.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;

namespace Wilco.Services;

/// <summary>
///     Single-use link of an application template (<c>/app-files/&lt;jeton&gt;</c>), called by the VM (curl or wget): anonymous, relayed as a
///     stream to the API with the token in a header (never in the call address, which a log would keep). A malformed token is not
///     sent; the API judges the rest (known, not expired, never served) and answers 404 otherwise.
/// </summary>
public static class AppFileRelayEndpoint
{
    public const string HttpClientName = "app-files";
    public const string Path = "/app-files";

    private static readonly string[] _Forwarded = ["Content-Type", "Content-Length", "Content-Disposition"];

    public static void MapAppFileRelay(this WebApplication app) =>
        app.MapGet(Path + "/{token}", RelayAsync).AllowAnonymous();

    private static async Task RelayAsync(HttpContext http, string token, IHttpClientFactory clients, IConfiguration configuration)
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;
        http.Response.Headers.CacheControl = "no-store";
        if (!AppTemplateRules.IsLinkToken(token))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var api = (configuration["ApiBaseUrl"] ?? "http://localhost:5078/api").TrimEnd('/');
        var root = api.EndsWith("/api", StringComparison.Ordinal) ? api[..^"/api".Length] : api;
        using var request = new HttpRequestMessage(HttpMethod.Get, root + "/api/app-files");
        request.Headers.Add("X-Wilco-Link", token);
        using var response = await ApiRelay.OpenAsync(http, () => clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted));
        if (response is null)
            return;
        http.Response.StatusCode = response.IsSuccessStatusCode ? StatusCodes.Status200OK : StatusCodes.Status404NotFound;
        if (!response.IsSuccessStatusCode)
            return;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers).Where(h => _Forwarded.Contains(h.Key, StringComparer.OrdinalIgnoreCase)))
            http.Response.Headers[name] = values.ToArray();
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await using var body = await response.Content.ReadAsStreamAsync(http.RequestAborted);
        await body.CopyToAsync(http.Response.Body, http.RequestAborted);
    }
}
