using Wilco.Connecteur.Proxmox;
using System.Net;
using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Per-call timeout: the default cuts off a slow response, a heavy read can ask for more.</summary>
[TestFixture]
public sealed class ProxmoxClientTimeoutTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("GetAsync_WhenSlowerThanDefaultTimeout_ShouldFailAsTimeout", GetAsync_WhenSlowerThanDefaultTimeout_ShouldFailAsTimeout),
            ("GetAsync_WhenCallTimeoutIsLonger_ShouldWaitForSlowListing", GetAsync_WhenCallTimeoutIsLonger_ShouldWaitForSlowListing));

        async Task GetAsync_WhenSlowerThanDefaultTimeout_ShouldFailAsTimeout()
        {
            using var http = Http(TimeSpan.FromMilliseconds(400));
            var client = Client(http, TimeSpan.FromMilliseconds(100));

            var error = await Assert.ThrowsAsync<ProxmoxApiException>(async () => await client.GetAsync<List<string>>("storage"));
            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.ProxmoxUnreachable));
        }

        async Task GetAsync_WhenCallTimeoutIsLonger_ShouldWaitForSlowListing()
        {
            using var http = Http(TimeSpan.FromMilliseconds(300));
            var client = Client(http, TimeSpan.FromMilliseconds(100));

            var data = await client.GetAsync<List<string>>("storage", null, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(data, Is.EqualTo(new[] { "ok" }));
        }
    }

    private static ProxmoxClient Client(HttpClient http, TimeSpan timeout) =>
        DirectProxmox.Client(new ProxmoxConnection
        {
            DatacenterId = "dc", DatacenterName = "dc", ApiUrl = "http://pve.test:8006", TokenId = "a@pve!b", TokenSecret = "s", VerifyTls = true
        }, http, new EntryFailover(["http://pve.test:8006"], TimeProvider.System), (_, _) => Task.CompletedTask, NullLogger.Instance, timeout);

    private static HttpClient Http(TimeSpan delay) =>
        new(new SlowHandler(delay)) { BaseAddress = new Uri("http://pve.test:8006/api2/json/"), Timeout = Timeout.InfiniteTimeSpan };

    private sealed class SlowHandler(TimeSpan delay) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":["ok"]}""") };
        }
    }
}
