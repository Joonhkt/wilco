using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure report rules: Backups tile link, services of the Network report, external end of a tunnel, vulnerability without package, reading of the stats record.</summary>
[TestFixture]
public sealed class ReportRulesFixesTests
{
    [Test]
    public void TileLink_ShouldKeepTheClientQuery()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BackupsReportRules.TileLink("bkr-late", "acme"), Is.EqualTo("/reports/backups?client=acme#bkr-late"));
            Assert.That(BackupsReportRules.TileLink("bkr-runs", "acme,globex"), Is.EqualTo("/reports/backups?client=acme%2Cglobex#bkr-runs"));
            Assert.That(BackupsReportRules.TileLink("bkr-late", null), Is.EqualTo("/reports/backups#bkr-late"));
            Assert.That(BackupsReportRules.TileLink("bkr-late", ""), Is.EqualTo("/reports/backups#bkr-late"));
        });
    }

    [Test]
    public void NetworkListed_WhenServiceIsInternal_ShouldNotListOrCountIt()
    {
        var web = new GuestServiceDto { Port = 443, Name = "nginx" };
        var internalDb = new GuestServiceDto { Port = 3306, Name = "mysql", Internal = true };
        var datacenter = new DatacenterServicesDto
        {
            DatacenterId = "dc1",
            Guests =
            [
                new GuestServicesDto { VmId = 1, Name = "web", Services = [web, internalDb] },
                new GuestServicesDto { VmId = 2, Name = "docker", Services = [internalDb] },
                new GuestServicesDto { VmId = 3, Name = "broken", Error = "agent", Services = [web] }
            ]
        };

        var listed = GuestServiceRules.NetworkListed(datacenter);

        Assert.Multiple(() =>
        {
            Assert.That(listed.Select(g => g.VmId), Is.EqualTo(new[] { 1 }), "une VM qui n'a que des ports internes n'est pas listée, ni une VM illisible");
            Assert.That(listed[0].Services, Is.EqualTo(new[] { web }), "les ports internes des conteneurs ne sont pas des services joignables");
        });
    }

    [Test]
    public void Tunnel_WhenBothEndsExternal_ShouldAppearOnBothSites()
    {
        var tunnel = new NetworkTunnelDto
        {
            Record = new NetworkTunnelRecordDto { Id = "t1", Name = "a-b", EndpointA = "203.0.113.1", EndpointB = "198.51.100.2" },
            EndpointALabel = "Site A", EndpointBLabel = "Site B"
        };

        Assert.Multiple(() =>
        {
            Assert.That(NetworkSiteLinks.ExternalEnd(tunnel, NetworkSiteLinks.ExternalPrefix + "Site A"), Is.EqualTo("203.0.113.1"));
            Assert.That(NetworkSiteLinks.ExternalEnd(tunnel, NetworkSiteLinks.ExternalPrefix + "Site B"), Is.EqualTo("198.51.100.2"));
            Assert.That(NetworkSiteLinks.ExternalEnd(tunnel, NetworkSiteLinks.ExternalPrefix + "Site C"), Is.Null);
            Assert.That(NetworkSiteLinks.ExternalEnd(tunnel with { DatacenterA = "dc1" }, "dc1"), Is.Null, "un datacenter n'est pas une extrémité externe");
            Assert.That(NetworkSiteLinks.ExternalEnd(tunnel with { DatacenterA = "dc1" }, NetworkSiteLinks.ExternalPrefix + "Site B"), Is.EqualTo("198.51.100.2"));
        });
    }

    [Test]
    public void Resolve_WhenNoPackage_ShouldExplain()
    {
        var fixedOutside = new VulnerabilityDto { Id = "CVE-2026-0001", Fixed = "8.2.1" };
        var waiting = new VulnerabilityDto { Id = "CVE-2026-0002", State = VulnerabilityState.Waiting };
        var unknown = new VulnerabilityDto { Id = "CVE-2026-0003" };
        var package = new FixDto { Package = "openssl" };

        Assert.Multiple(() =>
        {
            Assert.That(VulnerabilityListRules.ResolveBlock(fixedOutside, null), Is.EqualTo(ResolveBlockReason.FixedOutsidePackages));
            Assert.That(VulnerabilityListRules.ResolveBlock(fixedOutside, package), Is.EqualTo(ResolveBlockReason.None));
            Assert.That(VulnerabilityListRules.ResolveBlock(waiting, null), Is.EqualTo(ResolveBlockReason.WaitingForDistribution));
            Assert.That(VulnerabilityListRules.ResolveBlock(unknown, null), Is.EqualTo(ResolveBlockReason.NoKnownFix));
            Assert.That(VulnerabilityListRules.ResolveBlock(new VulnerabilityDto { Id = "KB1", FixedBy = "KB5030" }, null), Is.EqualTo(ResolveBlockReason.None));
        });
    }

    [Test]
    public void Load_WhenDetailSaysOffline_ShouldReadDetailAgain()
    {
        Assert.Multiple(() =>
        {
            Assert.That(StatsRules.MustReadDetail(false, true), Is.True, "jamais lue");
            Assert.That(StatsRules.MustReadDetail(true, false), Is.True, "hors ligne ou arrêtée : relue à chaque lecture");
            Assert.That(StatsRules.MustReadDetail(true, true), Is.False, "lue et en marche : gardée");
        });
    }
}
