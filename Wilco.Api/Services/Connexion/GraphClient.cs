using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services.Connexion;

internal sealed record GraphGroup(string Id, string Name);

/// <summary>Member of an Entra ID group: object identifier, user name (UPN) and whether the account is active.</summary>
internal sealed record GraphMember(string Id, string UserPrincipalName, bool Enabled);

/// <summary>
///     Page-by-page reading of Graph (pure core, tested): follows <c>@odata.nextLink</c> to the end. The next link is only followed if it stays
///     on Graph (https, same host): the application token is never sent elsewhere.
/// </summary>
internal static class GraphPaging
{
    public const int MaxPages = 500;

    public static async Task<List<JsonElement>> ReadAllAsync(string firstUrl, Func<string, Task<JsonDocument>> page, string allowedPrefix)
    {
        var items = new List<JsonElement>();
        string? next = firstUrl;
        for (var count = 0; next is not null; count++)
        {
            if (count >= MaxPages)
                throw new OidcUnavailableException($"Microsoft Graph : plus de {MaxPages} pages, lecture arrêtée");
            if (!next.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase))
                throw new OidcUnavailableException("Microsoft Graph : lien de page suivante hors de Graph, refusé");
            using var document = await page(next);
            // The elements outlive the closing of the document: copied (Clone) before.
            items.AddRange(document.RootElement.GetProperty("value").EnumerateArray().Select(e => e.Clone()));
            next = document.RootElement.TryGetProperty("@odata.nextLink", out var link) && link.ValueKind == JsonValueKind.String ? link.GetString() : null;
        }

        return items;
    }
}

/// <summary>
///     Retry of a throttled Graph read (pure core, tested): 429 or 503 only, at most <c>maxAttempts</c> attempts (setting
///     <see cref="ConnexionSettings.GraphAttempts" />), after the delay requested by <c>Retry-After</c> (seconds or date; without it, 2 s then
///     4 s…), never longer than a request timeout.
/// </summary>
internal static class GraphRetry
{
    public static TimeSpan? Wait(HttpStatusCode status, RetryConditionHeaderValue? retryAfter, int attempt, int maxAttempts, DateTimeOffset now,
        TimeSpan ceiling)
    {
        if (status is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) || attempt >= maxAttempts)
            return null;
        var asked = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - now : TimeSpan.FromSeconds(2 * attempt));
        return asked > ceiling ? null : asked < TimeSpan.Zero ? TimeSpan.Zero : asked;
    }
}

internal sealed record GraphUser(string Id, string DisplayName, string? Mail, string UserPrincipalName);

/// <summary>Short-lived cache of a Graph read by key (count or list of a group's members); expired entries are purged on write.</summary>
internal sealed class GraphTimedCache<T>(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, (T Value, DateTimeOffset Until)> _Entries = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(string key, out T value)
    {
        if (_Entries.TryGetValue(key, out var entry) && entry.Until > time.GetUtcNow())
        {
            value = entry.Value;
            return true;
        }

        value = default!;
        return false;
    }

    public void Set(string key, T value, TimeSpan ttl)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _Entries.Where(e => e.Value.Until <= now).Select(e => e.Key))
            _Entries.TryRemove(expired, out _);
        _Entries[key] = (value, now + ttl);
    }
}

/// <summary>Microsoft Graph refused the read: permission (User.Read.All, GroupMember.Read.All) not granted.</summary>
internal sealed class GraphPermissionException(string message) : Exception(message);

/// <summary>
///     Microsoft Graph with the Entra ID application token (application permissions requested by the assistant): read a person and
///     their groups before their first sign-in ("Test an account"), search for a group by name ("Link a group").
/// </summary>
internal sealed class GraphClient(OidcClient oidc, IHttpClientFactory factory, TimeProvider time) : IEntraTransport, IEntraGroupMembers
{
    private readonly GraphGroupsCache _GroupsCache = new(time);
    private readonly GraphTimedCache<int> _CountCache = new(time);
    private readonly GraphTimedCache<IReadOnlyList<GraphUser>> _PeopleCache = new(time);

    private const string Base = "https://graph.microsoft.com/v1.0";
    private const string Scope = "https://graph.microsoft.com/.default";

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _Tokens = new(StringComparer.Ordinal);

