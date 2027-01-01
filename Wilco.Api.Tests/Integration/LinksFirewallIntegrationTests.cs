using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Links view with firewall and reverse proxy, end to end against the fake Proxmox and the
///     fake Traefik: verdict of each link from the rules read (datacenter lists, macros, policy, VM without a firewall), links
///     published by the proxy, proxy box, sites cross-checked with the firewall of the target VM. Read-only.
/// </summary>
[TestFixture]
public sealed class LinksFirewallIntegrationTests
{
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [SetUp]
    public async Task SetUpAsync()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions { SmtpPort = -1 }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" }) { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakePveAsync(o => o with { LinksDemo = true });
        _Client = _Factory.CreateClient();
    }

    [TearDown]
    public async Task TearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    private async Task<LinksDto> ReadAsync(bool proxy)
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        await _Factory.Services.GetRequiredService<INetworkService>().RefreshAllAsync(CancellationToken.None);
        await _Factory.Services.GetRequiredService<IGuestServicesService>().RefreshAllAsync(onlyNew: false, CancellationToken.None);
        if (proxy)
        {
            using var saved = await _Client.PostAsJsonAsync("/api/reverse-proxies",
                new ReverseProxyRequest { Name = "Traefik", Kind = ReverseProxyKind.Traefik, Address = "http://traefik.example.com:8090/traefik" }, ApiFactory.Json);
            Assert.That(saved.IsSuccessStatusCode, Is.True, await saved.Content.ReadAsStringAsync());
        }

        return (await _Client.GetFromJsonAsync<ApiResponse<LinksDto>>("/api/service-links", ApiFactory.Json))!.Data!;
    }

    private static GuestLinkDto Link(LinksDto links, string from, string to, int port) =>
        links.Links.Single(l => l.From.Name == from && l.To.Name == to && l.Port == port);

    [Test]
    public async Task Links_WhenFirewallAndProxyAreRead_ShouldJudgeEachLinkAndShowWhatTheProxyPublishes()
    {
        var links = await ReadAsync(proxy: true);

        var forgejo = Link(links, "traefik-01", "forgejo-01", 3000);
        var terrakube = Link(links, "traefik-01", "terrakube-01", 3000);
        var blocked = Link(links, "forgejo-01", "redis-01", 6379);
        Assert.Multiple(() =>
        {
            Assert.That((forgejo.Firewall?.Verdict, forgejo.Firewall?.RulePos, forgejo.Firewall?.VmName), Is.EqualTo((LinkVerdict.Allowed, 1, "forgejo-01")),
                "tcp 3000 depuis +proxy, deuxième règle");
            Assert.That(forgejo.Firewall!.Rules[1].PeerDetail, Is.EqualTo("172.21.0.41 (traefik-01)"), "liste « proxy » du datacenter, VM nommée");
            Assert.That(forgejo.Published?.Site.Host, Is.EqualTo("forgejo.example.com"));
            Assert.That((terrakube.Firewall?.Verdict, terrakube.Firewall?.Reason), Is.EqualTo((LinkVerdict.NoRule, LinkVerdictReason.GuestOff)));
            Assert.That(terrakube.Published?.Site.Others, Has.Count.EqualTo(3), "api, dex, registry");
            Assert.That((blocked.Firewall?.Verdict, blocked.Firewall?.Reason), Is.EqualTo((LinkVerdict.Blocked, LinkVerdictReason.Policy)));
            Assert.That(blocked.Firewall!.Rules.Select(r => r.Match), Is.EqualTo(new[] { LinkRuleMatch.OtherPort, LinkRuleMatch.OtherSource }));
            Assert.That(Link(links, "nextcloud-01", "redis-01", 6379).Firewall?.Verdict, Is.EqualTo(LinkVerdict.Allowed), "règle « Nextcloud seul »");
            Assert.That(Link(links, "nextcloud-01", "db-01", 5432).Firewall?.Verdict, Is.EqualTo(LinkVerdict.Allowed), "macro PostgreSQL depuis +apps");
            Assert.That(Link(links, "forgejo-01", "db-01", 5432).Published, Is.Null, "lien interne, pas publié");
            Assert.That(links.Proxies.Select(p => (p.Key, p.Name)), Is.EqualTo(new[] { (forgejo.From.Key, "Traefik") }));
            // Another class may add a site to the same fake proxy meanwhile.
            Assert.That(links.Proxies[0].Sites, Is.GreaterThanOrEqualTo(4));
            Assert.That(links.Sites.Select(s => s.Site.Host),
                Is.EquivalentTo(new[] { "forgejo.example.com", "nextcloud.example.com", "terrakube.example.com", "uptime.example.net" }));
            Assert.That(links.Sites.Single(s => s.Site.Host == "uptime.example.net").Firewall?.Verdict, Is.EqualTo(LinkVerdict.Allowed));
            Assert.That(links.Sources.Single(s => s.Kind == LinkSource.ProxmoxFirewall) is { Count: >= 7, NeedsRight: false, Missing: false }, Is.True, "les sept VM du scénario et celles des autres liens");
            Assert.That(links.Sources.Single(s => s.Kind == LinkSource.ReverseProxy) is { Name: "Traefik", Count: 4, Missing: false }, Is.True);
        });
    }

    [Test]
    public async Task Links_WhenNoProxyIsDeclared_ShouldSayItAndKeepTheFirewall()
    {
        var links = await ReadAsync(proxy: false);

        Assert.Multiple(() =>
        {
            Assert.That(links.Sources.Single(s => s.Kind == LinkSource.ReverseProxy).Missing, Is.True, "« Reverse proxy · aucun déclaré »");
            Assert.That(links.Sites, Is.Empty);
            Assert.That(links.Links.All(l => l.Published is null), Is.True);
            Assert.That(Link(links, "traefik-01", "forgejo-01", 3000).Firewall?.Verdict, Is.EqualTo(LinkVerdict.Allowed), "l'autre moitié fonctionne");
        });
    }
}
