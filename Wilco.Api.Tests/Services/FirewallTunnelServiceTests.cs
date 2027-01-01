using System.Net;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Reading the tunnels of several firewalls: an answer that cannot be used is the error of that firewall alone.</summary>
[TestFixture]
public sealed class FirewallTunnelServiceTests
{
    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // The first firewall counts more bytes than a 64-bit total can hold.
            var bytes = request.RequestUri!.Host == "198.51.100.1" ? long.MaxValue : 10;
            var body = request.RequestUri.AbsolutePath.EndsWith("/sas", StringComparison.Ordinal)
                ? $$"""{"data":[{"con_id":"con1","state":"ESTABLISHED","child_sas":[{"name":"a","state":"INSTALLED","bytes_in":{{bytes}}},{"name":"b","state":"INSTALLED","bytes_in":{{bytes}}}]}]}"""
                : """{"data":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static FirewallTarget Target(int n) =>
        new($"f{n}", $"Pare-feu {n}", $"198.51.100.{n}", FirewallKind.PfSense, FirewallAccessMode.Api, $"https://198.51.100.{n}", null, null, "cle", false, null);

    [Test]
    public async Task RefreshAsync_WhenTheCountersOfOneFirewallOverflow_ShouldStillReadTheOthers()
    {
        var store = new TargetsStore { Firewalls = [Target(1), Target(2)] };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Handler()));
        using var service = new FirewallTunnelService(store, new NetworkApplianceHttp(factory, TimeProvider.System), null!, null!,
            CatalogSettings.With((ReseauSettings.FirewallParallel, 2)), TimeProvider.System, NullLogger<FirewallTunnelService>.Instance);

        await service.RefreshAsync(CancellationToken.None);
        var (first, second) = (service.Latest.Single(r => r.FirewallId == "f1"), service.Latest.Single(r => r.FirewallId == "f2"));

        Assert.Multiple(() =>
        {
            Assert.That(first.Error, Is.Not.Null);
            Assert.That((second.Error, second.Tunnels.Single().BytesIn), Is.EqualTo(((string?)null, (long?)20)));
        });
    }
}
