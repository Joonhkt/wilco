using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Options;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     Themes served to the pages: catalog read from the API then read again every 30 seconds (on behalf of the interface in Local and Dev mode, otherwise on behalf
///     of the person), stylesheet of each theme written by <see cref="ThemeCss" />, files (logo, backgrounds) kept in memory. Read again after
///     each addition, replacement, deletion or change of the default theme made from this interface.
/// </summary>
internal sealed class ThemeCatalog(IHttpClientFactory factory, IConfiguration config, IOptions<UiAuthenticationOptions> options, TimeProvider time,
    ILogger<ThemeCatalog> logger) : IDisposable
{
    public const string HttpClientName = "themes";

    /// <summary>Cookie of the person's theme, set by the page (no secret: a theme identifier).</summary>
    public const string Cookie = "wilco.theme";

    /// <summary>Address of the files of a theme.</summary>
    public const string FilePath = "/theme-fichier";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, ThemeFileDto> _Files = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _Gate = new(1, 1);
    private volatile ThemeCatalogDto? _Catalog;
    private volatile IReadOnlyDictionary<string, string> _Css = new Dictionary<string, string>();

    // API unreachable: no new attempt before this delay, so as not to slow down each page (technical, not adjustable).
    private static readonly TimeSpan _Retry = TimeSpan.FromSeconds(15);
    private DateTimeOffset _FailedAt = DateTimeOffset.MinValue;

    // Catalog read again after this delay: a theme imported from the folder or changed elsewhere appears without restarting (technical, not adjustable).
    private static readonly TimeSpan _Refresh = TimeSpan.FromSeconds(30);
    private DateTimeOffset _LoadedAt = DateTimeOffset.MinValue;

    private string BaseUrl => ApiBase.Of(config);

    /// <summary>
    ///     Catalog, read at the first request then read again every 30 seconds; null if the API does not answer and no catalog has been read
    ///     (the pages then keep the interface without a theme). If the reread fails, the old catalog is kept.
    /// </summary>
    public async Task<ThemeCatalogDto?> GetAsync(IProxmoxApiClient? api = null, CancellationToken ct = default)
    {
        if (_Catalog is { } ready && time.GetUtcNow() - _LoadedAt < _Refresh)
            return ready;
        await _Gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var previous = _Catalog;
            if (previous is not null && now - _LoadedAt < _Refresh)
                return previous;
            if (api is null && now - _FailedAt < _Retry)
                return previous;
            var catalog = await ServiceGetAsync<ThemeCatalogDto>("/themes/catalog", ct);
            if (catalog is null && api is not null && await api.GetThemeCatalogAsync(ct) is { Success: true, Data: { } mine })
                catalog = mine;
            if (catalog is null)
            {
                _FailedAt = now;
                return previous;
            }

            // The key of _Files does not have the version: a changed theme would keep the old logo.
            if (previous is not null && Changed(previous, catalog))
                _Files.Clear();
            _Css = catalog.Themes.ToDictionary(t => t.Id, t => ThemeCss.Build(t.Manifest, path => FileUrl(t.Id, t.Version, path)), StringComparer.Ordinal);
            _Catalog = catalog;
            _LoadedAt = now;
            // Preview of the backup email template: in the colors of the default theme, like the emails sent.
            if (catalog.Themes.FirstOrDefault(t => t.Id == catalog.Default) is { } fallback)
                MailPalette.Set(MailPalette.From(fallback.Manifest, fallback.Id, fallback.Version));
            return catalog;
        }
        finally
        {
            _Gate.Release();
        }
    }

    /// <summary>Default theme or set of identifier + version pairs different.</summary>
    private static bool Changed(ThemeCatalogDto before, ThemeCatalogDto after) =>
        !string.Equals(before.Default, after.Default, StringComparison.Ordinal)
        || !before.Themes.Select(t => (t.Id, t.Version)).ToHashSet().SetEquals(after.Themes.Select(t => (t.Id, t.Version)));

    /// <summary>Theme to apply: the requested one if it exists, otherwise the default theme; its stylesheet.</summary>
    /// <param name="wanted">Requested theme.</param>
    /// <param name="api">Read on behalf of the signed-in person.</param>
    /// <param name="motionSetting">Setting "Appearance: loading indicator motion"; other than "Follow the theme", it replaces the theme's motion.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<(string Id, string Css)> StyleAsync(string? wanted, IProxmoxApiClient? api = null, string? motionSetting = null, CancellationToken ct = default)
    {
        var catalog = await GetAsync(api, ct);
        if (catalog is null)
            return (ThemeTokens.BaseId, ThemeCss.Build(BuiltInThemes.Base, _ => ""));
        var id = wanted is not null && _Css.ContainsKey(wanted) ? wanted : catalog.Default;
        var css = _Css.GetValueOrDefault(id, "");
        if (SpinnerMotions.Normalize(motionSetting) is { } motion && catalog.Themes.FirstOrDefault(t => t.Id == id) is { } theme)
            css += ThemeCss.SpinnerMotion(theme.Manifest, motion);
        return (id, css);
    }

    /// <summary>File of a theme (logo, background): read once from the API.</summary>
    public async Task<ThemeFileDto?> FileAsync(string id, string path, IProxmoxApiClient? api, CancellationToken ct)
    {
        var key = $"{id}|{path}";
        if (_Files.TryGetValue(key, out var cached))
            return cached;
        var url = $"/themes/{Uri.EscapeDataString(id)}/file?path={Uri.EscapeDataString(path)}";
        var file = await ServiceGetAsync<ThemeFileDto>(url, ct);
        if (file is null && api is not null && await api.GetThemeFileAsync(id, path, ct) is { Success: true, Data: { } mine })
            file = mine;
        if (file is not null)
            _Files[key] = file;
        return file;
    }

    public void Dispose() => _Gate.Dispose();

    /// <summary>Themes changed: the catalog and the files will be read again.</summary>
    public void Invalidate()
    {
        _Catalog = null;
        _LoadedAt = DateTimeOffset.MinValue;
        _Files.Clear();
    }

    /// <summary>Address of a theme file; the version changes the address at each replacement (browser cache).</summary>
    public static string FileUrl(string id, string version, string path) =>
        $"{FilePath}/{Uri.EscapeDataString(id)}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?v={Uri.EscapeDataString(version)}";

    /// <summary>Read on behalf of the interface: technical token in Local mode, nothing in Dev mode; null if refused or unreachable.</summary>
    private async Task<T?> ServiceGetAsync<T>(string path, CancellationToken ct) where T : class
    {
        var mode = options.Value.Mode;
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        if (LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey) is { } key)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                LocalApiTokens.ForWeb(key, time));
        else if (!string.Equals(mode, "Dev", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Thèmes : {Path} refusé par l'API ({Status})", path, (int)response.StatusCode);
                return null;
            }

            return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(_Json, ct))?.Data;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Thèmes : API injoignable ({Path})", path);
            return null;
        }
    }
}
