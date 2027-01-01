using System.Net.Http.Headers;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Services.Auth;

/// <summary>Short tokens signed with the shared key (Local mode): API call on behalf of a person, or of the interface itself.</summary>
internal static class LocalApiTokens
{
    private static readonly JsonWebTokenHandler _Handler = new();

    /// <summary>
    ///     <paramref name="source" />: OpenID provider or directory the person comes from (null for a local account); the API then reads their
    ///     rights from the database only, never the roles of the token.
    /// </summary>
    public static string Create(byte[] key, string subject, string name, IEnumerable<string> roles, DateTime nowUtc, string? source = null) =>
        _Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = Claims(subject, name, roles, source),
            NotBefore = nowUtc,
            IssuedAt = nowUtc,
            Expires = nowUtc + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256)
        });

    /// <summary>Technical token of the interface ("service:web", WilcoWeb role) for its calls to the API outside a person's session.</summary>
    public static string ForWeb(byte[] key, TimeProvider time) => Create(key, LocalAuth.WebSubject, "web", [UserRoles.WilcoWeb], time.GetUtcNow().UtcDateTime);

    private static Dictionary<string, object> Claims(string subject, string name, IEnumerable<string> roles, string? source)
    {
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles.ToArray() };
        if (!string.IsNullOrEmpty(source))
            claims[SignInRules.SourceClaim] = source;
        return claims;
    }
}

