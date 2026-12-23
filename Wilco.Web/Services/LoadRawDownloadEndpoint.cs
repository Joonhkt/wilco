using Entities.Constants;
using Entities.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;

namespace Wilco.Services;

/// <summary>
///     "Raw data (zip)" of the Load and optimization report: the browser requests it here with its session, the interface relays it
///     from the API as a stream (nothing is kept). Read-only; the API checks the rights and puts neither token nor secret in the zip.
/// </summary>
internal static class LoadRawDownloadEndpoint
{
    public const string Path = "/rapports/charge/brut";

    /// <summary>Headers of the API response passed on as is.</summary>
    private static readonly string[] _Forwarded = ["Content-Type", "Content-Length", "Content-Disposition", "X-Wilco-Operation", "X-Content-Type-Options"];

    /// <summary>Address of the zip for the chosen filters (datacenter and node empty: all).</summary>
    public static string Url(string? datacenter, string? node, string timeframe, string cf) =>
        $"{Path}?timeframe={Uri.EscapeDataString(timeframe)}&cf={Uri.EscapeDataString(cf)}"
        + (string.IsNullOrWhiteSpace(datacenter) ? "" : "&datacenter=" + Uri.EscapeDataString(datacenter))
        + (string.IsNullOrWhiteSpace(node) ? "" : "&node=" + Uri.EscapeDataString(node));

    /// <summary>Same rights as the Reports page (<see cref="UserRoles.ReadInventory" />), stated here rather than left to the default rule alone; the API checks them again.</summary>
    public static void MapLoadRawDownload(this WebApplication app) =>
        app.MapGet(Path, RelayAsync).RequireAuthorization(new AuthorizeAttribute { Roles = UserRoles.ReadInventory });

    private static async Task RelayAsync(HttpContext http, IProxmoxApiClient api, string? datacenter = null, string? node = null, string timeframe = "month", string cf = "MAX")
    {
        // API error (rights, unknown datacenter): its JSON goes through as is; no "not found" page.
        if (http.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;
        using var response = await ApiRelay.OpenAsync(http, () => api.OpenLoadReportRawAsync(datacenter, node, timeframe, cf, http.RequestAborted));
        if (response is null)
            return;
        http.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers).Where(h => _Forwarded.Contains(h.Key, StringComparer.OrdinalIgnoreCase)))
            http.Response.Headers[name] = values.ToArray();
        http.Response.Headers.CacheControl = "no-store";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await using var body = await response.Content.ReadAsStreamAsync(http.RequestAborted);
        await body.CopyToAsync(http.Response.Body, http.RequestAborted);
    }
}
