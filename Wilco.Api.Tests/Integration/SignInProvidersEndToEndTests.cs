using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Sign-in end to end against a real Keycloak and a real OpenLDAP (test containers), run only if
///     <c>WILCO_TEST_KEYCLOAK</c> (realm address, client "wilco", secret "kc-secret-1", person julie / JuliePw1 of the group
///     labo-dev) and <c>WILCO_TEST_LDAP</c> ("ldaps://localhost:10636", test CA, svc-wilco / LecturePw1, jdupont / MotDePasse1 of the
///     Support group) are set; otherwise skipped.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed partial class SignInProvidersEndToEndTests
{
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private const string Redirect = "https://wilco.example.com/signin/callback";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local", ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key)
        });
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Keycloak_WhenPersonSignsIn_ShouldBeRecognizedWithHerGroups()
    {
        var issuer = Environment.GetEnvironmentVariable("WILCO_TEST_KEYCLOAK");
        if (string.IsNullOrEmpty(issuer))
            Assert.Ignore("WILCO_TEST_KEYCLOAK non posée");

        var provider = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Keycloak, ButtonName = "Keycloak", Issuer = issuer, ClientId = "wilco", Secret = "kc-secret-1"
        };
        AsAdmin();
        var bad = await ReadAsync<SignInTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/providers/test",
            new SignInProviderTestRequest { Provider = provider with { Secret = "mauvais" } }));
        var good = await ReadAsync<SignInTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/providers/test",
            new SignInProviderTestRequest { Provider = provider }));
        var added = await ReadAsync<SignInProviderDto>(await _Client.PostAsJsonAsync("/api/signin-methods/providers", provider));

        AsWeb();
        var start = await ReadAsync<SsoStartDto>(await _Client.PostAsJsonAsync("/api/auth/sso/start", new SsoStartRequest { ProviderId = added.Id, RedirectUri = Redirect }));
        var code = await KeycloakLoginAsync(start.AuthorizationUrl, "julie", "JuliePw1");
        var person = await ReadAsync<ExternalSignInDto>(await _Client.PostAsJsonAsync("/api/auth/sso/complete", new SsoCompleteRequest { State = start.State, Code = code }));
        var replay = await _Client.PostAsJsonAsync("/api/auth/sso/complete", new SsoCompleteRequest { State = start.State, Code = code });

        Assert.Multiple(() =>
        {
            Assert.That(bad.Ok, Is.False, "secret refusé");
            Assert.That(good.Ok, Is.True, good.Summary);
            Assert.That(person.PrincipalId, Does.StartWith($"oidc:{added.Id}:"));
            Assert.That(person.Login, Is.EqualTo("julie"));
            Assert.That(person.DisplayName, Is.EqualTo("Julie Martin"));
            Assert.That(person.GroupNames, Is.EqualTo(new[] { "labo-dev" }));
            Assert.That(person.FirstLogin, Is.True);
            Assert.That(replay.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "un retour rejoué ne passe pas");
        });
    }

    [Test]
    public async Task Ldap_WhenCertificateUnknownThenTrusted_ShouldJoinAndSignIn()
    {
        var server = Environment.GetEnvironmentVariable("WILCO_TEST_LDAP");
        if (string.IsNullOrEmpty(server))
            Assert.Ignore("WILCO_TEST_LDAP non posée");

        var directory = new DirectorySettingsRequest
        {
            Server = server, BindUser = "cn=admin,dc=example,dc=local", Password = "adminpw", BaseDn = "dc=example,dc=local",
            LoginWith = DirectoryLoginField.Username
        };
        AsAdmin();
        var refused = await ReadAsync<DirectoryTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/directory/test", directory));
        var trusted = directory with { TrustCertificatePem = refused.UntrustedCertificatePem };
        var joined = await ReadAsync<DirectoryTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/directory/test", trusted));
        var startTls = await ReadAsync<DirectoryTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/directory/test",
            trusted with { Server = server.Replace("ldaps://", "ldap://", StringComparison.Ordinal).Replace(":10636", ":10389", StringComparison.Ordinal) }));
        var wrongBind = await ReadAsync<DirectoryTestResultDto>(await _Client.PostAsJsonAsync("/api/signin-methods/directory/test", trusted with { Password = "faux" }));
        var saved = await _Client.PutAsJsonAsync("/api/signin-methods/directory", trusted);
        var groups = await ReadAsync<IReadOnlyList<ExternalGroupDto>>(await _Client.GetAsync("/api/rights/group-search?q=Sup"));
        var preview = await ReadAsync<AccountPreviewDto>(await _Client.PostAsJsonAsync("/api/rights/preview-account", new AccountPreviewRequest { Login = "jdupont" }));

        AsWeb();
        var options = await ReadAsync<SignInOptionsDto>(await _Client.GetAsync("/api/auth/options"));
        var person = await ReadAsync<ExternalSignInDto>(await _Client.PostAsJsonAsync("/api/auth/directory/login",
            new DirectoryLoginRequest { Login = @"EXAMPLE\jdupont", Password = "MotDePasse1" }));
        var wrong = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "jdupont", Password = "faux" });
        var empty = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "jdupont", Password = "" });
        var injected = await _Client.PostAsJsonAsync("/api/auth/directory/login", new DirectoryLoginRequest { Login = "*", Password = "MotDePasse1" });

        Assert.Multiple(() =>
        {
            Assert.That(refused.Ok, Is.False);
            Assert.That(refused.UntrustedIssuer, Is.EqualTo("Exemple-CA"), refused.Message);
            Assert.That(refused.Message, Does.Contain("Exemple-CA"));
            Assert.That(joined.Ok, Is.True, joined.Message);
            Assert.That((joined.PeopleCount, joined.GroupCount), Is.EqualTo((2, 2)));
            Assert.That(startTls.Ok, Is.True, "StartTLS : " + startTls.Message);
            Assert.That(wrongBind.Ok, Is.False);
            Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(groups.Select(g => g.Key), Does.Contain("ldap:cn=support,ou=groupes,dc=example,dc=local"));
            Assert.That(preview.Found, Is.True, preview.Problem);
            Assert.That(preview.Groups, Is.EqualTo(new[] { "Support" }));
            Assert.That(options.DirectoryDomain, Is.EqualTo("example.local"));
            Assert.That(person.DisplayName, Is.EqualTo("Jean Dupont"));
            Assert.That(person.GroupNames, Is.EqualTo(new[] { "Support" }));
            Assert.That(person.PrincipalId, Does.StartWith(SignInRules.DirectoryPrefix));
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "jamais de connexion anonyme");
            Assert.That(injected.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "« * » est échappé");
        });
    }

    /// <summary>Keycloak sign-in form filled in like a browser; returns the code from the return address.</summary>
    private static async Task<string> KeycloakLoginAsync(string authorizationUrl, string user, string password)
    {
        // Keycloak cookies marked "Secure" even over http (dev mode): sent back by hand.
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var browser = new HttpClient(handler);
        using var first = await browser.GetAsync(authorizationUrl);
        var page = await first.Content.ReadAsStringAsync();
        var cookies = string.Join("; ", (first.Headers.TryGetValues("Set-Cookie", out var set) ? set : []).Select(c => c.Split(';')[0]));
        var action = WebUtility.HtmlDecode(FormAction().Match(page).Groups[1].Value);
        using var post = new HttpRequestMessage(HttpMethod.Post, action)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = user, ["password"] = password })
        };
        post.Headers.Add("Cookie", cookies);
        using var response = await browser.SendAsync(post);
        var location = response.Headers.Location?.ToString() ?? throw new InvalidOperationException($"pas de retour ({(int)response.StatusCode})");
        Assert.That(location, Does.StartWith(Redirect));
        return CodeParameter().Match(location).Groups[1].Value;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, $"{(int)response.StatusCode} {body?.Error?.Message}");
        return body!.Data!;
    }

    private void AsAdmin() => Authorize(Token("local:admin", "admin", [UserRoles.DevOps]));

    private void AsWeb() => Authorize(Token("service:web", "web", [UserRoles.WilcoWeb]));

    private void Authorize(string token) => _Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static string Token(string subject, string name, string[] roles)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = LocalAuth.Issuer,
            Audience = LocalAuth.Audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["preferred_username"] = name, ["roles"] = roles },
            NotBefore = now,
            IssuedAt = now,
            Expires = now + LocalAuth.TokenLifetime,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_Key), SecurityAlgorithms.HmacSha256)
        });
    }

    [GeneratedRegex("<form[^>]*id=\"kc-form-login\"[^>]*action=\"([^\"]+)\"")]
    private static partial Regex FormAction();

    [GeneratedRegex("[?&]code=([^&]+)")]
    private static partial Regex CodeParameter();
}
