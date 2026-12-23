using Entities.Interfaces;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;

namespace Wilco.Services;

/// <summary>
///     Download of a file from a backup (Files window): the browser requests it here with its session, the interface
///     relays it from the API as a stream (nothing is kept), with the operation no. in a header. Session required (default rule); the API checks
///     the "Backups" right on the VM and records the download.
/// </summary>
internal static class BackupFilesDownloadEndpoint
{
    public const string Path = "/sauvegardes/fichiers";

    /// <summary>Headers of the API response passed on as is.</summary>
    private static readonly string[] _Forwarded = ["Content-Type", "Content-Length", "Content-Disposition", "X-Wilco-Operation", "X-Content-Type-Options"];

    /// <summary>Address of a download: volume, chosen items and those that are folders.</summary>
    public static string Url(string datacenterId, int vmId, string volume, IEnumerable<(string Path, bool Folder)> items) =>
        $"{Path}/{Uri.EscapeDataString(datacenterId)}/{vmId}?{Query(volume, items)}";

    public static string Query(string volume, IEnumerable<(string Path, bool Folder)> items) =>
        "volume=" + Uri.EscapeDataString(volume) + string.Concat(items.Select(i =>
            "&path=" + Uri.EscapeDataString(i.Path) + (i.Folder ? "&folder=" + Uri.EscapeDataString(i.Path) : "")));

    public static void MapBackupFilesDownload(this WebApplication app) =>
        app.MapGet(Path + "/{datacenterId}/{vmId:int}", RelayAsync);

    private static async Task RelayAsync(HttpContext http, string datacenterId, int vmId, IProxmoxApiClient api)
    {
        // API error (rights, unreadable partition): its JSON goes through as is, the window reads it; no "not found" page.
        if (http.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;
        using var response = await ApiRelay.OpenAsync(http, () => api.OpenBackupFilesDownloadAsync(datacenterId, vmId, http.Request.QueryString.Value?.TrimStart('?') ?? "", http.RequestAborted));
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
