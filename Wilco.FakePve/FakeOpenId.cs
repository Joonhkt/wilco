using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Wilco.FakePve;

/// <summary>Fake OpenID provider (FAKEPVE_OIDC_* variables): expected client, addresses, signing key.</summary>
public sealed record FakeOpenIdOptions
{
    public string ClientId { get; init; } = "wilco";
    public string Secret { get; init; } = "demo-sso-secret";

    /// <summary>Issuer ("https://sso.example.com:8443/oidc"); empty: the request address followed by "/oidc".</summary>
    public string? Issuer { get; init; }

    /// <summary>Address of the provider for the browser (account choice page); empty: the issuer.</summary>
    public string? BrowserUrl { get; init; }

    /// <summary>RSA key (PEM) that signs the tokens; empty: a key drawn at startup.</summary>
    public string? SigningKeyFile { get; init; }

    /// <summary>
    ///     Registered redirect addresses (compared identically, like a real provider); empty: any http(s) address is accepted
    ///     (the public address of wilco is not known to the demo's fake provider).
    /// </summary>
    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    public static FakeOpenIdOptions FromEnvironment() => new()
    {
        RedirectUris = (Env("FAKEPVE_OIDC_REDIRECT_URIS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        ClientId = Env("FAKEPVE_OIDC_CLIENT_ID") ?? "wilco",
        Secret = Env("FAKEPVE_OIDC_SECRET") ?? "demo-sso-secret",
        Issuer = Env("FAKEPVE_OIDC_ISSUER")?.TrimEnd('/'),
        BrowserUrl = Env("FAKEPVE_OIDC_BROWSER_URL")?.TrimEnd('/'),
        SigningKeyFile = Env("FAKEPVE_OIDC_SIGNING_KEY")
    };

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

/// <summary>
///     Demonstration person, the same in the fake OpenID provider and in the fake directory (<c>FakeLdap/annuaire.ldif</c>):
///     identifier, name, address, object identifier (sub and entryUUID) and groups.
/// </summary>
public sealed record FakeDirectoryPerson(string Login, string Name, string Email, string Id, IReadOnlyList<string> Groups)
{
    /// <summary>
    ///     Hugo (DevOps: Infra admin), Léa (Opérateurs Proxmox: Infra read-only, already came through the directory), Inès (Support, not linked:
    ///     waiting for rights) and Nina (Prestataires: Blocked, which wins over DevOps).
    /// </summary>
    public static IReadOnlyList<FakeDirectoryPerson> All { get; } =
    [
        new("hugo.blanc", "Hugo Blanc", "hugo.blanc@example.com", "6f1d2c3b-0000-4000-9000-000000000011", ["DevOps", "Tous les salariés"]),
        new("lroux", "Léa Roux", "lea.roux@example.com", "6f1d2c3b-0000-4000-9000-00000000000b", ["Opérateurs Proxmox", "Tous les salariés"]),
        new("ines.moreau", "Inès Moreau", "ines.moreau@example.com", "6f1d2c3b-0000-4000-9000-000000000012", ["Support", "Tous les salariés"]),
        new("nina.faure", "Nina Faure", "nina.faure@example.com", "6f1d2c3b-0000-4000-9000-000000000013", ["Prestataires", "DevOps"])
    ];
}

/// <summary>
///     Fake OpenID Connect provider (<c>/oidc</c>) in the real format: discovery, choice page of a demonstration account (no
///     password), single-use authorization code with PKCE (S256), RS256-signed tokens with the "groups" claim, public keys
///     (JWKS), userinfo, application token (client_credentials). Confidential client: secret in client_secret_post or client_secret_basic.
/// </summary>
public sealed class FakeOpenId
{
    private static readonly TimeSpan _CodeLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _RequestLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _TokenLifetime = TimeSpan.FromHours(1);

    private readonly FakeOpenIdOptions _Options;
    private readonly RSA _Key;
    private readonly string _KeyId;
    private readonly ConcurrentDictionary<string, AuthorizeRequest> _Requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IssuedCode> _Codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (FakeDirectoryPerson? Person, DateTimeOffset Expires)> _AccessTokens = new(StringComparer.Ordinal);

    public FakeOpenId(FakeOpenIdOptions options)
    {
        _Options = options;
        _Key = RSA.Create(2048);
        if (options.SigningKeyFile is { } file && File.Exists(file))
            _Key.ImportFromPem(File.ReadAllText(file));
        _KeyId = Base64Url(SHA256.HashData(_Key.ExportParameters(false).Modulus!))[..16];
    }

    private sealed record AuthorizeRequest(string ClientId, string RedirectUri, string? State, string? Nonce, string Challenge, string Scope, DateTimeOffset Expires);

    private sealed record IssuedCode(AuthorizeRequest Request, FakeDirectoryPerson Person, DateTimeOffset Expires);

    public static void Map(RouteGroupBuilder oidc, FakeOpenId provider)
    {
        oidc.MapGet("/.well-known/openid-configuration", (HttpContext context) => Results.Json(provider.Discovery(context.Request), FakeJson.Options));
        oidc.MapGet("/jwks", () => Results.Json(provider.Jwks(), FakeJson.Options));
        oidc.MapGet("/authorize", (HttpContext context) => provider.Authorize(context.Request));
        oidc.MapPost("/authorize", async Task<IResult> (HttpContext context) => provider.Choose(await context.Request.ReadFormAsync()));
        oidc.MapPost("/token", async Task<IResult> (HttpContext context) => provider.Token(context.Request, await context.Request.ReadFormAsync()));
        oidc.MapGet("/userinfo", (HttpContext context) => provider.UserInfo(context.Request));
    }

    // ------------------------------------------------------------------------------------------- API endpoints

    private JsonObject Discovery(HttpRequest request)
    {
        var issuer = Issuer(request);
        return new JsonObject
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = (_Options.BrowserUrl ?? issuer) + "/authorize",
            ["token_endpoint"] = issuer + "/token",
            ["userinfo_endpoint"] = issuer + "/userinfo",
            ["jwks_uri"] = issuer + "/jwks",
            ["response_types_supported"] = new JsonArray("code"),
            ["response_modes_supported"] = new JsonArray("query"),
            ["grant_types_supported"] = new JsonArray("authorization_code", "client_credentials"),
            ["subject_types_supported"] = new JsonArray("public"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["scopes_supported"] = new JsonArray("openid", "profile", "email", "groups"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "client_secret_basic"),
            ["code_challenge_methods_supported"] = new JsonArray("S256"),
            ["claims_supported"] = new JsonArray("sub", "name", "preferred_username", "email", "email_verified", "groups")
        };
    }

    private JsonObject Jwks()
    {
        var key = _Key.ExportParameters(false);
        return new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject
            {
                ["kty"] = "RSA", ["use"] = "sig", ["alg"] = "RS256", ["kid"] = _KeyId, ["n"] = Base64Url(key.Modulus!), ["e"] = Base64Url(key.Exponent!)
            })
        };
    }

    /// <summary>Request from wilco: verified like a real provider (client, redirect, PKCE), then account choice page.</summary>
    private IResult Authorize(HttpRequest request)
    {
        string? Query(string name) => request.Query[name].FirstOrDefault() is { Length: > 0 } value ? value : null;
        var clientId = Query("client_id");
        var redirect = Query("redirect_uri");
        if (clientId != _Options.ClientId)
            return Page("Client inconnu", $"<p>Aucune application « {Html(clientId ?? "")} » n'est déclarée ici.</p>", HttpStatusCode.BadRequest);
        if (!Uri.TryCreate(redirect, UriKind.Absolute, out var redirectUri) || redirectUri.Scheme is not ("http" or "https"))
            return Page("Adresse de retour refusée", "<p>redirect_uri manquante ou illisible.</p>", HttpStatusCode.BadRequest);
        if (_Options.RedirectUris.Count > 0 && !_Options.RedirectUris.Contains(redirect!, StringComparer.Ordinal))
            return Page("Adresse de retour refusée", "<p>redirect_uri non enregistrée pour ce client.</p>", HttpStatusCode.BadRequest);

        var state = Query("state");
        if (Query("response_type") != "code")
            return Results.Redirect(Error(redirect!, state, "unsupported_response_type", "response_type=code seulement"));
        if (!(Query("scope") ?? "").Split(' ').Contains("openid", StringComparer.Ordinal))
            return Results.Redirect(Error(redirect!, state, "invalid_scope", "scope openid obligatoire"));
        if (Query("code_challenge") is not { } challenge || Query("code_challenge_method") != "S256")
            return Results.Redirect(Error(redirect!, state, "invalid_request", "PKCE (S256) obligatoire"));

        Purge();
        var id = Random(18);
        _Requests[id] = new AuthorizeRequest(clientId, redirect!, state, Query("nonce"), challenge, Query("scope")!, DateTimeOffset.UtcNow + _RequestLifetime);
        var accounts = new StringBuilder();
        foreach (var person in FakeDirectoryPerson.All)
        {
            accounts.Append(CultureInfo.InvariantCulture, $"""
                                                  <button type="submit" name="login" value="{Html(person.Login)}">
                                                  <strong>{Html(person.Name)}</strong><span>{Html(person.Email)}</span><small>{Html(string.Join(" · ", person.Groups))}</small>
                                                  </button>
                                                  """);
        }

        return Page("Choisir un compte", $"""
                                         <p>Compte de démonstration avec lequel revenir dans wilco (aucun mot de passe).</p>
                                         <form method="post" action="authorize">
                                         <input type="hidden" name="request" value="{id}">
                                         {accounts}
                                         <button type="submit" name="login" value="" class="cancel">Annuler</button>
                                         </form>
                                         """, HttpStatusCode.OK);
    }

    /// <summary>Account chosen: single-use code sent back to wilco (or "access_denied" on Cancel).</summary>
    private IResult Choose(IFormCollection form)
    {
        if (!_Requests.TryRemove(form["request"].ToString(), out var request) || request.Expires < DateTimeOffset.UtcNow)
            return Page("Demande expirée", "<p>Revenir à wilco et cliquer de nouveau sur le bouton.</p>", HttpStatusCode.BadRequest);
        var person = FakeDirectoryPerson.All.FirstOrDefault(p => p.Login == form["login"].ToString());
        if (person is null)
            return Results.Redirect(Error(request.RedirectUri, request.State, "access_denied", "connexion annulée"));

        var code = Random(32);
        _Codes[code] = new IssuedCode(request, person, DateTimeOffset.UtcNow + _CodeLifetime);
        var query = new List<string> { "code=" + Uri.EscapeDataString(code) };
        if (request.State is not null)
            query.Add("state=" + Uri.EscapeDataString(request.State));
        return Results.Redirect(Append(request.RedirectUri, string.Join('&', query)));
    }

    /// <summary>"token" endpoint: code (PKCE, same redirect, single use) or application token; errors in OAuth 2.0 format.</summary>
    private IResult Token(HttpRequest request, IFormCollection form)
    {
        var (clientId, secret) = ClientCredentials(request, form);
        if (clientId != _Options.ClientId || secret != _Options.Secret)
        {
            request.HttpContext.Response.Headers.WWWAuthenticate = "Basic realm=\"fake-sso\"";
            return OAuthError("invalid_client", "client inconnu ou secret refusé", HttpStatusCode.Unauthorized);
        }

        Purge();
        var issuer = Issuer(request);
        var now = DateTimeOffset.UtcNow;
        switch (form["grant_type"].ToString())
        {
            case "client_credentials":
                return Results.Json(new JsonObject
                {
                    ["access_token"] = AccessToken(issuer, null, clientId, now), ["token_type"] = "Bearer", ["expires_in"] = (int)_TokenLifetime.TotalSeconds
                }, FakeJson.Options);
            case "authorization_code":
                if (!_Codes.TryRemove(form["code"].ToString(), out var issued) || issued.Expires < now || issued.Request.ClientId != clientId)
                    return OAuthError("invalid_grant", "code inconnu, expiré ou déjà utilisé", HttpStatusCode.BadRequest);
                if (form["redirect_uri"].ToString() != issued.Request.RedirectUri)
                    return OAuthError("invalid_grant", "redirect_uri différente de celle de la demande", HttpStatusCode.BadRequest);
                if (Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) != issued.Request.Challenge)
                    return OAuthError("invalid_grant", "code_verifier refusé (PKCE)", HttpStatusCode.BadRequest);

                var person = issued.Person;
                var claims = PersonClaims(person);
                claims["iss"] = issuer;
                claims["aud"] = clientId;
                claims["azp"] = clientId;
                claims["iat"] = now.ToUnixTimeSeconds();
                claims["auth_time"] = now.ToUnixTimeSeconds();
                claims["exp"] = (now + _TokenLifetime).ToUnixTimeSeconds();
                if (issued.Request.Nonce is { } nonce)
                    claims["nonce"] = nonce;
                return Results.Json(new JsonObject
                {
                    ["access_token"] = AccessToken(issuer, person, clientId, now), ["token_type"] = "Bearer", ["expires_in"] = (int)_TokenLifetime.TotalSeconds,
                    ["id_token"] = Sign(claims), ["scope"] = issued.Request.Scope
                }, FakeJson.Options);
            default:
                return OAuthError("unsupported_grant_type", "authorization_code ou client_credentials", HttpStatusCode.BadRequest);
        }
    }

