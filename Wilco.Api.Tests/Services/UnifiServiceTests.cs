using System.Net;
using System.Text;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Reading a UniFi controller: client pages limited to the setting, never beyond.</summary>
[TestFixture]
public sealed class UnifiServiceTests
{
    private sealed class Handler(List<(int Offset, int Limit)> clientPages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var limit = int.TryParse(query["limit"], out var l) ? l : 0;
            var offset = int.TryParse(query["offset"], out var o) ? o : 0;
            string? body = null;
            if (path.EndsWith("/integration/v1/sites", StringComparison.Ordinal))
                body = """{"data":[{"id":"site1","internalReference":"default","name":"Default"}],"totalCount":1}""";
            else if (path.EndsWith("/clients", StringComparison.Ordinal))
            {
                clientPages.Add((offset, limit));
                var items = string.Join(',', Enumerable.Range(offset, limit).Select(i => $$"""{"id":"c{{i}}","name":"client{{i}}","type":"WIRED","ipAddress":"192.0.2.1"}"""));
                body = $$"""{"data":[{{items}}],"totalCount":10000,"offset":{{offset}},"limit":{{limit}}}""";
            }
            else if (path.EndsWith("/devices", StringComparison.Ordinal))
                body = """{"data":[],"totalCount":0}""";
            var response = body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            return Task.FromResult(response);
        }
    }

    private sealed class Store : INetworkAccessStore
    {
        public Task<IReadOnlyList<UnifiTarget>> GetUnifiTargetsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<UnifiTarget>>([new UnifiTarget("c1", "Controleur", "https://198.51.100.5", "default", "cle", false)]);

        public Task<IReadOnlyList<NetworkFirewallDto>> GetFirewallsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<FirewallTarget>> GetFirewallTargetsAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkFirewallDto?> SaveFirewallAsync(string? id, NetworkFirewallRequest request, string by, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkFirewallDto?> DeleteFirewallAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<NetworkUnifiControllerDto>> GetUnifiAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkUnifiControllerDto?> SaveUnifiAsync(string? id, NetworkUnifiRequest request, string by, CancellationToken ct) => throw new NotSupportedException();
        public Task<NetworkUnifiControllerDto?> DeleteUnifiAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }

    [TestCase(500)]
    [TestCase(300)]
    [TestCase(200)]
    public async Task Clients_ShouldNotReadMoreThanMax(int max)
    {
        var pages = new List<(int Offset, int Limit)>();
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Handler(pages)));
        using var service = new UnifiService(new Store(), new NetworkApplianceHttp(factory, TimeProvider.System), CatalogSettings.With((ReseauSettings.UnifiMaxClients, max)),
            TimeProvider.System, NullLogger<UnifiService>.Instance);

        await service.ReadNowAsync("c1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(pages, Is.Not.Empty);
            Assert.That(pages.Sum(p => p.Limit), Is.EqualTo(max), "autant de clients demandés que le réglage");
            Assert.That(pages.Max(p => p.Offset + p.Limit), Is.EqualTo(max));
        });
    }
}
