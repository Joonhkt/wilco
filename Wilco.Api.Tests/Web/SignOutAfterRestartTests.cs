extern alias WilcoWeb;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Tests.Integration;
using LocalAccountClient = WilcoWeb::Wilco.Services.Auth.LocalAccountClient;
using LocalApiTokens = WilcoWeb::Wilco.Services.Auth.LocalApiTokens;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Interface and API together: a session cookie copied before the sign-out stays refused after a restart of the interface,
///     whose memory is empty; signing in again works.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("Integration")]
public sealed partial class SignOutAfterRestartTests
{
    private const string ConfiguredLogin = "secours";
    private const string ConfiguredPassword = "Bleu-Horizon-2026";
    private readonly byte[] _Key = RandomNumberGenerator.GetBytes(48);
    private string _KeysDirectory = null!;
    private ApiFactory _Api = null!;

    /// <summary>API reachable by the interface; false: every call fails, as during an outage.</summary>
    private bool _ApiUp;

    [SetUp]
    public void SetUp()
    {
        _ApiUp = true;
        _KeysDirectory = Directory.CreateTempSubdirectory("wilco-signout-").FullName;
        _Api = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["Authentication:Mode"] = "Local",
            ["Authentication:LocalSigningKey"] = Convert.ToBase64String(_Key),
            ["Authentication:ReservedLogins"] = ConfiguredLogin
        });
    }

    [TearDown]
    public async Task TearDown()
    {
        await _Api.DisposeAsync();
        Directory.Delete(_KeysDirectory, true);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Cookie_WhenTheInterfaceRestartsAfterTheSignOut_ShouldStayRefused(bool configured)
    {
        var (login, password) = configured ? (ConfiguredLogin, ConfiguredPassword) : await CreateAccountAsync();
        string copied;
        bool openBefore, openAfterSignOut;
        await using (var web = Interface())
        {
            using var browser = Browser(web);
            copied = await SignInAsync(browser, login, password);
            openBefore = await IsOpenAsync(browser, copied);
            await SignOutAsync(browser, copied);
            openAfterSignOut = await IsOpenAsync(browser, copied);
        }

        await using var restarted = Interface();
        using var later = Browser(restarted);
        var openAfterRestart = await IsOpenAsync(later, copied);
        var openAgain = await IsOpenAsync(later, await SignInAsync(later, login, password));

        Assert.Multiple(() =>
        {
            Assert.That(openBefore, Is.True, "session ouverte par la connexion");
            Assert.That(openAfterSignOut, Is.False, "refusée dès la déconnexion");
            Assert.That(openAfterRestart, Is.False, "toujours refusée après un redémarrage de l'interface");
            Assert.That(openAgain, Is.True, "une nouvelle connexion ouvre une session");
        });
    }

    [Test]
    public async Task Cookie_WhenTheApiDoesNotAnswerAfterARestart_ShouldKeepTheSessionThenFollowTheSignOut()
    {
        string copied;
        await using (var web = Interface())
        {
            using var browser = Browser(web);
            copied = await SignInAsync(browser, ConfiguredLogin, ConfiguredPassword);
            await SignOutAsync(browser, copied);
        }

        await using var restarted = Interface();
        using var later = Browser(restarted);
        _ApiUp = false;
        var during = await IsOpenAsync(later, copied);
        _ApiUp = true;
        var after = await IsOpenAsync(later, copied);

        Assert.Multiple(() =>
        {
            Assert.That(during, Is.True, "API injoignable : les sessions continuent, comme pour la relecture des droits");
            Assert.That(after, Is.False, "relue dès que l'API répond");
        });
    }

    [Test]
    public async Task Pending_WhenThePasswordChangedSinceTheSignIn_ShouldCloseTheSession()
    {
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiTokens.Create(_Key, "local:" + ConfiguredLogin, ConfiguredLogin, [UserRoles.DevOps], DateTime.UtcNow));
        var response = await admin.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "nina.roux", DisplayName = "Nina Roux" });
        var created = (await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json))!.Data!;
        await RightsSeed.GrantAsync(_Api.Services, PrincipalType.User, created.User.Id, Profiles.LectureInfra);
        await using var web = Interface();
        using var browser = Browser(web);
        var copied = await SignInAsync(browser, "nina.roux", created.Password);
        // Password changed from another session of the same account.
        using var other = _Api.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiTokens.Create(_Key, AccountRules.LocalPrefix + created.User.Id, "nina.roux", [], DateTime.UtcNow));
        using var changed = await other.PostAsJsonAsync("/api/me/password",
            new PasswordChangeRequest { CurrentPassword = created.Password, NewPassword = "Vert-Colline-4817" });
        Assert.That(changed.StatusCode, Is.EqualTo(HttpStatusCode.OK), await changed.Content.ReadAsStringAsync());

        using var request = new HttpRequestMessage(HttpMethod.Get, "/signin/pending");
        request.Headers.Add("Cookie", copied);
        using var pending = await browser.SendAsync(request);

        Assert.That(pending.Headers.Location?.ToString() ?? "", Does.Contain("/login"), "la page d'attente ne prend pas la nouvelle date du mot de passe");
    }

    private async Task<(string Login, string Password)> CreateAccountAsync()
    {
        using var admin = _Api.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            LocalApiTokens.Create(_Key, "local:" + ConfiguredLogin, ConfiguredLogin, [UserRoles.DevOps], DateTime.UtcNow));
        var response = await admin.PostAsJsonAsync("/api/rights/users", new UserUpsertRequest { Login = "nina.roux", DisplayName = "Nina Roux" });
        var created = await response.Content.ReadFromJsonAsync<ApiResponse<TemporaryPasswordDto>>(ApiFactory.Json);
        Assert.That(created?.Data, Is.Not.Null, created?.Error?.Message);
        return ("nina.roux", created!.Data!.Password);
    }

    private WebApplicationFactory<WilcoWeb::Program> Interface() =>
        new WebApplicationFactory<WilcoWeb::Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.UseSetting("Authentication:Mode", "Local");
            host.UseSetting("Authentication:LocalSigningKey", Convert.ToBase64String(_Key));
            host.UseSetting("Authentication:LocalUsers:0:Name", ConfiguredLogin);
            host.UseSetting("Authentication:LocalUsers:0:PasswordHash", LocalPasswordHasher.Hash(ConfiguredPassword, 100_000));
            host.UseSetting("Authentication:LocalUsers:0:Roles", "DevOps");
            host.UseSetting("ApiBaseUrl", "http://localhost/api");
            host.UseSetting("Tls:Directory", _KeysDirectory);
            host.UseSetting("Wilco:KeysDirectory", _KeysDirectory);
            host.ConfigureTestServices(services =>
            {
                // Same keys after the restart, like the web-keys volume.
                services.AddDataProtection().SetApplicationName("wilco-tests").PersistKeysToFileSystem(new DirectoryInfo(_KeysDirectory));
                services.AddHttpClient(LocalAccountClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new ApiLink(this, _Api.Server.CreateHandler()));
            });
        });

    private static HttpClient Browser(WebApplicationFactory<WilcoWeb::Program> web) =>
        web.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>Signs in and returns the session cookie, as someone could copy it.</summary>
    private static async Task<string> SignInAsync(HttpClient browser, string login, string password)
    {
        var (field, token, cookies) = await FormAsync(browser, "");
        using var response = await PostAsync(browser, "/auth/login", cookies,
            new Dictionary<string, string> { [field] = token, ["username"] = login, ["password"] = password, ["returnUrl"] = "/" });
        var session = Cookies(response).FirstOrDefault(c => c.StartsWith(SessionCookieNames.Current + "=", StringComparison.Ordinal));
        Assert.That(session, Is.Not.Null, $"connexion de {login} : {(int)response.StatusCode} {response.Headers.Location}");
        return session!;
    }

    private static async Task SignOutAsync(HttpClient browser, string session)
    {
        var (field, token, cookies) = await FormAsync(browser, session);
        using var response = await PostAsync(browser, "/auth/logout", cookies, new Dictionary<string, string> { [field] = token });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect), "déconnexion acceptée");
    }

    /// <summary>Does the interface still accept this session, or does it send back to the sign-in page?</summary>
    private static async Task<bool> IsOpenAsync(HttpClient browser, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/refresh?returnUrl=/account");
        request.Headers.Add("Cookie", session);
        using var response = await browser.SendAsync(request);
        return response.Headers.Location?.ToString().Contains("/login", StringComparison.Ordinal) != true;
    }

    private static async Task<(string Field, string Token, string Cookies)> FormAsync(HttpClient browser, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        if (session.Length > 0)
            request.Headers.Add("Cookie", session);
        using var response = await browser.SendAsync(request);
        var field = AntiforgeryField().Match(await response.Content.ReadAsStringAsync());
        Assert.That(field.Success, Is.True, "champ antiforgery de la page de connexion");
        return (field.Groups["name"].Value, WebUtility.HtmlDecode(field.Groups["value"].Value),
            string.Join("; ", Cookies(response).Where(c => !c.EndsWith('=')).Append(session).Where(c => c.Length > 0)));
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient browser, string path, string cookies, Dictionary<string, string> form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Cookie", cookies);
        return await browser.SendAsync(request);
    }

    private static IEnumerable<string> Cookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var all) ? all.Select(c => c.Split(';')[0]) : [];

    [GeneratedRegex("<input type=\"hidden\" name=\"(?<name>[^\"]*[Rr]equestVerificationToken[^\"]*)\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    /// <summary>Calls of the interface to the test API, cut on demand.</summary>
    private sealed class ApiLink(SignOutAfterRestartTests test, HttpMessageHandler api) : DelegatingHandler(api)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            test._ApiUp ? base.SendAsync(request, cancellationToken) : throw new HttpRequestException("API injoignable");
    }
}
