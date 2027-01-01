using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Entities.Settings;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Entities.Services;

namespace Wilco.Api.Services.Connexion;

/// <summary>Error response from a provider's "token" endpoint ("invalid_client", "AADSTS7000215 …").</summary>
internal sealed class OidcTokenException(string error, string? description, HttpStatusCode status) : Exception($"{error}: {description}")
{
    public string Error { get; } = error;
    public string? Description { get; } = description;
    public HttpStatusCode Status { get; } = status;
}

/// <summary>Provider unreachable or discovery address unreadable.</summary>
internal sealed class OidcUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Response of the "token" endpoint: the identity token and, if there is one, the access token.</summary>
internal sealed record OidcTokens(string? IdToken, string? AccessToken);

/// <summary>
///     Exchanges with an OpenID Connect provider, API side only (the secret never leaves it): discovery (kept in memory per issuer),
///     code exchange (PKCE), application token (test, Microsoft Graph), validation of the identity token (signature, issuer,
///     audience, date, nonce).
/// </summary>
/// <remarks>
///     https only (discovery, keys and "token" endpoint, where the secret is sent); http allowed only by the demo signal
///     (<see cref="EndpointUrlRules.AllowsPlainHttp" />, fake provider), never in another edition.
/// </remarks>
internal sealed class OidcClient(IHttpClientFactory factory, ISettingsService settings, ILogger<OidcClient> logger, EndpointUrlRules urls)
{
    public const string HttpClientName = "wilco-signin";

    /// <summary>Discovery document and keys (public, no secret sent): the only reads that follow a redirect.</summary>
    public const string DiscoveryClientName = "wilco-signin-discovery";

    /// <summary>Signatures by the provider's private key only: a shared key (HS…) published among its keys signs nothing.</summary>
    private static readonly string[] _SignatureAlgorithms =
    [
        SecurityAlgorithms.RsaSha256, SecurityAlgorithms.RsaSha384, SecurityAlgorithms.RsaSha512,
        SecurityAlgorithms.RsaSsaPssSha256, SecurityAlgorithms.RsaSsaPssSha384, SecurityAlgorithms.RsaSsaPssSha512,
        SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.EcdsaSha384, SecurityAlgorithms.EcdsaSha512
    ];

    private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _Managers = new(StringComparer.Ordinal);
    private static readonly JsonWebTokenHandler _Handler = new() { MapInboundClaims = false };

    public TimeSpan Timeout => TimeSpan.FromSeconds(settings.GetInteger(ConnexionSettings.ProviderTimeoutSeconds));

    /// <summary>Attempts of a throttled or busy Microsoft Graph read (setting, at least 1).</summary>
    public int GraphAttempts => (int)Math.Clamp(settings.GetInteger(ConnexionSettings.GraphAttempts), 1, 10);

    /// <summary>Minutes the groups read through Graph are kept in case of group overage (setting, at least 1).</summary>
    public int GraphGroupsCacheMinutes => (int)Math.Clamp(settings.GetInteger(ConnexionSettings.GraphGroupsCacheMinutes), 1, 60);

    /// <summary>Minutes the number and list of a group's members read through Graph are kept (setting, at least 1).</summary>
    public int GraphMembersCacheMinutes => (int)Math.Clamp(settings.GetInteger(ConnexionSettings.GraphMembersCacheMinutes), 1, 60);