    /// <summary>Reading people granted: true, refused (403): false.</summary>
    public async Task<bool> CanReadUsersAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, CancellationToken ct)
    {
        try
        {
            await GetAsync(provider, configuration, "/users?$top=1&$select=id", ct);
            return true;
        }
        catch (GraphPermissionException)
        {
            return false;
        }
    }

    /// <summary>Number of groups in the tenant (null if reading groups is not granted).</summary>
    public async Task<int?> GroupCountAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, CancellationToken ct)
    {
        try
        {
            using var document = await GetAsync(provider, configuration, "/groups?$top=1&$count=true&$select=id", ct, eventual: true);
            return document.RootElement.TryGetProperty("@odata.count", out var count) && count.TryGetInt32(out var value) ? value : null;
        }
        catch (GraphPermissionException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<GraphGroup>> SearchGroupsAsync(OidcProvider provider, string text, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var filter = Uri.EscapeDataString($"startswith(displayName,'{text.Trim().Replace("'", "''", StringComparison.Ordinal)}')");
        using var document = await GetAsync(provider, configuration, $"/groups?$filter={filter}&$select=id,displayName&$top=20", ct);
        return Groups(document);
    }

    /// <summary>Person by their address (UPN or mail), or null if they do not exist.</summary>
    public async Task<GraphUser?> FindUserAsync(OidcProvider provider, string login, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var value = login.Trim().Replace("'", "''", StringComparison.Ordinal);
        var filter = Uri.EscapeDataString($"userPrincipalName eq '{value}' or mail eq '{value}'");
        using var document = await GetAsync(provider, configuration, $"/users?$filter={filter}&$select=id,displayName,mail,userPrincipalName&$top=2", ct);
        var users = document.RootElement.GetProperty("value").EnumerateArray().ToList();
        if (users.Count != 1)
            return null;
        var user = users[0];
        return new GraphUser(JsonRead.Str(user, "id") ?? "", JsonRead.Str(user, "displayName") ?? login, JsonRead.Str(user, "mail"), JsonRead.Str(user, "userPrincipalName") ?? login);
    }

    /// <summary>
    ///     Person still there for the presence re-read: by their object identifier if known (404 = gone), otherwise by their address
    ///     (none = gone, two or more = unknown); a disabled account is gone. Null: unknown.
    /// </summary>
    public async Task<bool?> UserPresentAsync(OidcProvider provider, string? objectId, string login, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        if (Guid.TryParse(objectId, out var id))
        {
            using var user = await SendAsync(provider, configuration, $"/users/{id:D}?$select=id,accountEnabled", ct, missingIsNull: true);
            return user is not null && Enabled(user.RootElement);
        }

        var value = login.Trim().Replace("'", "''", StringComparison.Ordinal);
        var filter = Uri.EscapeDataString($"userPrincipalName eq '{value}' or mail eq '{value}'");
        using var document = await GetAsync(provider, configuration, $"/users?$filter={filter}&$select=id,accountEnabled&$top=2", ct);
        var users = document.RootElement.GetProperty("value").EnumerateArray().ToList();
        return users.Count switch { 0 => false, 1 => Enabled(users[0]), _ => null };
    }

    private static bool Enabled(JsonElement user) =>
        !(user.TryGetProperty("accountEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.False);

    /// <summary>The person's groups, nested ones included, all pages (999 per page).</summary>
    public async Task<IReadOnlyList<GraphGroup>> UserGroupsAsync(OidcProvider provider, string userId, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var first = $"{Base}/users/{Uri.EscapeDataString(userId)}/transitiveMemberOf/microsoft.graph.group?$select=id,displayName&$top=999";
        var items = await GraphPaging.ReadAllAsync(first, async url => await GetAsync(provider, configuration, url, ct), Base + "/");
        return items
            .Select(g => new GraphGroup(JsonRead.Str(g, "id") ?? "", JsonRead.Str(g, "displayName") ?? JsonRead.Str(g, "id") ?? ""))
            .Where(g => g.Id.Length > 0).DistinctBy(g => g.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    ///     The person's groups kept in memory (setting <see cref="ConnexionSettings.GraphGroupsCacheMinutes" />): for the token's group
    ///     overage, where the read is long. A failure propagates and is not kept.
    /// </summary>
    public async Task<IReadOnlyList<GraphGroup>> UserGroupsCachedAsync(OidcProvider provider, string userId, CancellationToken ct)
    {
        if (_GroupsCache.TryGet(provider.Id, userId, out var cached))
            return cached;
        var groups = await UserGroupsAsync(provider, userId, ct);
        _GroupsCache.Set(provider.Id, userId, groups, TimeSpan.FromMinutes(oidc.GraphGroupsCacheMinutes));
        return groups;
    }

    /// <summary>Members of the group, people only, nested groups included, all pages (999 per page); id, UPN and active account.</summary>
    public async Task<IReadOnlyList<GraphMember>> GroupMembersAsync(OidcProvider provider, string groupId, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var first = $"{Base}/groups/{Uri.EscapeDataString(groupId)}/transitiveMembers/microsoft.graph.user?$select=id,userPrincipalName,accountEnabled&$top=999";
        var items = await GraphPaging.ReadAllAsync(first, async url => await GetAsync(provider, configuration, url, ct), Base + "/");
        return items
            .Select(u => new GraphMember(JsonRead.Str(u, "id") ?? "", JsonRead.Str(u, "userPrincipalName") ?? "",
                !u.TryGetProperty("accountEnabled", out var enabled) || enabled.ValueKind != JsonValueKind.False))
            .Where(m => m.Id.Length > 0 && m.UserPrincipalName.Length > 0).DistinctBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    ///     Number of people in the group, nested groups included (same rule as sign-in: the token's groups and
    ///     <c>transitiveMemberOf</c> are transitive); kept <see cref="ConnexionSettings.GraphMembersCacheMinutes" />. A failure propagates and is
    ///     not kept.
    /// </summary>
    public async Task<int> GroupMemberCountAsync(OidcProvider provider, string groupId, CancellationToken ct)
    {
        if (_CountCache.TryGet(provider.Id + "|" + groupId, out var cached))
            return cached;
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        using var document = await GetAsync(provider, configuration, $"/groups/{Uri.EscapeDataString(groupId)}/transitiveMembers/microsoft.graph.user/$count", ct,
            eventual: true);
        var count = document.RootElement.ValueKind == JsonValueKind.Number && document.RootElement.TryGetInt32(out var value)
            ? value
            : throw new OidcUnavailableException("Microsoft Graph: $count");
        _CountCache.Set(provider.Id + "|" + groupId, count, TimeSpan.FromMinutes(oidc.GraphMembersCacheMinutes));
        return count;
    }

    /// <summary>
    ///     People in the group, nested groups included, all pages (<c>@odata.nextLink</c>, 999 per page): name, mail and UPN; kept
    ///     <see cref="ConnexionSettings.GraphMembersCacheMinutes" /> (<paramref name="fresh" />: read again whatever is kept). A failure propagates and is not kept.
    /// </summary>
    public async Task<IReadOnlyList<GraphUser>> GroupPeopleAsync(OidcProvider provider, string groupId, CancellationToken ct, bool fresh = false)
    {
        if (!fresh && _PeopleCache.TryGet(provider.Id + "|" + groupId, out var cached))
            return cached;
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var first = $"{Base}/groups/{Uri.EscapeDataString(groupId)}/transitiveMembers/microsoft.graph.user?$select=id,displayName,mail,userPrincipalName&$top=999";
        var items = await GraphPaging.ReadAllAsync(first, async url => await GetAsync(provider, configuration, url, ct), Base + "/");
        var people = items
            .Select(u => new GraphUser(JsonRead.Str(u, "id") ?? "", JsonRead.Str(u, "displayName") ?? JsonRead.Str(u, "userPrincipalName") ?? "",
                JsonRead.Str(u, "mail"), JsonRead.Str(u, "userPrincipalName") ?? ""))
            .Where(u => u.Id.Length > 0).DistinctBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToList();
        _PeopleCache.Set(provider.Id + "|" + groupId, people, TimeSpan.FromMinutes(oidc.GraphMembersCacheMinutes));
        _CountCache.Set(provider.Id + "|" + groupId, people.Count, TimeSpan.FromMinutes(oidc.GraphMembersCacheMinutes));
        return people;
    }

    /// <summary>"Connect to Entra ID": Graph call with the operator's token (held in the caller's memory, never kept here).</summary>
    public async Task<EntraReponse> SendAsync(HttpMethod method, string url, string? bearer, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null || method == HttpMethod.Post)
            request.Content = new StringContent(body?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json");
        using var response = await factory.CreateClient(OidcClient.HttpClientName).SendAsync(request, ct);
        return new EntraReponse(response.StatusCode, await ReadNodeAsync(response, ct));
    }

    /// <summary>
    ///     Graph write with the application token (Teams notification to a person): the response code, never its body. A refusal
    ///     (401, 403) makes the token be forgotten: the next one requests a new one, with the permission granted since.
    /// </summary>
    public async Task<HttpStatusCode> PostAsync(OidcProvider provider, string path, JsonObject body, CancellationToken ct)
    {
        var configuration = await oidc.DiscoverAsync(provider.Authority, ct);
        var token = await TokenAsync(provider, configuration, ct);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(oidc.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, Base + path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await SendTimedAsync(request, timer.Token, ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            _Tokens.TryRemove(TokenKey(provider), out _);
        return response.StatusCode;
    }

    /// <summary>"Connect to Entra ID": device code and token (form to login.microsoftonline.com).</summary>
    public async Task<EntraReponse> PostFormAsync(string url, IReadOnlyList<KeyValuePair<string, string>> fields, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(fields);
        using var response = await factory.CreateClient(OidcClient.HttpClientName).PostAsync(url, content, ct);
        return new EntraReponse(response.StatusCode, await ReadNodeAsync(response, ct));
    }

    /// <summary>Probe of the redirect address ("Test"): authorization page read without a token; nothing from it is logged.</summary>
    public async Task<EntraPage> PageAsync(string url, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(oidc.Timeout);
        try
        {
            using var response = await factory.CreateClient(OidcClient.HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timer.Token);
            var text = await response.Content.ReadAsStringAsync(timer.Token);
            return new EntraPage(response.StatusCode, response.Headers.Location?.ToString(), text.Length > 65536 ? text[..65536] : text);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OidcUnavailableException("Entra ID : délai dépassé", ex);
        }
    }

    /// <summary>Sending a Graph read: once its timeout ("Provider timeout") is exceeded, Graph is reported unavailable, never a canceled request.</summary>
    private async Task<HttpResponseMessage> SendTimedAsync(HttpRequestMessage request, CancellationToken timed, CancellationToken ct)
    {
        try
        {
            return await factory.CreateClient(OidcClient.HttpClientName).SendAsync(request, timed);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OidcUnavailableException("Microsoft Graph : délai dépassé", ex);
        }
    }

    /// <summary>Body of a Graph response read within the same timeout: fast headers then a body that drags, Graph is reported unavailable.</summary>
    private static async Task<string> ReadTimedAsync(HttpResponseMessage response, CancellationToken timed, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(timed);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OidcUnavailableException("Microsoft Graph : délai dépassé", ex);
        }
    }

    private static async Task<JsonNode?> ReadNodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<JsonDocument> GetAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string path, CancellationToken ct, bool eventual = false) =>
        (await SendAsync(provider, configuration, path, ct, eventual))!;

    /// <summary>Graph read; <paramref name="missingIsNull" />: a 404 returns null instead of an error.</summary>
    private async Task<JsonDocument?> SendAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string path, CancellationToken ct,
        bool eventual = false, bool missingIsNull = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await TokenAsync(provider, configuration, ct);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(oidc.Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, path.StartsWith(Base + "/", StringComparison.OrdinalIgnoreCase) ? path : Base + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (eventual)
                request.Headers.Add("ConsistencyLevel", "eventual");
            using var response = await SendTimedAsync(request, timer.Token, ct);
            // Graph is throttling (429) or busy (503): wait as long as it asks (Retry-After), a few times, rather than giving up the pass (no. 61).
            if (GraphRetry.Wait(response.StatusCode, response.Headers.RetryAfter, attempt, oidc.GraphAttempts, time.GetUtcNow(),
                    oidc.Timeout) is { } wait)
            {
                await Task.Delay(wait, time, ct);
                continue;
            }

            var body = await ReadTimedAsync(response, timer.Token, ct);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                // Token refused (consent given or secret changed since): forgotten, the next one requests a new one instead of 45 min of refusals.
                _Tokens.TryRemove(TokenKey(provider), out _);
                throw new GraphPermissionException(body.Length > 300 ? body[..300] : body);
            }

            if (missingIsNull && response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new OidcUnavailableException($"Microsoft Graph : HTTP {(int)response.StatusCode}");
            return JsonDocument.Parse(body);
        }
    }

    private async Task<string> TokenAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, CancellationToken ct)
    {
        var key = TokenKey(provider);
        if (_Tokens.TryGetValue(key, out var cached) && cached.Until > time.GetUtcNow())
            return cached.Token;
        var token = await oidc.ClientTokenAsync(provider, configuration, Scope, ct);
        // An application token lasts one hour: kept 45 minutes.
        _Tokens[key] = (token, time.GetUtcNow().AddMinutes(45));
        return token;
    }

    private static string TokenKey(OidcProvider provider) => provider.Id + "|" + provider.ClientId;

    private static List<GraphGroup> Groups(JsonDocument document) =>
        document.RootElement.GetProperty("value").EnumerateArray()
            .Select(g => new GraphGroup(JsonRead.Str(g, "id") ?? "", JsonRead.Str(g, "displayName") ?? JsonRead.Str(g, "id") ?? ""))
            .Where(g => g.Id.Length > 0).ToList();
}
