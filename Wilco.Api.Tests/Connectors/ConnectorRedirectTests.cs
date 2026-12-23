using System.Net;
using System.Net.Sockets;
using Entities.Resources;
using Wilco.Api.Connectors;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Connectors;

/// <summary>
///     Redirects never followed by the connectors: an API key (X-API-Key…) is not sent on to another address; a name that leads to
///     loopback is refused at connection.
/// </summary>
[TestFixture]
public sealed class ConnectorRedirectTests
{
    [Test]
    public void CreateHandler_WhenAConnectorOrAnApplianceIsCalled_ShouldNotFollowRedirects()
    {
        using var connector = (ConnectorHttp.GuardedHandler)ConnectorHttp.CreateHandler(() => "");
        using var appliance = (HttpClientHandler)NetworkApplianceHttp.CreateHandler();

        Assert.Multiple(() =>
        {
            Assert.That(connector.Handlers.Select(h => h.AllowAutoRedirect), Is.All.False);
            Assert.That(appliance.AllowAutoRedirect, Is.False);
        });
    }

    // "http://127.0.0.1.nip.io:8080" made the API call itself (guard on the name only).
    [Test]
    public async Task CreateHandler_WhenANameResolvesToLoopback_ShouldRefuseTheConnectionUnlessTheHostIsAllowed()
    {
        Task<IPAddress[]> Loopback(string host, CancellationToken ct) => Task.FromResult(new[] { IPAddress.Loopback });
        using var refused = new HttpMessageInvoker(ConnectorHttp.CreateHandler(() => "", Loopback));
        using var allowed = new HttpMessageInvoker(ConnectorHttp.CreateHandler(() => "boucle.test", Loopback));

        var guard = await Assert.ThrowsAsync<HttpRequestException>(() => refused.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://boucle.test:1/"), CancellationToken.None));
        var reached = await Assert.ThrowsAsync<HttpRequestException>(() => allowed.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://boucle.test:1/"), CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(guard!.Message, Does.Contain(Messages.Error_Outbound_Forbidden.Replace("{0}", "boucle.test", StringComparison.Ordinal)));
            Assert.That(reached!.InnerException, Is.InstanceOf<SocketException>(), "hôte permis : connexion tentée (port fermé)");
        });
    }
}
