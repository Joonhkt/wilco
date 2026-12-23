using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Connectors;

/// <summary>Terrakube connection test: only active objects are counted.</summary>
[TestFixture]
public sealed class TerrakubeClientTests
{
    private static readonly IntegrationSettings _Terrakube = new()
    {
        Type = IntegrationType.Terrakube, Enabled = true, Url = "https://terrakube.test", Secret = "jeton", UpdatedAt = DateTimeOffset.UtcNow
    };

    [Test]
    public async Task Test_WhenDisabledOrg_ShouldNotCountIt()
    {
        var client = Client(new RoutingHandler());

        var (result, _) = await client.ProbeAsync(_Terrakube, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True);
            Assert.That(result.Message, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Connector_Test_Terrakube, 1, 1)), "une organisation active, un espace : la désactivée n'est pas comptée");
        });
    }

    private static TerrakubeClient Client(HttpMessageHandler handler)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, disposeHandler: false));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ConnectorsSettings.TimeoutSeconds).Returns(10L);
        var http = new ConnectorHttp(factory, settings, TimeProvider.System);
        return new TerrakubeClient(Substitute.For<IIntegrationStore>(), http, settings, TimeProvider.System, NullLogger<TerrakubeClient>.Instance);
    }

    // Two organizations, one of them disabled, one workspace in the active one.
    private sealed class RoutingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path.EndsWith("/organization", StringComparison.Ordinal)
                ? """{"data":[{"id":"o1","attributes":{"name":"actif","disabled":false}},{"id":"o2","attributes":{"name":"coupé","disabled":true}}]}"""
                : path.Contains("/o1/", StringComparison.Ordinal)
                    ? """{"data":[{"id":"w1","attributes":{"name":"espace"}}]}"""
                    : """{"data":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
