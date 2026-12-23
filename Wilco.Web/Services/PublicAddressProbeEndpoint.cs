using System.Text.Json;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Challenge of the Test button of the application address: <c>/health/instance?probe=…</c>, anonymous. The API calls the configured
///     address; if it leads to this interface, the interface relays the challenge to ITS API, which says whether it issued it: same instance. Only
///     a well-formed challenge is sent to the API; the response is a boolean, nothing else.
/// </summary>
public static class PublicAddressProbeEndpoint
{
    public const string HttpClientName = "public-address-probe";

    public static void MapPublicAddressProbe(this WebApplication app) =>
        app.MapGet(PublicAddressRules.ProbePath, ProbeAsync).AllowAnonymous();

    private static async Task<IResult> ProbeAsync(HttpContext http, IHttpClientFactory clients, IConfiguration configuration)
    {
        http.Response.Headers.CacheControl = "no-store";
        var nonce = http.Request.Query[PublicAddressRules.ProbeParameter].ToString();
        if (!PublicAddressRules.IsNonce(nonce))
            return Results.Json(new { match = false });
        return Results.Json(new { match = await MatchesAsync(clients.CreateClient(HttpClientName), configuration["ApiBaseUrl"], nonce, http.RequestAborted) });
    }

    /// <summary>
    ///     True if the API of this instance recognizes the challenge. Any failure of the call (API unreachable, timeout, unreadable response)
    ///     counts as "no": the route is anonymous, it never answers with an internal error.
    /// </summary>
    internal static async Task<bool> MatchesAsync(HttpClient client, string? apiBaseUrl, string nonce, CancellationToken ct)
    {
        var api = (apiBaseUrl ?? "http://localhost:5078/api").TrimEnd('/');
        var root = api.EndsWith("/api", StringComparison.Ordinal) ? api[..^"/api".Length] : api;
        try
        {
            using var response = await client.GetAsync($"{root}{PublicAddressRules.ApiProbePath}/{nonce}", ct);
            var answer = response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<Answer>(ct) : null;
            return answer?.Match == true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    private sealed record Answer(bool Match);
}