    private IResult UserInfo(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
        if (!_AccessTokens.TryGetValue(token, out var issued) || issued.Expires < DateTimeOffset.UtcNow || issued.Person is not { } person)
        {
            request.HttpContext.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        return Results.Json(PersonClaims(person), FakeJson.Options);
    }

    // ------------------------------------------------------------------------------------------- Outils

    private string Issuer(HttpRequest request) => _Options.Issuer ?? $"{request.Scheme}://{request.Host}{request.PathBase}/oidc";

    private static JsonObject PersonClaims(FakeDirectoryPerson person)
    {
        var parts = person.Name.Split(' ', 2);
        return new JsonObject
        {
            ["sub"] = person.Id,
            ["name"] = person.Name,
            ["given_name"] = parts[0],
            ["family_name"] = parts.Length > 1 ? parts[1] : "",
            ["preferred_username"] = person.Login,
            ["email"] = person.Email,
            ["email_verified"] = true,
            ["groups"] = new JsonArray([.. person.Groups.Select(g => JsonValue.Create(g))])
        };
    }

    private string AccessToken(string issuer, FakeDirectoryPerson? person, string clientId, DateTimeOffset now)
    {
        var claims = new JsonObject
        {
            ["iss"] = issuer, ["sub"] = person?.Id ?? clientId, ["aud"] = clientId, ["azp"] = clientId, ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + _TokenLifetime).ToUnixTimeSeconds(), ["jti"] = Random(12)
        };
        var token = Sign(claims);
        _AccessTokens[token] = (person, now + _TokenLifetime);
        return token;
    }