/// <summary>
///     Calls of the interface under its technical token (sign-in, directory, SSO): the person's IP is passed to the API, which derives
///     their rate limit partition from it (an address hammering sign-in only blocks itself).
/// </summary>
internal sealed class ClientIpForwardingHandler(IHttpContextAccessor httpContextAccessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var clientIp = httpContextAccessor.HttpContext?.Connection.RemoteIpAddress?.ToString();
        if (!string.IsNullOrEmpty(clientIp) && !request.Headers.Contains("X-Forwarded-For"))
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
///     Local accounts managed on the Permissions page: the interface checks the password with the API (technical token
///     <see cref="UserRoles.WilcoWeb" />), then reads the person's rights to derive their page roles.
/// </summary>
internal sealed class LocalAccountClient(IHttpClientFactory factory, IOptions<UiAuthenticationOptions> options, IConfiguration config,
    TimeProvider time, ILogger<LocalAccountClient> logger)
{
    public const string HttpClientName = "wilco-accounts";
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    private string BaseUrl => ApiBase.Of(config);

    private byte[]? _Key;

    // Decoded once, no longer on every call.
    private byte[] Key => _Key ??= LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey)!;

    /// <summary>
    ///     Account recognized (with the account), refused (wrong password, disabled account), or API unavailable (unreachable, 429, 5xx): this
    ///     last case does not count as a failed sign-in.
    /// </summary>
    public async Task<(LocalLoginCheck Check, LocalLoginResult? Account)> VerifyAsync(string login, string password, CancellationToken ct)
    {
        var token = LocalApiTokens.ForWeb(Key, time);
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/local/verify")
        {
            Content = JsonContent.Create(new LocalLoginRequest { Login = login, Password = password })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            var check = LocalLoginRules.Check((int)response.StatusCode);
            if (check == LocalLoginCheck.Unavailable)
                logger.LogWarning("Vérification d'un compte local refusée par l'API : {Status}", (int)response.StatusCode);
            if (check != LocalLoginCheck.Accepted)
                return (check, null);

            var account = (await response.Content.ReadFromJsonAsync<ApiResponse<LocalLoginResult>>(_Json, ct))?.Data;
            return account is null ? (LocalLoginCheck.Unavailable, null) : (LocalLoginCheck.Accepted, account);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "API injoignable ou réponse illisible pour vérifier un compte local");
            return (LocalLoginRules.Check(null), null);
        }
    }

    /// <summary>
    ///     Sign-in attempt recorded in the API log (successful, refused, blocked, with the IP); an unreachable API does not block
    ///     the sign-in (noted in the interface log).
    /// </summary>
    public async Task RecordAsync(string login, string? ip, LocalLoginOutcome outcome, CancellationToken ct)
    {
        var token = LocalApiTokens.ForWeb(Key, time);
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/local/events")
        {
            Content = JsonContent.Create(new LocalLoginEvent { Login = login, Ip = ip, Outcome = outcome })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Connexion de {User} non tracée dans le journal : {Status}", login, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Connexion de {User} non tracée dans le journal : API injoignable", login);
        }
    }

    /// <summary>
    ///     Sign-out kept by the API, for the restarts of the interface; an unreachable API does not block the sign-out, which then only
    ///     holds until the next restart (noted in the interface log).
    /// </summary>
    public async Task SignOutAsync(string subject, long atMilliseconds, CancellationToken ct)
    {
        var token = LocalApiTokens.ForWeb(Key, time);
        using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/auth/local/sign-out")
        {
            Content = JsonContent.Create(new SignOutEvent { Subject = subject, AtMilliseconds = atMilliseconds })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Déconnexion de {Subject} non enregistrée par l'API : {Status}", subject, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "Déconnexion de {Subject} non enregistrée : API injoignable", subject);
        }
    }

    /// <summary>Effective rights of a person, or null if the API does not answer.</summary>
    public async Task<EffectiveAccessDto?> AccessAsync(string subject, string name, CancellationToken ct, string? source = null)
    {
        var token = LocalApiTokens.Create(Key, subject, name, [], time.GetUtcNow().UtcDateTime, source);
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/me/access");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<ApiResponse<EffectiveAccessDto>>(_Json, ct))?.Data : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // Slow API (client timeout exceeded) or unreadable answer: the session stays, nothing surfaces as a 500 at cookie validation.
            logger.LogWarning(ex, "API injoignable pour relire les droits de {Subject}", subject);
            return null;
        }
    }

    /// <summary>Provider buttons and directory domain, for the sign-in page; empty if the API does not answer.</summary>
    public async Task<SignInOptionsDto> SignInOptionsAsync(CancellationToken ct)
    {
        var (status, data) = await ServiceCallAsync<SignInOptionsDto>(HttpMethod.Get, "/auth/options", null, ct);
        return status == 200 && data is not null ? data : new SignInOptionsDto();
    }

    /// <summary>Provider address to send the browser to, or null (unknown or unreachable provider).</summary>
    public async Task<SsoStartDto?> StartSsoAsync(string providerId, string redirectUri, CancellationToken ct, bool restarted = false) =>
        (await ServiceCallAsync<SsoStartDto>(HttpMethod.Post, "/auth/sso/start",
            new SsoStartRequest { ProviderId = providerId, RedirectUri = redirectUri, Restarted = restarted }, ct)).Data;

    /// <summary>Return from the provider: person recognized, refusal, or API (or provider) unavailable.</summary>
    public async Task<(LocalLoginCheck Check, ExternalSignInDto? Person)> CompleteSsoAsync(string state, string code, string? ip, CancellationToken ct)
    {
        var (status, data) = await ServiceCallAsync<ExternalSignInDto>(HttpMethod.Post, "/auth/sso/complete?ip=" + Uri.EscapeDataString(ip ?? ""),
            new SsoCompleteRequest { State = state, Code = code }, ct);
        var check = LocalLoginRules.Check(status);
        return check == LocalLoginCheck.Accepted && data is not null ? (check, data) : (check == LocalLoginCheck.Accepted ? LocalLoginCheck.Unavailable : check, null);
    }

    /// <summary>Directory account: person recognized, refusal (password), or directory unavailable.</summary>
    public async Task<(LocalLoginCheck Check, ExternalSignInDto? Person)> DirectoryLoginAsync(string login, string password, CancellationToken ct)
    {
        var (status, data) = await ServiceCallAsync<ExternalSignInDto>(HttpMethod.Post, "/auth/directory/login",
            new DirectoryLoginRequest { Login = login, Password = password }, ct);
        var check = LocalLoginRules.Check(status);
        return check == LocalLoginCheck.Accepted && data is not null ? (check, data) : (check == LocalLoginCheck.Accepted ? LocalLoginCheck.Unavailable : check, null);
    }

    /// <summary>
    ///     Public settings read on behalf of the interface (technical token), without a signed-in person: maximum session duration,
    ///     sign-in brute-force protection; null if the API does not answer.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> ServicePublicSettingsAsync(CancellationToken ct)
    {
        var (status, data) = await ServiceCallAsync<Dictionary<string, string>>(HttpMethod.Get, "/settings/public", null, ct);
        return status == 200 ? data : null;
    }

    /// <summary>Call on behalf of the interface (technical token): HTTP code (null if the API is unreachable) and data.</summary>
    private async Task<(int? Status, T? Data)> ServiceCallAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct) where T : class
    {
        var token = LocalApiTokens.ForWeb(Key, time);
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode != 401)
                    logger.LogWarning("Connexion : {Path} refusé par l'API ({Status})", path, (int)response.StatusCode);
                return ((int)response.StatusCode, default);
            }

            return ((int)response.StatusCode, (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(_Json, ct))?.Data);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "API injoignable pour la connexion ({Path})", path);
            return (null, default);
        }
    }

    /// <summary>Public settings, read on behalf of the person (recheck delay of open pages), or null if the API does not answer.</summary>
    public async Task<IReadOnlyDictionary<string, string>?> PublicSettingsAsync(string subject, string name, CancellationToken ct)
    {
        var token = LocalApiTokens.Create(Key, subject, name, [], time.GetUtcNow().UtcDateTime);
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/settings/public");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync<ApiResponse<Dictionary<string, string>>>(_Json, ct))?.Data : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning(ex, "API injoignable pour lire les paramètres publics");
            return null;
        }
    }
}
