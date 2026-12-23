using System.Globalization;
using System.Net;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>Presence re-check of an Entra ID person: by their object identifier, disabled account = gone, ambiguous address = unknown.</summary>
[TestFixture]
public sealed class GraphPresenceTests
{
    private const string Graph = "https://graph.microsoft.com/v1.0";
    private const string Oid = "0b1c2d3e-4f50-6172-8394-a5b6c7d8e9f0";

    // Disabled = gone; address changed = still there (read by identifier); two accounts for one address = unknown.
    [TestCase(Oid, "{\"id\":\"x\",\"accountEnabled\":false}", false)]
    [TestCase(Oid, "{\"id\":\"x\",\"accountEnabled\":true}", true)]
    [TestCase(Oid, null, false)]
    [TestCase("oidc:p1:sub", "{\"value\":[{\"id\":\"a\"},{\"id\":\"b\"}]}", null)]
    [TestCase("oidc:p1:sub", "{\"value\":[]}", false)]
    [TestCase("oidc:p1:sub", "{\"value\":[{\"id\":\"a\",\"accountEnabled\":false}]}", false)]
    public async Task UserPresentAsync_WhenTheAccountIsDisabledMissingOrAmbiguous_ShouldSaySo(string principal, string? graphBody, bool? expected)
    {
        var handler = new Handler(graphBody);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => int.Parse(call.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false));
        var oidc = new OidcClient(factory, settings, NullLogger<OidcClient>.Instance, new Wilco.Api.Services.EndpointUrlRules(true));
        var provider = new OidcProvider("p1", SignInProviderKind.Entra, "Entra", "t", "http://localhost/t/v2.0", "cid", "secret", "openid", null, true);
        var client = new GraphClient(oidc, factory, TimeProvider.System);

        var present = await client.UserPresentAsync(provider, principal, "ana@x.example", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(present, Is.EqualTo(expected));
            Assert.That(handler.GraphCalls.Single(), principal == Oid ? Does.StartWith($"{Graph}/users/{Oid}?") : Does.Contain("$filter="));
        });
    }

    private sealed class Handler(string? graphBody) : HttpMessageHandler
    {
        public List<string> GraphCalls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var body = url switch
            {
                _ when url.EndsWith("openid-configuration", StringComparison.Ordinal) =>
                    "{\"issuer\":\"http://localhost/t/v2.0\",\"token_endpoint\":\"http://localhost/token\",\"jwks_uri\":\"http://localhost/keys\"}",
                _ when url.EndsWith("/keys", StringComparison.Ordinal) => "{\"keys\":[]}",
                _ when url.EndsWith("/token", StringComparison.Ordinal) => "{\"access_token\":\"app-token\"}",
                _ => graphBody
            };
            if (url.StartsWith(Graph, StringComparison.Ordinal))
                GraphCalls.Add(url);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"code\":\"Request_ResourceNotFound\"}}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
