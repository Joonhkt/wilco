using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wilco.Demo;
using Wilco.Api.Services.Connexion;
using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Fake OpenID provider of the "with sign-in page" demo, in the real format: discovery, account choice page, single-use
///     code with PKCE, signed identity token accepted by wilco's real validation, with its groups; same people and same
///     groups as the fake directory.
/// </summary>
[TestFixture]
public sealed partial class FakeOpenIdTests
{
    private const string Redirect = "http://localhost:8085/signin/callback";
    private static readonly FakeOpenIdOptions _Options = new() { Issuer = "https://sso.example.com:8443/oidc", BrowserUrl = "http://localhost:8095/oidc" };
    private WebApplication _App = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _App = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1, OpenId = _Options }, configure: builder => builder.WebHost.UseTestServer());
        await _App.StartAsync();
        _Client = _App.GetTestServer().CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _App.DisposeAsync();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("SignIn_WhenAccountChosen_ShouldGiveAnIdTokenTheWilcoAccepts", SignIn_WhenAccountChosen_ShouldGiveAnIdTokenTheWilcoAccepts),
            ("Directory_WhenComparedWithTheProvider_ShouldHoldTheSamePeopleAndGroups", () => { Directory_WhenComparedWithTheProvider_ShouldHoldTheSamePeopleAndGroups(); return Task.CompletedTask; }),
            ("Token_WhenSecretOrVerifierWrong_ShouldAnswerLikeOAuth", Token_WhenSecretOrVerifierWrong_ShouldAnswerLikeOAuth),
            ("Authorize_WhenCancelled_ShouldReturnAccessDenied", Authorize_WhenCancelled_ShouldReturnAccessDenied));

        async Task SignIn_WhenAccountChosen_ShouldGiveAnIdTokenTheWilcoAccepts()
        {
            var configuration = await DiscoverAsync();
            var (code, state) = await ChooseAsync("nina.faure", "verifier-de-test-0123456789-abcdefghijklmnopqrstuv", "nonce-1");
            using var token = await TokenAsync(code, "verifier-de-test-0123456789-abcdefghijklmnopqrstuv");
            var body = JsonNode.Parse(await token.Content.ReadAsStringAsync())!;
            var provider = new OidcProvider("demo", SignInProviderKind.Other, "SSO Example", null, _Options.Issuer!, _Options.ClientId, _Options.Secret, "openid", "groups",
                false);
            var claims = await OidcClient.ValidateIdTokenAsync(provider, configuration, body["id_token"]!.GetValue<string>(), "nonce-1");
            using var replay = await TokenAsync(code, "verifier-de-test-0123456789-abcdefghijklmnopqrstuv");

            Assert.Multiple(() =>
            {
                Assert.That(configuration.AuthorizationEndpoint, Is.EqualTo("http://localhost:8095/oidc/authorize"), "page de choix pour le navigateur");
                Assert.That(configuration.TokenEndpoint, Is.EqualTo("https://sso.example.com:8443/oidc/token"));
                Assert.That(state, Is.EqualTo("etat-1"));
                Assert.That(token.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(claims.Single(c => c.Type == "preferred_username").Value, Is.EqualTo("nina.faure"));
                Assert.That(claims.Single(c => c.Type == "name").Value, Is.EqualTo("Nina Faure"));
                Assert.That(claims.Single(c => c.Type == "email_verified").Value, Is.EqualTo("true"));
                Assert.That(claims.Where(c => c.Type == "groups").Select(c => c.Value), Is.EqualTo(new[] { "Prestataires", "DevOps" }));
                Assert.That(replay.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "un code ne sert qu'une fois");
            });
        }

        void Directory_WhenComparedWithTheProvider_ShouldHoldTheSamePeopleAndGroups()
        {
            var ldif = ReadSource(Path.Combine(DemoCompose.Root, "Wilco.FakePve", "FakeLdap", "annuaire.ldif")).ReplaceLineEndings("\n");
            var entries = ldif.Split("\n\n").Select(e => e.Split('\n').Where(l => l.Contains(": ", StringComparison.Ordinal))
                .Select(l => l.Split(": ", 2)).ToLookup(p => p[0], p => p[1])).ToList();
            var people = entries.Where(e => e["objectClass"].Contains("inetOrgPerson"))
                .ToDictionary(e => e["uid"].Single(), e => (Name: e["displayName"].Single(), Mail: e["mail"].Single(), Id: e["entryUUID"].Single()));
            var groups = entries.Where(e => e["objectClass"].Contains("groupOfNames"))
                .SelectMany(e => e["member"].Select(m => (Member: Uid().Match(m).Groups[1].Value, Group: e["cn"].Single()))).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(people.Keys, Is.EquivalentTo(FakeDirectoryPerson.All.Select(p => p.Login)));
                foreach (var person in FakeDirectoryPerson.All)
                {
                    Assert.That(people[person.Login], Is.EqualTo((person.Name, person.Email, person.Id)), person.Login);
                    Assert.That(groups.Where(g => g.Member == person.Login).Select(g => g.Group), Is.EquivalentTo(person.Groups), person.Login);
                }

                Assert.That(SignInDemoSeeder.Links.Select(l => l.Name), Is.SubsetOf(groups.Select(g => g.Group)), "groupes reliés par la démo");
            });
        }

        async Task Token_WhenSecretOrVerifierWrong_ShouldAnswerLikeOAuth()
        {
            var (code, _) = await ChooseAsync("lroux", "bon-verifier-0123456789-abcdefghijklmnopqrstuvwxyz", null);
            using var wrongVerifier = await TokenAsync(code, "autre-verifier-0123456789-abcdefghijklmnopqrstuvwxyz");
            var (other, _) = await ChooseAsync("lroux", "bon-verifier-0123456789-abcdefghijklmnopqrstuvwxyz", null);
            using var wrongSecret = await TokenAsync(other, "bon-verifier-0123456789-abcdefghijklmnopqrstuvwxyz", "mauvais");
            using var app = await _Client.PostAsync("/oidc/token", Form(("grant_type", "client_credentials"), ("scope", "openid"),
                ("client_id", _Options.ClientId), ("client_secret", _Options.Secret)));

            var verifierError = JsonNode.Parse(await wrongVerifier.Content.ReadAsStringAsync())!["error"]!.GetValue<string>();
            var secretError = JsonNode.Parse(await wrongSecret.Content.ReadAsStringAsync())!["error"]!.GetValue<string>();
            var appToken = JsonNode.Parse(await app.Content.ReadAsStringAsync())!["access_token"];

            Assert.Multiple(() =>
            {
                Assert.That(verifierError, Is.EqualTo("invalid_grant"), "PKCE");
                Assert.That(wrongSecret.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(secretError, Is.EqualTo("invalid_client"));
                Assert.That(appToken, Is.Not.Null, "test du secret de l'assistant");
            });
        }

        async Task Authorize_WhenCancelled_ShouldReturnAccessDenied()
        {
            var id = await RequestIdAsync("v-0123456789-abcdefghijklmnopqrstuvwxyz-0123456789", null);
            using var cancelled = await _Client.PostAsync("/oidc/authorize", Form(("request", id), ("login", "")));

            Assert.That(cancelled.Headers.Location?.ToString(), Does.StartWith(Redirect + "?error=access_denied").And.EndsWith("state=etat-1"));
        }
    }

    // ------------------------------------------------------------------------------------------- Outils

    private async Task<OpenIdConnectConfiguration> DiscoverAsync()
    {
        var configuration = OpenIdConnectConfiguration.Create(await _Client.GetStringAsync("/oidc/.well-known/openid-configuration"));
        foreach (var key in new JsonWebKeySet(await _Client.GetStringAsync("/oidc/jwks")).GetSigningKeys())
            configuration.SigningKeys.Add(key);
        return configuration;
    }

    private async Task<string> RequestIdAsync(string verifier, string? nonce)
    {
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var page = await _Client.GetStringAsync("/oidc/authorize?response_type=code&client_id=wilco&scope=openid%20profile%20email&state=etat-1" +
                                                $"&redirect_uri={Uri.EscapeDataString(Redirect)}&code_challenge={challenge}&code_challenge_method=S256" +
                                                (nonce is null ? "" : "&nonce=" + nonce));
        return RequestField().Match(page).Groups[1].Value;
    }

    private async Task<(string Code, string? State)> ChooseAsync(string login, string verifier, string? nonce)
    {
        var id = await RequestIdAsync(verifier, nonce);
        using var chosen = await _Client.PostAsync("/oidc/authorize", Form(("request", id), ("login", login)));
        var query = System.Web.HttpUtility.ParseQueryString(chosen.Headers.Location!.Query);
        return (query["code"]!, query["state"]);
    }

    private async Task<HttpResponseMessage> TokenAsync(string code, string verifier, string? secret = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oidc/token")
        {
            Content = Form(("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Redirect), ("code_verifier", verifier))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_Options.ClientId}:{secret ?? _Options.Secret}")));
        return await _Client.SendAsync(request);
    }

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)));

    [GeneratedRegex("name=\"request\" value=\"([^\"]+)\"")]
    private static partial Regex RequestField();

    [GeneratedRegex("^uid=([^,]+),")]
    private static partial Regex Uid();
}
