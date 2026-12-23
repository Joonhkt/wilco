using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Tiles of the Reports home (ReportTiles): DR capacity (worst case, host RAM), hosts to update, Ceph alerts, Network links and tunnels.</summary>
[TestFixture]
public sealed class ReportTilesTests
{
    private static NodeCapacityDto Node(string name, int unplaced = 0, int stay = 0) => new()
    {
        Node = name, Online = true, Unplaced = [.. Enumerable.Range(1, unplaced).Select(i => new CapacityGuestDto { VmId = i, Name = $"vm{i}" })],
        NotRelocatable = [.. Enumerable.Range(1, stay).Select(i => new CapacityGuestDto { VmId = 100 + i, Name = $"ct{i}" })]
    };

    private static CapacityReportDto Capacity(string dc, params NodeCapacityDto[] nodes) =>
        new() { Datacenter = new DatacenterRef(dc, dc, DatacenterProtection.Production), Nodes = nodes };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Ceph_ShouldCountAlertsOnlyWhenNotHealthyPoolsToApplyAndGaugesFullestFirst", Ceph_ShouldCountAlertsOnlyWhenNotHealthyPoolsToApplyAndGaugesFullestFirst),
            ("Ceph_WhenAnAlertIsIgnoredByHealth_ShouldNotCountIt", Ceph_WhenAnAlertIsIgnoredByHealth_ShouldNotCountIt),
            ("Network_ShouldDrawOneLinkPerTunnelWithItsState", Network_ShouldDrawOneLinkPerTunnelWithItsState),
            ("Network_WhenOneSiteAndNoTunnel_ShouldBeASingleSiteTile", Network_WhenOneSiteAndNoTunnel_ShouldBeASingleSiteTile),
            ("Updates_ShouldCountEachHostInOneBoxAndTheCountersShouldMakeTheTotal", Updates_ShouldCountEachHostInOneBoxAndTheCountersShouldMakeTheTotal),
            ("Vulnerabilities_WhenAMediumSoftwareIsAtRisk_ShouldCountItInTheBadgesToo", Vulnerabilities_WhenAMediumSoftwareIsAtRisk_ShouldCountItInTheBadgesToo),
            ("NoDatacenter_WhenNoneIsConfigured_ShouldSayNoDatacenterInsteadOfReading", NoDatacenter_WhenNoneIsConfigured_ShouldSayNoDatacenterInsteadOfReading),
            ("Capacity_WhenEveryHostCanFall_ShouldSayEverythingRestarts", Capacity_WhenEveryHostCanFall_ShouldSayEverythingRestarts),
            ("Capacity_WhenSomeVmsHaveNoRoom_ShouldNameTheWorstHostAndItsDatacenter", Capacity_WhenSomeVmsHaveNoRoom_ShouldNameTheWorstHostAndItsDatacenter),
            ("Capacity_WhenAHostIsOffline_ShouldGiveTheRamOfTheOnlineHostsLikeTheHome", Capacity_WhenAHostIsOffline_ShouldGiveTheRamOfTheOnlineHostsLikeTheHome),
            ("Capacity_ShouldGiveTheRamOfEveryHostByDatacenter", Capacity_ShouldGiveTheRamOfEveryHostByDatacenter),
            ("Capacity_ShouldGiveTheOverallRamOfEachDatacenter", Capacity_ShouldGiveTheOverallRamOfEachDatacenter),
            ("Capacity_WhenNothingIsReadYet_ShouldBeNull", Capacity_WhenNothingIsReadYet_ShouldBeNull));

        void Ceph_WhenAnAlertIsIgnoredByHealth_ShouldNotCountIt()
        {
            var dc = new DatacenterRef("lab", "Labo", DatacenterProtection.Production);
            CephReportDto[] reports =
            [
                new() { Datacenter = dc, Available = true, Health = "HEALTH_WARN", HealthChecks = ["BLUESTORE_SLOW_OP_ALERT : 9 osd(s) experiencing slow operations", "OSD_DOWN : 1 osds down"] }
            ];
            HealthDecisionDto[] decisions =
            [
                new()
                {
                    Id = 1, Scope = HealthIgnoreScope.Alert, Check = "ceph.bluestore_slow_op_alert", SectionId = "lab", Category = "Ceph", Title = "Disque lent", CreatedBy = "admin"
                }
            ];
            Assert.Multiple(() =>
            {
                Assert.That(ReportTiles.Ceph(reports, CephCapacityThresholds.Default)!.Alerts, Is.EqualTo(2));
                Assert.That(ReportTiles.Ceph(reports, CephCapacityThresholds.Default, decisions)!.Alerts, Is.EqualTo(1));
                Assert.That(ReportTiles.Ceph([reports[0] with { HealthChecks = [] }], CephCapacityThresholds.Default, decisions)!.Alerts, Is.EqualTo(1));
            });
        }

        void Ceph_ShouldCountAlertsOnlyWhenNotHealthyPoolsToApplyAndGaugesFullestFirst()
        {
            var dc = new DatacenterRef("metz", "Metz", DatacenterProtection.Production);
            CephReportDto[] reports =
            [
                new()
                {
                    Datacenter = dc, Available = true, Health = "HEALTH_OK", HealthChecks = ["ignorée"], Capacity = new CephCapacityDto { Total = 100, Used = 62 },
                    Pools =
                    [
                        new CephPoolDto { Name = "a", Advice = CephPgAdvice.Increase, PgNum = 64, RecommendedPg = 128 },
                        new CephPoolDto { Name = "b", Advice = CephPgAdvice.Decrease, Autoscale = "on", PgNum = 64, RecommendedPg = 32 }
                    ]
                },
                new()
                {
                    Datacenter = dc with { Name = "Paris" }, Available = true, Health = "HEALTH_WARN", HealthChecks = ["1 OSD down", "PG degraded"],
                    Capacity = new CephCapacityDto { Total = 100, Used = 84 }
                },
                new() { Datacenter = dc, Available = false }
            ];
            var tile = ReportTiles.Ceph(reports, CephCapacityThresholds.Default)!;
            Assert.Multiple(() =>
            {
                Assert.That((tile.Clusters, tile.Alerts, tile.PoolsToAdjust), Is.EqualTo((2, 2, 1)));
                Assert.That(tile.Gauges.Select(g => g.Name), Is.EqualTo(new[] { "Paris", "Metz" }));
                Assert.That((tile.Warning, tile.Critical), Is.EqualTo((CephCapacityThresholds.Default.Warning, CephCapacityThresholds.Default.Critical)));
            });
        }

        void Network_ShouldDrawOneLinkPerTunnelWithItsState()
        {
            var report = new NetworkReportDto
            {
                Sites = [new NetworkSiteDto { Id = "metz", Name = "Metz" }, new NetworkSiteDto { Id = "paris", Name = "Paris" }, new NetworkSiteDto { Id = "lyon", Name = "Lyon" }],
                Tunnels = [Tunnel("metz", "paris", NetworkTunnelStatus.Up), Tunnel("paris", "metz", NetworkTunnelStatus.Down), Tunnel("metz", "lyon", NetworkTunnelStatus.Up)]
            };
            var tile = ReportTiles.Network(report);
            Assert.Multiple(() =>
            {
                Assert.That(tile.Links.Select(l => $"{l.FromId}-{l.ToId}:{l.State}"), Is.EqualTo(new[] { "paris-metz:Down", "metz-paris:Up", "metz-lyon:Up" }));
                Assert.That((tile.Established, tile.Tunnels), Is.EqualTo((2, 3)));
            });
        }

        void Network_WhenOneSiteAndNoTunnel_ShouldBeASingleSiteTile()
        {
            var one = ReportTiles.Network(new NetworkReportDto { Sites = [new NetworkSiteDto { Id = "labo", Name = "Labo" }] });
            var two = ReportTiles.Network(new NetworkReportDto
            {
                Sites = [new NetworkSiteDto { Id = "metz", Name = "Metz" }, new NetworkSiteDto { Id = "paris", Name = "Paris" }],
                Tunnels = [Tunnel("metz", "paris", NetworkTunnelStatus.Up)]
            });

            Assert.Multiple(() =>
            {
                Assert.That(one.SingleSite, Is.True);
                Assert.That(two.SingleSite, Is.False);
            });
        }

        void Updates_ShouldCountEachHostInOneBoxAndTheCountersShouldMakeTheTotal()
        {
            IReadOnlyList<NodeUpdatesDto> metz =
            [
                new() { Node = "pve-node-11", Online = true, Packages = [new PackageUpdateDto { Package = "pve-manager" }], KernelUpdatePending = true },
                new() { Node = "pve-node-12", Online = true, RebootRequired = true },
                new() { Node = "pve-node-13", Online = true },
                new() { Node = "pve14", Online = false }
            ];
            IReadOnlyList<NodeUpdatesDto> paris = [new() { Node = "p1", Online = true, Packages = [new PackageUpdateDto { Package = "openssl", Security = true }] }];
            var tile = ReportTiles.Updates([metz, paris], 10)!;
            // The total counted the offline host, the 4 counters did not.
            Assert.That((tile.UpToDate, tile.ToUpdate, tile.Many, tile.Reboots, tile.HostsTotal), Is.EqualTo((1, 1, 1, 1, 4)));
        }

        void Vulnerabilities_WhenAMediumSoftwareIsAtRisk_ShouldCountItInTheBadgesToo()
        {
            SoftwareRisk[] risks = [SoftwareRisk.Critical, SoftwareRisk.Critical, SoftwareRisk.High, SoftwareRisk.Medium, SoftwareRisk.EndOfLife, SoftwareRisk.Low, SoftwareRisk.None];
            var (atRisk, critical, high, medium, endOfLife) = ReportTiles.Vulnerabilities([.. risks.Select(r => new VulnerableSoftwareDto { Risk = r })]);

            Assert.Multiple(() =>
            {
                Assert.That((atRisk, critical, high, medium, endOfLife), Is.EqualTo((5, 2, 1, 1, 1)));
                Assert.That(critical + high + medium + endOfLife, Is.EqualTo(atRisk), "les pastilles font le grand nombre (27 annoncés, 26 en pastilles)");
            });
        }

        void NoDatacenter_WhenNoneIsConfigured_ShouldSayNoDatacenterInsteadOfReading()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ReportTiles.NoDatacenter(new ReportsSummaryDto { Datacenters = 0 }), Is.True);
                Assert.That(ReportTiles.NoDatacenter(new ReportsSummaryDto { Datacenters = 1 }), Is.False);
                Assert.That(ReportTiles.NoDatacenter(null), Is.False);
            });
        }

        void Capacity_WhenEveryHostCanFall_ShouldSayEverythingRestarts()
        {
            var tile = ReportTiles.Capacity([Capacity("Metz", Node("pve-node-11"), Node("pve-node-12")), Capacity("Paris", Node("p1"))])!;
            Assert.Multiple(() =>
            {
                Assert.That(tile.Outcome, Is.EqualTo(CapacityTileOutcome.AllRestart));
            });
        }

        void Capacity_WhenSomeVmsHaveNoRoom_ShouldNameTheWorstHostAndItsDatacenter()
        {
            var tile = ReportTiles.Capacity([Capacity("Paris", Node("p1", stay: 3)), Capacity("Metz", Node("pve-node-12", unplaced: 1), Node("pve-node-13", unplaced: 2))])!;
            Assert.Multiple(() =>
            {
                Assert.That((tile.WorstNode, tile.WorstDatacenter), Is.EqualTo(("pve-node-13", "Metz")));
            });
        }

        void Capacity_WhenAHostIsOffline_ShouldGiveTheRamOfTheOnlineHostsLikeTheHome()
        {
            var up = Node("pve1") with { MemUsed = 30, MemTotal = 100 };
            var down = Node("pve2") with { Online = false, MemUsed = 0, MemTotal = 100 };

            var tile = ReportTiles.Capacity([Capacity("Lyon", up, down)])!;

            Assert.That(tile.Clusters[0].Ram, Is.EqualTo(0.3).Within(1e-9), "30 % comme l'accueil, pas 15 %");
        }

        void Capacity_ShouldGiveTheRamOfEveryHostByDatacenter()
        {
            var tile = ReportTiles.Capacity([Capacity("Metz", Node("pve-node-11") with { MemTotal = 100, MemUsed = 71 }, Node("pve-node-12") with { MemTotal = 100, MemUsed = 44 })])!;
            Assert.That(tile.Clusters.Single().Hosts.Select(h => $"{h.Node}:{Math.Round(h.Ram * 100)}"), Is.EqualTo(new[] { "pve-node-11:71", "pve-node-12:44" }));
        }

        void Capacity_ShouldGiveTheOverallRamOfEachDatacenter()
        {
            var tile = ReportTiles.Capacity([Capacity("Metz", Node("pve-node-11") with { MemTotal = 300, MemUsed = 240 }, Node("pve-node-12") with { MemTotal = 100, MemUsed = 20 })])!;
            Assert.That(Math.Round(tile.Clusters.Single().Ram * 100), Is.EqualTo(65));
        }

        void Capacity_WhenNothingIsReadYet_ShouldBeNull() => Assert.That(ReportTiles.Capacity([]), Is.Null);
    }

    private static NetworkTunnelDto Tunnel(string a, string b, NetworkTunnelStatus status) => new()
    {
        Record = new NetworkTunnelRecordDto { Id = $"{a}{b}", Name = $"{a}-{b}", EndpointA = a, EndpointB = b },
        EndpointALabel = a, EndpointBLabel = b, DatacenterA = a, DatacenterB = b, Status = status
    };
}