    public async Task<OpenIdConnectConfiguration> DiscoverAsync(string authority, CancellationToken ct)
    {
        var manager = _Managers.GetOrAdd(authority, a =>
        {
            var retriever = new HttpDocumentRetriever(factory.CreateClient(DiscoveryClientName)) { RequireHttps = !urls.AllowsPlainHttp };
            return new ConfigurationManager<OpenIdConnectConfiguration>(a + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(), retriever);
        });
        using var timer = Timer(ct);
        try
        {
            return await manager.GetConfigurationAsync(timer.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            _Managers.TryRemove(authority, out _);
            logger.LogWarning("Découverte OpenID de {Authority} impossible : {Error}", authority, ex.Message);
            throw new OidcUnavailableException(ex.Message, ex);
        }
    }

    /// <summary>The return code exchanged for the tokens (confidential client, PKCE).</summary>
    public Task<OidcTokens> RedeemCodeAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string code, string redirectUri, string verifier,
        CancellationToken ct) =>
        PostTokenAsync(provider, configuration, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri, ["code_verifier"] = verifier
        }, ct);

    /// <summary>Token of the application itself (secret test, Microsoft Graph).</summary>
    public async Task<string> ClientTokenAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string scope, CancellationToken ct) =>
        (await PostTokenAsync(provider, configuration, new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["scope"] = scope }, ct)).AccessToken
        ?? throw new OidcTokenException("no_token", null, HttpStatusCode.OK);

    /// <summary>Verified identity token (signature, issuer, audience, date, nonce): its claims.</summary>
    public static async Task<IReadOnlyList<Claim>> ValidateIdTokenAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string idToken, string nonce)
    {
        var result = await _Handler.ValidateTokenAsync(idToken, new TokenValidationParameters
        {
            ValidIssuer = configuration.Issuer,
            ValidAudience = provider.ClientId,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidAlgorithms = _SignatureAlgorithms,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2)
        });
        if (!result.IsValid)
            throw new SecurityTokenValidationException(result.Exception?.Message ?? "jeton d'identité refusé", result.Exception);
        var claims = ((JsonWebToken)result.SecurityToken).Claims.ToList();
        if (claims.FirstOrDefault(c => c.Type == "nonce")?.Value != nonce)
            throw new SecurityTokenValidationException("nonce différent");
        return claims;
    }

    /// <summary>Identity token verified like <see cref="ValidateIdTokenAsync" />, with a re-read of the provider's keys if its key is unknown.</summary>
    public async Task<IReadOnlyList<Claim>> ValidateWithRefreshAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, string idToken, string nonce,
        CancellationToken ct)
    {
        try
        {
            return await ValidateIdTokenAsync(provider, configuration, idToken, nonce);
        }
        catch (SecurityTokenValidationException ex) when (ex.InnerException is SecurityTokenSignatureKeyNotFoundException)
        {
            // Signing keys renewed at the provider: the kept configuration is forgotten, re-read, and the token revalidated once.
            logger.LogInformation("Clé de signature inconnue pour {Authority} : configuration OpenID relue", provider.Authority);
            _Managers.TryRemove(provider.Authority, out _);
            return await ValidateIdTokenAsync(provider, await DiscoverAsync(provider.Authority, ct), idToken, nonce);
        }
    }

    /// <summary>
    ///     Claims of an access token received directly from the provider (TLS): read without verifying the signature (OpenID Connect Core
    ///     3.1.3.7), only to find there the groups missing from the identity token.
    /// </summary>
    public static IReadOnlyList<Claim> ReadUnverified(string? token)
    {
        if (string.IsNullOrEmpty(token) || !_Handler.CanReadToken(token))
            return [];
        try
        {
            return _Handler.ReadJsonWebToken(token).Claims.ToList();
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    /// <summary>"userinfo" endpoint (groups that neither the identity token nor the access token carry).</summary>
    public async Task<IReadOnlyList<Claim>> UserInfoAsync(OpenIdConnectConfiguration configuration, string? accessToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(configuration.UserInfoEndpoint) || string.IsNullOrEmpty(accessToken))
            return [];
        using var timer = Timer(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, configuration.UserInfoEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, timer.Token);
            if (!response.IsSuccessStatusCode)
                return [];
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timer.Token));
            return Flatten(document.RootElement).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Point userinfo illisible : {Error}", ex.Message);
            return [];
        }
    }

    private async Task<OidcTokens> PostTokenAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, Dictionary<string, string> form, CancellationToken ct)
    {
        // client_secret_post if the provider accepts it (Entra ID, Keycloak, Google, Authentik), otherwise client_secret_basic.
        var basic = configuration.TokenEndpointAuthMethodsSupported.Count > 0 && !configuration.TokenEndpointAuthMethodsSupported.Contains("client_secret_post");
        if (!urls.AllowsPlainHttp && !(Uri.TryCreate(configuration.TokenEndpoint, UriKind.Absolute, out var endpoint) && endpoint.Scheme == Uri.UriSchemeHttps))
            throw new OidcUnavailableException(Entities.Resources.Messages.Connexion_TokenEndpointNotHttps);
        using var request = new HttpRequestMessage(HttpMethod.Post, configuration.TokenEndpoint);
        if (basic)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(provider.ClientId)}:{Uri.EscapeDataString(provider.Secret)}")));
        else
        {
            form["client_id"] = provider.ClientId;
            form["client_secret"] = provider.Secret;
        }

        request.Content = new FormUrlEncodedContent(form);
        using var timer = Timer(ct);
        HttpResponseMessage response;
        try
        {
            response = await factory.CreateClient(HttpClientName).SendAsync(request, timer.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new OidcUnavailableException(ex.Message, ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(timer.Token);
            JsonElement root;
            try
            {
                using var document = JsonDocument.Parse(body);
                root = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new OidcTokenException("invalid_response", $"HTTP {(int)response.StatusCode}", response.StatusCode);
            }

            if (!response.IsSuccessStatusCode || root.TryGetProperty("error", out _))
                throw new OidcTokenException(JsonRead.Str(root, "error") ?? "error", JsonRead.Str(root, "error_description"), response.StatusCode);
            return new OidcTokens(JsonRead.Str(root, "id_token"), JsonRead.Str(root, "access_token"));
        }
    }

    private CancellationTokenSource Timer(CancellationToken ct)
    {
        var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(Timeout);
        return timer;
    }

    private static IEnumerable<Claim> Flatten(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            yield break;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in property.Value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String))
                    yield return new Claim(property.Name, item.GetString()!);
            }
            else if (property.Value.ValueKind == JsonValueKind.String)
                yield return new Claim(property.Name, property.Value.GetString()!);
        }
    }
}
