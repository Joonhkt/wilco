using System.Collections.Concurrent;
using System.Globalization;
using Entities.Services;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;

namespace Wilco.Services;

/// <summary>
///     HTTP relay of the lab MCP server: Claude Code calls "https://wilco/mcp" with its personal token, the interface copies the
///     request to the API (not published) and returns the response as a stream (JSON or SSE). The API authenticates the token; here, no session.
/// </summary>
internal static class McpRelayEndpoint
{
    public const string Path = "/mcp";
    public const string HttpClientName = "mcp-relay";

    /// <summary>Beyond that, finished waits are forgotten (bounded memory against many addresses).</summary>
    private const int PurgeAbove = 1000;

    /// <summary>Addresses stopped by a 429 from the API (per-address rate limit of /mcp): refused here until the end of the wait.</summary>
    private static readonly ConcurrentDictionary<string, DateTimeOffset> _Blocked = new(StringComparer.Ordinal);

    public static void MapMcpRelay(this WebApplication app) =>
        app.Map(Path, RelayAsync).AllowAnonymous().DisableAntiforgery();

    private static async Task RelayAsync(HttpContext http, IHttpClientFactory clients, IConfiguration configuration)
    {
        // An error response from the API (401…) goes through as is, without the interface "not found" page.
        if (http.Features.Get<IStatusCodePagesFeature>() is { } statusPages)
            statusPages.Enabled = false;

        // Address stopped by the API (loop, fake tokens): 429 here, without calling the API again or reading the token again, until the end of the wait.
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "?";
        var now = Now(http);
        if (_Blocked.TryGetValue(ip, out var until))
        {
            if (now < until)
            {
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling((until - now).TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return;
            }

            _Blocked.TryRemove(ip, out _);
        }

        using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), McpRelayRules.Target(configuration["ApiBaseUrl"]));
        if (http.Request.ContentLength > 0 || http.Request.Headers.TransferEncoding.Count > 0 || http.Request.ContentType is not null)
        {
            request.Content = new StreamContent(http.Request.Body);
            if (http.Request.ContentType is { } contentType)
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        foreach (var (name, values) in http.Request.Headers.Where(h => McpRelayRules.ForwardsRequestHeader(h.Key)))
            request.Headers.TryAddWithoutValidation(name, values.ToArray());
        if (http.Connection.RemoteIpAddress is { } address)
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", address.ToString());
        // Address of the site called by Claude: the arming links returned by the MCP tools point to it, not to the internal API.
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", http.Request.Host.Value);
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", http.Request.Scheme);

        using var response = await ApiRelay.OpenAsync(http, () => clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, http.RequestAborted));
        if (response is null)
            return;
        if (McpRelayRules.RetryAfter((int)response.StatusCode, response.Headers.RetryAfter?.Delta) is { } wait)
            Block(ip, now + wait, now);
        http.Response.StatusCode = (int)response.StatusCode;
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers).Where(h => McpRelayRules.ForwardsResponseHeader(h.Key)))
            http.Response.Headers[name] = values.ToArray();
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        await using var body = await response.Content.ReadAsStreamAsync(http.RequestAborted);
        var buffer = new byte[8192];
        int read;
        // SSE stream: each chunk leaves right away (no buffering until the end of the response).
        while ((read = await body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
        }
    }

    // Application clock, the system time if none is registered.
    private static DateTimeOffset Now(HttpContext http) => (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();

    private static void Block(string ip, DateTimeOffset until, DateTimeOffset now)
    {
        if (_Blocked.Count > PurgeAbove)
        {
            foreach (var (key, end) in _Blocked)
            {
                if (end <= now)
                    _Blocked.TryRemove(key, out _);
            }
        }

        _Blocked[ip] = until;
    }
}
