using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Interface without .env: without an authentication mode (empty), each sign-in method reads its source
///     (local account in the database, Entra application of the configuration as fallback, OpenID provider in the database, directory in the
///     database), and the interface reads its configuration (address, proxies, HTTPS) from the API, without secrets, it alone.
/// </summary>
[TestFixture("")]
[NonParallelizable]
public sealed class SignInSourcesIntegrationTests(string mode)
{
    private const string EntraTenant = "11111111-2222-3333-4444-555555555555";
    private const string EntraClient = "66666666-7777-8888-9999-000000000000";
    private const string EntraSecret = "Entra-Web-Secret-1";
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = mode, ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["AzureAd:TenantId"] = EntraTenant, ["AzureAd:WebClientId"] = EntraClient, ["AzureAd:WebClientSecret"] = EntraSecret
        });
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task LocalAccount_WhenCreatedInTheBase_ShouldSignIn()
    {
        Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));
        var created = await ReadAsync<BreakGlassPasswordDto>(await _Client.PostAsJsonAsync("/api/signin-methods/break-glass",
            new BreakGlassRequest { Login = "secours.l3", DisplayName = "Secours L3" }));
        Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));
        var good = await _Client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.l3", Password = created.Password });
        var bad = await _Client.PostAsJsonAsync("/api/auth/local/verify", new LocalLoginRequest { Login = "secours.l3", Password = "faux" });

        Assert.Multiple(() =>
        {
            Assert.That(good.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task Providers_WhenEntraOnlyInConfigurationThenOpenIdSaved_ShouldOfferEachSourceAndNeverTheSecret()
    {
        Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));
        var fromConfiguration = await ReadAsync<SignInOptionsDto>(await _Client.GetAsync("/api/auth/options"));
        var start = await _Client.PostAsJsonAsync("/api/auth/sso/start",
            new SsoStartRequest { ProviderId = SignInRules.ConfigurationProviderId, RedirectUri = "https://wilco.example.com/connexion/retour" });
        var startBody = await start.Content.ReadAsStringAsync();

        Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));
        var added = await ReadAsync<SignInProviderDto>(await _Client.PostAsJsonAsync("/api/signin-methods/providers", new SignInProviderRequest
        {
            Kind = SignInProviderKind.Other, ButtonName = "SSO L3", Issuer = "https://sso.l3.test/", ClientId = "wilco-l3", Secret = "Oidc-Secret-1"
        }));
        Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));
        var fromBase = await ReadAsync<SignInOptionsDto>(await _Client.GetAsync("/api/auth/options"));

        Assert.Multiple(() =>
        {
            Assert.That(fromConfiguration.Buttons.Select(b => (b.ProviderId, b.Kind)),
                Is.EqualTo(new[] { (SignInRules.ConfigurationProviderId, SignInProviderKind.Entra) }), "application Web Entra de la configuration en repli");
            // Provider found (no 404); Entra ID is not reachable from a test: 503, never the secret.
            Assert.That(start.StatusCode, Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable), startBody);
            Assert.That(startBody, Does.Not.Contain(EntraSecret));
            Assert.That(fromBase.Buttons.Select(b => b.ProviderId), Is.EqualTo(new[] { added.Id }), "un fournisseur en base remplace le repli");
        });
    }

    [Test]
    public async Task Directory_WhenSavedInTheBase_ShouldBeOfferedAndAskedAtSignIn()
    {
        Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));
        var saved = await _Client.PutAsJsonAsync("/api/signin-methods/directory", new DirectorySettingsRequest
        {
            Server = "ldap://annuaire.invalid", BindUser = "cn=svc,dc=l3,dc=local", Password = "Lecture-1", BaseDn = "dc=l3,dc=local",
            LoginWith = DirectoryLoginField.Username
        });
        Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));
        var options = await ReadAsync<SignInOptionsDto>(await _Client.GetAsync("/api/auth/options"));
        var login = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "jdupont", Password = "x" });

        Assert.Multiple(() =>
        {
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), saved.Content.ReadAsStringAsync().Result);
            Assert.That(options.DirectoryDomain, Is.EqualTo("l3.local"));
            Assert.That(login.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK), "annuaire injoignable : jamais accepté");
        });
    }

    [Test]
    public async Task WebConfiguration_WhenSettingsChanged_ShouldBeReadByTheInterfaceOnly()
    {
        Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));
        foreach (var (key, value) in new[]
                 {
                     (SecuritySettings.WebTrustedProxies.Key, "192.0.2.10"), (SecuritySettings.WebHttpsMode.Key, SecuritySettings.HttpsProxy),
                     (SecuritySettings.WebCertificateNames.Key, "wilco.l3.lan")
                 })
            Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value })).StatusCode, Is.EqualTo(HttpStatusCode.OK), key);
        var wrongName = await _Client.PutAsJsonAsync($"/api/settings/{SecuritySettings.WebCertificateNames.Key}", new SettingUpdateRequest { Value = "bad_name" });
        var wrongProxy = await _Client.PutAsJsonAsync($"/api/settings/{SecuritySettings.WebTrustedProxies.Key}", new SettingUpdateRequest { Value = "10.0.0.300" });
        var asPerson = await _Client.GetAsync("/api/web-configuration");

        Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));
        var read = await ReadAsync<WebConfigurationDto>(await _Client.GetAsync("/api/web-configuration"));
        _Client.DefaultRequestHeaders.Authorization = null;
        var anonymous = await _Client.GetAsync("/api/web-configuration");

        Assert.Multiple(() =>
        {
            Assert.That(read.TrustedProxies, Is.EqualTo("192.0.2.10"));
            Assert.That(read.HttpsMode, Is.EqualTo(SecuritySettings.HttpsProxy));
            Assert.That(read.CertificateNames, Is.EqualTo("wilco.l3.lan"));
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(wrongProxy.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(asPerson.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "un administrateur passe par Paramètres, pas par ce point");
            Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.IsSuccessStatusCode, Is.True, $"{(int)response.StatusCode} {body}");
        return (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json))!.Data!;
    }

    private void Authorize(string token) => _Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>Same token as the interface (LocalApiTokens).</summary>
    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer, Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now, IssuedAt = now, Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }
}
