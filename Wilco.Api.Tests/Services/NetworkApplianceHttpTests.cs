using System.Net;
using Microsoft.Extensions.Configuration;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>HTTP calls to firewalls and UniFi: any cut or timeout becomes a readable error, never a raw exception.</summary>
[TestFixture]
public sealed class NetworkApplianceHttpTests
{
    [Test]
    public async Task SendAsync_WhenTheHttpClientTimeoutElapses_ShouldSayTimeoutInsteadOfThrowingACancellation()
    {
        // Delay set beyond the HTTP client's 100 s (up to 120 s): it is the client that gives up, not the call's deadline.
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new TimedOutHandler()));
        var http = new NetworkApplianceHttp(factory, TimeProvider.System);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://fw.example/api");

        var error = await Assert.ThrowsAsync<ApplianceException>(() => http.SendAsync(request, "fw-test", false, TimeSpan.FromSeconds(120), CancellationToken.None));

        Assert.That(error!.Message, Does.Contain("fw-test").And.Contain("120"));
    }

    [Test]
    public void ClientFor_WhenTheAddressMustBeGuarded_ShouldNeverPickTheUnguardedClient()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NetworkApplianceHttp.ClientFor(false, false), Is.EqualTo(NetworkApplianceHttp.ClientName));
            Assert.That(NetworkApplianceHttp.ClientFor(true, false), Is.EqualTo(NetworkApplianceHttp.ClientName));
            Assert.That(NetworkApplianceHttp.ClientFor(false, true), Is.EqualTo(NetworkApplianceHttp.GuardedClientName));
            Assert.That(NetworkApplianceHttp.ClientFor(true, true), Is.EqualTo(NetworkApplianceHttp.GuardedInsecureClientName));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SendAsync_WhenAGuardedNameResolvesToLoopback_ShouldRefuseAtConnect(bool skipTls)
    {
        // DNS rebinding: the name passes input validation, then resolves to the loopback (here "localhost", resolved without network).
        using var handler = NetworkApplianceHttp.CreateGuardedHandler(skipTls);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(NetworkApplianceHttp.ClientFor(skipTls, true)).Returns(_ => new HttpClient(handler, false));
        var http = new NetworkApplianceHttp(factory, TimeProvider.System);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:9/api/http/routers");

        var error = await Assert.ThrowsAsync<ApplianceException>(() => http.SendAsync(request, "traefik-test", skipTls, TimeSpan.FromSeconds(10), CancellationToken.None, guardInDemo: true));

        Assert.That(error!.Message, Does.Contain("traefik-test").And.Contain("localhost"));
    }

    [Test]
    public void CreateGuardedHandler_Always_ShouldFollowNoRedirectAndUseNoProxy()
    {
        using var handler = (SocketsHttpHandler)NetworkApplianceHttp.CreateGuardedHandler(false);

        Assert.Multiple(() =>
        {
            Assert.That(handler.AllowAutoRedirect, Is.False);
            Assert.That(handler.UseProxy, Is.False);
            Assert.That(handler.UseCookies, Is.False);
            Assert.That(handler.ConnectCallback, Is.Not.Null);
        });
    }

    [TestCase("http://127.0.0.1:9/api/v2/status/ipsec/sas")]
    [TestCase("http://169.254.169.254/latest/meta-data")]
    [TestCase("http://localhost:9/proxy/network/integration/v1/sites")]
    public async Task SendAsync_WhenAFirewallOrUnifiReadTargetsALocalAddressOutsideDemo_ShouldRefuseAtConnect(string url)
    {
        // Read of a firewall or UniFi (without a guard requested by the caller): outside the demo, always the client with a rechecked address.
        using var guarded = NetworkApplianceHttp.CreateGuardedHandler(false);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(NetworkApplianceHttp.GuardedClientName).Returns(_ => new HttpClient(guarded, false));
        factory.CreateClient(NetworkApplianceHttp.ClientName).Returns(_ => new HttpClient(new OkHandler()));
        var http = new NetworkApplianceHttp(factory, TimeProvider.System, Configuration(null));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        var error = await Assert.ThrowsAsync<ApplianceException>(() => http.SendAsync(request, "fw-lyon", false, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.That(error!.Message, Does.Contain("fw-lyon"));
        factory.DidNotReceive().CreateClient(NetworkApplianceHttp.ClientName);
    }

    [Test]
    public async Task SendAsync_WhenAFirewallOrUnifiReadTargetsLoopbackInTheDemo_ShouldReachTheFakeAppliance()
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(NetworkApplianceHttp.ClientName).Returns(_ => new HttpClient(new OkHandler()));
        var http = new NetworkApplianceHttp(factory, TimeProvider.System, Configuration(AiExplainService.DemoEdition));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:8090/pfsense/api/v2/status/ipsec/sas");

        var reply = await http.SendAsync(request, "pfsense-lyon", false, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(reply.IsSuccess, Is.True);
            Assert.That(http.AllowsLocalAddresses, Is.True);
        });
        factory.DidNotReceive().CreateClient(NetworkApplianceHttp.GuardedClientName);
    }

    [Test]
    public async Task SendAsync_WhenTheReverseProxyAsksTheGuardInTheDemo_ShouldStillUseTheGuardedClient()
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new OkHandler()));
        var http = new NetworkApplianceHttp(factory, TimeProvider.System, Configuration(AiExplainService.DemoEdition));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://traefik.example.com:8090/traefik/api/http/routers");

        await http.SendAsync(request, "Traefik", false, TimeSpan.FromSeconds(10), CancellationToken.None, guardInDemo: true);

        factory.Received(1).CreateClient(NetworkApplianceHttp.GuardedClientName);
        factory.DidNotReceive().CreateClient(NetworkApplianceHttp.ClientName);
    }

    [Test]
    public void AllowsLocalAddresses_WhenTheEditionIsNotTheDemo_ShouldBeFalse()
    {
        var factory = Substitute.For<IHttpClientFactory>();

        Assert.Multiple(() =>
        {
            Assert.That(new NetworkApplianceHttp(factory, TimeProvider.System).AllowsLocalAddresses, Is.False);
            Assert.That(new NetworkApplianceHttp(factory, TimeProvider.System, Configuration(null)).AllowsLocalAddresses, Is.False);
            Assert.That(new NetworkApplianceHttp(factory, TimeProvider.System, Configuration("wilco")).AllowsLocalAddresses, Is.False);
        });
    }

    private static IConfiguration Configuration(string? edition) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ui:Edition"] = edition }).Build();

    private sealed class OkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
    }

    private sealed class TimedOutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.",
                new TimeoutException());
    }
}
