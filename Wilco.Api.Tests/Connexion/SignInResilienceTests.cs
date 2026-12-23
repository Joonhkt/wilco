using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Controllers;
using Wilco.Api.Portail.Annuaire;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>Sign-in: slow Microsoft Graph, signing keys renewed at the provider, partial preview of linked groups.</summary>
[TestFixture]
public sealed class SignInResilienceTests
{
    private const string Authority = "http://localhost/t/v2.0";
    private const string Graph = "https://graph.microsoft.com/v1.0";

    private static OidcProvider Provider() => new("p1", SignInProviderKind.Entra, "Entra", "t", Authority, "cid", "secret", "openid", null, true);

    private static ISettingsService Settings(int timeoutSeconds)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => call.Arg<SettingDefinition>().Key == ConnexionSettings.ProviderTimeoutSeconds.Key
            ? timeoutSeconds
            : int.Parse(call.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        return settings;
    }

    private static IHttpClientFactory Factory(HttpMessageHandler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
        return factory;
    }

    [Test]
    public async Task Graph_WhenSlowerThanTheProviderTimeout_ShouldSayUnavailable()
    {
        var handler = new Provider_(slowGraph: true);
        var factory = Factory(handler);
        var oidc = new OidcClient(factory, Settings(1), NullLogger<OidcClient>.Instance, new Wilco.Api.Services.EndpointUrlRules(true));
        var client = new GraphClient(oidc, factory, TimeProvider.System);

        await Assert.ThatAsync(() => client.UserPresentAsync(Provider(), "0b1c2d3e-4f50-6172-8394-a5b6c7d8e9f0", "ana@x.example", CancellationToken.None),
            Throws.TypeOf<OidcUnavailableException>(), "lecture Graph au-delà du délai");
        await Assert.ThatAsync(() => client.PageAsync(Graph + "/lent", CancellationToken.None), Throws.TypeOf<OidcUnavailableException>(),
            "sonde de l'adresse de retour");
        await Assert.ThatAsync(() => client.PostAsync(Provider(), "/lent", new System.Text.Json.Nodes.JsonObject(), CancellationToken.None),
            Throws.TypeOf<OidcUnavailableException>(), "écriture Graph (Accorder) au-delà du délai");
    }

    [Test]
    public async Task Graph_WhenTheBodyIsSlowerThanTheProviderTimeout_ShouldSayUnavailable()
    {
        var handler = new Provider_(slowGraph: false) { SlowBody = true };
        var factory = Factory(handler);
        var client = new GraphClient(new OidcClient(factory, Settings(1), NullLogger<OidcClient>.Instance, new Wilco.Api.Services.EndpointUrlRules(true)), factory, TimeProvider.System);

        await Assert.ThatAsync(() => client.UserPresentAsync(Provider(), "0b1c2d3e-4f50-6172-8394-a5b6c7d8e9f0", "ana@x.example", CancellationToken.None),
            Throws.TypeOf<OidcUnavailableException>(), "en-têtes vite, corps qui traîne");
    }

    [Test]
    public async Task ValidateIdToken_WhenSigningKeyRotated_ShouldRefreshAndRetry()
    {
        using var first = RSA.Create(2048);
        using var rotated = RSA.Create(2048);
        var handler = new Provider_(slowGraph: false) { Keys = Jwks(first, "a") };
        var oidc = new OidcClient(Factory(handler), Settings(10), NullLogger<OidcClient>.Instance, new Wilco.Api.Services.EndpointUrlRules(true));
        var configuration = await oidc.DiscoverAsync(Authority, CancellationToken.None);
        handler.Keys = Jwks(rotated, "b");
        var now = DateTime.UtcNow;
        var idToken = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Authority, Audience = "cid", NotBefore = now, IssuedAt = now, Expires = now.AddMinutes(5),
            Claims = new Dictionary<string, object> { ["sub"] = "ana", ["nonce"] = "n1" },
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rotated) { KeyId = "b" }, SecurityAlgorithms.RsaSha256)
        });

        var claims = await oidc.ValidateWithRefreshAsync(Provider(), configuration, idToken, "n1", CancellationToken.None);

        Assert.That(claims.Single(c => c.Type == "sub").Value, Is.EqualTo("ana"));
    }

    [Test]
    public async Task PreviewLink_MoreThanMaxGroups_ReportsPartial()
    {
        var groups = Substitute.For<IClientDirectoryGroups>();
        groups.ListAsync(Arg.Any<CancellationToken>()).Returns([.. Enumerable.Range(0, 25).Select(i =>
            new ClientDirectoryLinkDto($"g{i:00}", $"Groupe {i:00}", PortalRole.Consultation, PortalScopeType.Client, "acme", "Acme", DateTimeOffset.UnixEpoch, "admin"))]);
        var directory = Substitute.For<IClientDirectoryProvisioner>();
        directory.MembersAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, string>?>(new Dictionary<string, string> { ["p1"] = "Ana" }));
        var request = new ClientDirectoryLinkRequest { GroupId = "nouveau", ScopeType = PortalScopeType.Client, ScopeCode = "orval" };

        var many = await ClientDirectoryGroupsController.PreviewLinkAsync(groups, directory, request, CancellationToken.None);
        groups.ListAsync(Arg.Any<CancellationToken>()).Returns([]);
        var few = await ClientDirectoryGroupsController.PreviewLinkAsync(groups, directory, request, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(many.Partial, Is.True, "plus de groupes reliés que l'aperçu n'en compare : il le dit");
            Assert.That(few.Partial, Is.False);
        });
    }

    private static string Jwks(RSA rsa, string kid)
    {
        var p = rsa.ExportParameters(false);
        return $"{{\"keys\":[{{\"kty\":\"RSA\",\"use\":\"sig\",\"alg\":\"RS256\",\"kid\":\"{kid}\",\"n\":\"{Base64UrlEncoder.Encode(p.Modulus)}\",\"e\":\"{Base64UrlEncoder.Encode(p.Exponent)}\"}}]}}";
    }

    /// <summary>Fake provider: discovery, keys (changeable), application token; Graph answers, or never does.</summary>
    private sealed class Provider_(bool slowGraph) : HttpMessageHandler
    {
        public string Keys { get; set; } = "{\"keys\":[]}";

        /// <summary>Graph sends its headers right away, then a body that never arrives.</summary>
        public bool SlowBody { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url.StartsWith(Graph, StringComparison.Ordinal) && slowGraph)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            var body = url switch
            {
                _ when url.EndsWith("openid-configuration", StringComparison.Ordinal) =>
                    $"{{\"issuer\":\"{Authority}\",\"token_endpoint\":\"http://localhost/token\",\"jwks_uri\":\"http://localhost/keys\"}}",
                _ when url.EndsWith("/keys", StringComparison.Ordinal) => Keys,
                _ when url.EndsWith("/token", StringComparison.Ordinal) => "{\"access_token\":\"app-token\"}",
                _ => "{\"id\":\"x\",\"accountEnabled\":true}"
            };
            if (SlowBody && url.StartsWith(Graph, StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent() };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => Task.Delay(Timeout.Infinite);

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
