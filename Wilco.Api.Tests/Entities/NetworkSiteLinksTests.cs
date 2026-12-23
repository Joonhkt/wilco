using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Links between sites (NetworkSiteLinks) and VLAN block (NetworkVlanView) of the Network report.</summary>
[TestFixture]
public sealed class NetworkSiteLinksTests
{
    private static readonly NetworkSiteDto[] _Sites =
        [new() { Id = "metz", Name = "Metz" }, new() { Id = "paris", Name = "Paris" }, new() { Id = "lyon", Name = "Lyon" }];

    private static NetworkTunnelDto Tunnel(string a, string? b, NetworkTunnelStatus status, string bLabel = "") => new()
    {
        Record = new NetworkTunnelRecordDto { Id = $"{a}{b}", Name = $"{a}-{b ?? bLabel}", EndpointA = a, EndpointB = b ?? bLabel },
        EndpointALabel = a, EndpointBLabel = b ?? bLabel, DatacenterA = a, DatacenterB = b, Status = status
    };

    private static NetworkRouteSummaryDto Route(string from, string to, int reached, double? ms) => new()
    {
        FromId = from, Target = new NetworkRouteTarget($"10.0.0.{to.Length}", NetworkRouteTargetKind.Gateway, to, to), Nodes = 2, ReachedBy = reached, Ms = ms
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (0, 140, 200)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(0, 140, 200)),
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (298, 140, 200)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(298, 140, 200)),
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (422, 0, 200)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(422, 0, 200)),
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (60, 90, 200)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(60, 90, 200)),
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (0, 72, 17)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(0, 72, 17)),
            ("LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink (221, 72, 55)", () => LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(221, 72, 55)),
            ("LayoutScale_WhenWideBoxesOverlap_ShouldSpreadThemUntilTheyKeepTheirMargin", LayoutScale_WhenWideBoxesOverlap_ShouldSpreadThemUntilTheyKeepTheirMargin),
            ("Build_ShouldDrawTunnelsAndDirectLinksSideBySideProblemsFirst", Build_ShouldDrawTunnelsAndDirectLinksSideBySideProblemsFirst),
            ("VlanState_ShouldTellRunningUnreachableAndStopped", VlanState_ShouldTellRunningUnreachableAndStopped),
            ("Sites_ShouldAddATunnelEndThatIsNoDatacenterAsFirewallOnly", Sites_ShouldAddATunnelEndThatIsNoDatacenterAsFirewallOnly),
            ("LabelPlacements_WhenTheVisibleLinkIsTooShort_ShouldPutTheLabelsSideBySideAcross", LabelPlacements_WhenTheVisibleLinkIsTooShort_ShouldPutTheLabelsSideBySideAcross),
            ("""VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber ("31", new[] { 312 })""", () => VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber("31", new[] { 312 })),
            ("""VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber ("acme", new[] { 312 })""", () => VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber("acme", new[] { 312 })),
            ("""VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber ("172.23.20.", new[] { 20 })""", () => VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber("172.23.20.", new[] { 20 })),
            ("""VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber ("web-01", new[] { 312 })""", () => VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber("web-01", new[] { 312 })),
            ("""VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber ("", new[] { 10, 20, 312 })""", () => VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber("", new[] { 10, 20, 312 })),
            ("Build_WithoutAnyTunnel_ShouldLinkSitesByTheirPings", Build_WithoutAnyTunnel_ShouldLinkSitesByTheirPings),
            ("LabelPlacements_WithASingleLink_ShouldCenterItsLabel", LabelPlacements_WithASingleLink_ShouldCenterItsLabel),
            ("LayoutScale_WhenBoxesAlreadyFit_ShouldKeepTheDefaultSpread", LayoutScale_WhenBoxesAlreadyFit_ShouldKeepTheDefaultSpread),
            ("LayoutScale_WhenNothingCanFit_ShouldStopAtTheCap", LayoutScale_WhenNothingCanFit_ShouldStopAtTheCap));

        // Parallel links of the demo: Metz – Paris (vertical), Lyon – Paris (diagonal), two sites side by side (horizontal); visible room
        // between the sites wide (Reports diagram) or short (tile of the Reports home).
        void LabelPlacements_WhenLinksAreParallel_ShouldNeverOverlapNorLeaveTheVisibleLink(double dx, double dy, double room)
        {
            double[] widths = [58.4, 66.8, 50];
            const double shift = 16;
            var places = NetworkSiteLinks.LabelPlacements(dx, dy, widths, shift, room);

            var length = Math.Sqrt(dx * dx + dy * dy);
            var (ux, uy, nx, ny) = (dx / length, dy / length, -dy / length, dx / length);
            var centers = places.Select(p => (X: ux * p.Along + nx * p.Across, Y: uy * p.Along + ny * p.Across)).ToList();
            Assert.Multiple(() =>
            {
                // Along the link: each label in the visible part (across, they are all in the middle).
                for (var i = 0; i < places.Count && places.Any(p => p.Along != 0); i++)
                    Assert.That(Math.Abs(places[i].Along) + widths[i] / 2 * Math.Abs(ux) + 12 * Math.Abs(uy), Is.LessThanOrEqualTo(room),
                        $"étiquette {i} hors du lien visible");
                for (var i = 1; i < centers.Count; i++)
                {
                    var apart = Math.Abs(centers[i].X - centers[i - 1].X) >= (widths[i] + widths[i - 1]) / 2
                                || Math.Abs(centers[i].Y - centers[i - 1].Y) >= 24;
                    Assert.That(apart, Is.True, $"étiquettes {i - 1} et {i} superposées");
                }
            });
        }

        void LayoutScale_WhenWideBoxesOverlap_ShouldSpreadThemUntilTheyKeepTheirMargin()
        {
            // Five sites including long names, on the ellipse of the reports tile (rx 156, ry 51): they overlapped.
            var n = 5;
            double[] widths = [125, 136, 273, 92, 167];
            var boxes = Enumerable.Range(0, n)
                .Select(i => (X: 156 * Math.Cos(-Math.PI / 2 - Math.PI / n + 2 * Math.PI * i / n), Y: 51 * Math.Sin(-Math.PI / 2 - Math.PI / n + 2 * Math.PI * i / n), W: widths[i], H: 38.0))
                .ToList();

            var scale = NetworkSiteLinks.LayoutScale(boxes, [(0, 1, 52), (2, 4, 60), (3, 4, 60)], 12);

            Assert.Multiple(() =>
            {
                Assert.That(scale, Is.GreaterThan(1));
                for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                    Assert.That(Math.Abs((boxes[i].X - boxes[j].X) * scale) >= (boxes[i].W + boxes[j].W) / 2 + 12
                                || Math.Abs((boxes[i].Y - boxes[j].Y) * scale) >= (boxes[i].H + boxes[j].H) / 2 + 12, $"sites {i} et {j} se touchent");
            });
        }

        void Build_ShouldDrawTunnelsAndDirectLinksSideBySideProblemsFirst()
        {
            var report = new NetworkReportDto
            {
                Sites = _Sites,
                Tunnels = [Tunnel("metz", "paris", NetworkTunnelStatus.Up), Tunnel("paris", "lyon", NetworkTunnelStatus.Connecting)],
                Routes = [Route("metz", "paris", 2, 3.4), Route("paris", "metz", 1, 5), Route("metz", "lyon", 0, null)]
            };
            var links = NetworkSiteLinks.Build(report);
            Assert.That(links.Select(l => $"{l.FromId}-{l.ToId}:{l.Kind}:{l.State}:{l.Ms?.ToString(CultureInfo.InvariantCulture)}"), Is.EqualTo(new[]
            {
                "metz-lyon:Direct:Down:", "paris-lyon:Vpn:Negotiating:", "metz-paris:Vpn:Up:", "metz-paris:Direct:Up:3.4"
            }));
        }

        void VlanState_ShouldTellRunningUnreachableAndStopped()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NetworkVlanView.State(Guest("a", "172.23.12.11")), Is.EqualTo(VlanGuestState.Running));
                Assert.That(NetworkVlanView.State(Guest("b", null)), Is.EqualTo(VlanGuestState.Unreachable));
                Assert.That(NetworkVlanView.State(Guest("c", null, running: false)), Is.EqualTo(VlanGuestState.Stopped));
            });
        }

        void Sites_ShouldAddATunnelEndThatIsNoDatacenterAsFirewallOnly()
        {
            var report = new NetworkReportDto { Sites = _Sites, Tunnels = [Tunnel("metz", null, NetworkTunnelStatus.Down, "Bureau Nantes")] };
            Assert.Multiple(() =>
            {
                Assert.That(NetworkSiteLinks.Sites(report)[^1], Is.EqualTo(new SiteDto("tunnel:Bureau Nantes", "Bureau Nantes", true)));
                Assert.That(NetworkSiteLinks.Build(report).Single().ToId, Is.EqualTo("tunnel:Bureau Nantes"));
            });
        }

        void LabelPlacements_WhenTheVisibleLinkIsTooShort_ShouldPutTheLabelsSideBySideAcross()
        {
            var places = NetworkSiteLinks.LabelPlacements(0, 72, [58.4, 66.8], 14, 17);

            Assert.Multiple(() =>
            {
                Assert.That(places.Select(p => p.Along), Is.All.EqualTo(0));
                Assert.That(Math.Abs(places[1].Across - places[0].Across), Is.GreaterThanOrEqualTo((58.4 + 66.8) / 2));
            });
        }

        void VlanFilter_ShouldSearchByNumberNameNetworkIpAndVmByNumber(string query, int[] expected)
        {
            var vlans = new[]
            {
                Vlan(20, "dmz", Guest("dmz-01", "172.23.20.5")), Vlan(10, "lab"),
                Vlan(312, "client-acme", Guest("acme-web-01", null))
            };
            Assert.That(NetworkVlanView.Filter(vlans, query).Select(v => v.Tag), Is.EqualTo(expected.Cast<int?>()));
        }

        void Build_WithoutAnyTunnel_ShouldLinkSitesByTheirPings()
        {
            var report = new NetworkReportDto { Sites = _Sites, Routes = [Route("metz", "paris", 1, 4), Route("lyon", "paris", 0, null)] };
            Assert.That(NetworkSiteLinks.Build(report).Select(l => $"{l.FromId}-{l.ToId}:{l.Kind}:{l.State}"),
                Is.EqualTo(new[] { "paris-lyon:Ping:Down", "metz-paris:Ping:Up" }));
        }

        void LabelPlacements_WithASingleLink_ShouldCenterItsLabel() =>
            Assert.That(NetworkSiteLinks.LabelPlacements(100, 50, [40], 16, 0), Is.EqualTo(new[] { (0.0, 0.0) }));

        void LayoutScale_WhenBoxesAlreadyFit_ShouldKeepTheDefaultSpread() =>
            Assert.That(NetworkSiteLinks.LayoutScale([(-200, 0, 120, 38), (200, 0, 120, 38)], [(0, 1, 50)]), Is.EqualTo(1));

        void LayoutScale_WhenNothingCanFit_ShouldStopAtTheCap() =>
            Assert.That(NetworkSiteLinks.LayoutScale([(0, 0, 100, 38), (0, 0, 100, 38)], [], max: 3), Is.EqualTo(3));
    }

    private static NetworkVlanDto Vlan(int tag, string name, params NetworkGuestDto[] guests) =>
        new() { DatacenterId = "metz", Tag = tag, Name = name, Color = "#000000", Firewall = "", Network = $"172.23.{tag}.0/24", Guests = guests };

    private static NetworkGuestDto Guest(string name, string? ip, bool running = true) => new() { Name = name, Ip = ip, Running = running, Node = "pve1" };
}
