using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Seen by" of the links: a limited account reads the firewalls of the links it sees, never the others nor the text of a failure.</summary>
[TestFixture]
public sealed class GuestLinkSourcesTests
{
    private readonly IAccessContext _Access = Substitute.For<IAccessContext>();

    private sealed class ReadFirewalls(IReadOnlyList<FirewallLinkState> latest) : IFirewallLinkReader
    {
        public IReadOnlyList<FirewallLinkState> Latest { get; } = latest;

        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class TwoVms : ILinkAddressBook
    {
        public Task<IReadOnlyDictionary<string, LinkVm>> BuildAsync(AccessScope? scope, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, LinkVm>>(new Dictionary<string, LinkVm>
            {
                ["192.0.2.10"] = new("a", 101, "app", true), ["192.0.2.11"] = new("a", 102, "db", true)
            });
    }

    private sealed class NoAddress : IWilcoAddress
    {
        public string? Current => null;

        public string? For(string datacenterId) => null;

        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private GuestLinksService Service()
    {
        var at = DateTimeOffset.UtcNow;
        var links = Substitute.For<IGuestLinkRepository>();
        links.GetAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns([(new LinkObservation("192.0.2.10", "", "192.0.2.11", "", 5432, LinkSource.Firewall, "FW vu"), at)]);
        var firewalls = new ReadFirewalls([
            new FirewallLinkState("1", "FW vu", at, 1, "192.0.2.1 ne répond pas", false), new FirewallLinkState("2", "FW caché", at, 0, "192.0.2.2 refuse", false)
        ]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(30);
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        var proxies = Substitute.For<IReverseProxyService>();
        proxies.GetReadingsAsync(Arg.Any<CancellationToken>()).Returns([]);
        return new GuestLinksService(links, Substitute.For<IGuestServicesService>(), Substitute.For<IInventoryService>(), new TwoVms(), firewalls, _Access, settings,
            new NoAddress(), Substitute.For<INetworkService>(), proxies, TimeProvider.System, NullLogger<GuestLinksService>.Instance);
    }

    [Test]
    public async Task GetAllAsync_WhenTheCallerIsLimited_ShouldNameOnlyTheFirewallsOfItsLinksWithoutTheirFailure()
    {
        _Access.Scope(Arg.Any<string>()).Returns(call => AccessScope.Of([new AccessGrant(call.Arg<string>(), ScopeType.Datacenter, "a", null)], call.Arg<string>()));

        var sources = (await Service().GetAllAsync(CancellationToken.None)).Sources.Where(s => s.Kind == LinkSource.Firewall).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(sources.Select(s => s.Name), Is.EqualTo(new[] { "FW vu" }));
            Assert.That(sources.Select(s => s.Problem), Is.All.Null);
        });
    }

    [Test]
    public async Task GetAllAsync_WhenTheCallerSeesEverything_ShouldNameEveryFirewallAndItsFailure()
    {
        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);

        var sources = (await Service().GetAllAsync(CancellationToken.None)).Sources.Where(s => s.Kind == LinkSource.Firewall).ToList();

        Assert.That(sources.Select(s => s.Problem), Is.EqualTo(new[] { "192.0.2.2 refuse", "192.0.2.1 ne répond pas" }));
    }
}