    private string Sign(JsonObject claims)
    {
        var header = new JsonObject { ["alg"] = "RS256", ["typ"] = "JWT", ["kid"] = _KeyId };
        var content = Base64Url(Encoding.UTF8.GetBytes(header.ToJsonString())) + "." + Base64Url(Encoding.UTF8.GetBytes(claims.ToJsonString(FakeJson.Options)));
        var signature = _Key.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return content + "." + Base64Url(signature);
    }

    /// <summary>Client credentials: Basic header (client_secret_basic), otherwise form fields (client_secret_post).</summary>
    private static (string? ClientId, string? Secret) ClientCredentials(HttpRequest request, IFormCollection form)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
                var colon = decoded.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                    return (Uri.UnescapeDataString(decoded[..colon]), Uri.UnescapeDataString(decoded[(colon + 1)..]));
            }
            catch (FormatException)
            {
                return (null, null);
            }
        }

        return (form["client_id"].FirstOrDefault(), form["client_secret"].FirstOrDefault());
    }

    private static IResult OAuthError(string error, string description, HttpStatusCode status) =>
        Results.Json(new JsonObject { ["error"] = error, ["error_description"] = description }, FakeJson.Options, statusCode: (int)status);

    private static string Error(string redirect, string? state, string error, string description) =>
        Append(redirect, $"error={error}&error_description={Uri.EscapeDataString(description)}{(state is null ? "" : "&state=" + Uri.EscapeDataString(state))}");

    private static string Append(string uri, string query) => uri + (uri.Contains('?', StringComparison.Ordinal) ? "&" : "?") + query;

    private void Purge()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, _) in _Requests.Where(r => r.Value.Expires < now))
            _Requests.TryRemove(key, out _);
        foreach (var (key, _) in _Codes.Where(c => c.Value.Expires < now))
            _Codes.TryRemove(key, out _);
        foreach (var (key, _) in _AccessTokens.Where(t => t.Value.Expires < now))
            _AccessTokens.TryRemove(key, out _);
    }

    private static IResult Page(string title, string body, HttpStatusCode status) => Results.Content($$"""
        <!doctype html>
        <html lang="fr">
        <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>SSO Example</title>
        <style>
        body{font-family:system-ui,sans-serif;background:#eef1f6;color:#1f2937;margin:0;display:flex;justify-content:center;padding:3rem 1rem}
        main{background:#fff;border-radius:12px;box-shadow:0 2px 12px rgba(0,0,0,.08);padding:2rem;max-width:26rem;width:100%}
        h1{font-size:1.3rem;margin:0 0 .25rem}.brand{color:#6b7280;font-size:.85rem;margin:0 0 1.25rem}p{color:#4b5563}
        form{display:flex;flex-direction:column;gap:.6rem}
        button{display:flex;flex-direction:column;align-items:flex-start;gap:.1rem;text-align:left;font:inherit;padding:.75rem 1rem;border:1px solid #d1d5db;border-radius:8px;background:#fff;cursor:pointer}
        button:hover{border-color:#1e3a8a;background:#f5f7ff}button span{color:#4b5563;font-size:.9rem}button small{color:#6b7280}
        button.cancel{align-items:center;border:none;color:#6b7280}
        </style>
        </head>
        <body><main>
        <p class="brand">SSO Example · fournisseur OpenID de démonstration</p>
        <h1>{{Html(title)}}</h1>
        {{body}}
        </main></body>
        </html>
        """, "text/html; charset=utf-8", Encoding.UTF8, (int)status);

    private static string Html(string value) => WebUtility.HtmlEncode(value);

    private static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
