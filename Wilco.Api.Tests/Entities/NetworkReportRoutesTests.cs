using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Hops of the Network report: targets of each datacenter (the others' gateways, PBS), paths attached to nodes and named,
///     summary of the shortest path for the diagram. Set: Paris (2 nodes, 172.21.3.1), Lyon (1 node, 10.30.0.1), pbs-paris (172.21.3.20).
/// </summary>
[TestFixture]
public sealed class NetworkReportRoutesTests
{
    private static NetworkHostFacts Node(string name, string cidr, string gateway, bool online = true) => new()
    {
        Name = name, Kind = NetworkHostKind.Node, Online = online, ManagementIp = cidr.Split('/')[0],
        Interfaces = [new NodeInterfaceDto { Name = "vmbr0", Type = "bridge", Active = true, Cidr = cidr, Gateway = gateway }]
    };

    private static readonly NetworkDatacenterFacts _Paris = new()
    {
        Id = "paris", Name = "Paris", Nodes = [Node("pve-01", "172.21.3.11/24", "172.21.3.1"), Node("pve-02", "172.21.3.12/24", "172.21.3.1")]
    };

    private static readonly NetworkDatacenterFacts _Lyon = new() { Id = "lyon", Name = "Lyon", Nodes = [Node("pve-lyon-01", "10.30.0.11/24", "10.30.0.1")] };

    private static readonly NetworkPbsFacts _Pbs = new()
    {
        Host = new NetworkHostFacts
        {
            Name = "pbs-paris", Kind = NetworkHostKind.Pbs, ServerId = "pbs1", ManagementIp = "pbs-paris.example",
            Interfaces = [new NodeInterfaceDto { Name = "eno1", Type = "eth", Active = true, Cidr = "172.21.3.20/24", Gateway = "172.21.3.1" }]
        }
    };

    private static NetworkTraceDto Trace(string target, params string?[] hops) => new()
    {
        Target = target, Hops = hops.Select((ip, i) => new NetworkHopDto(i + 1, ip, ip is null ? null : i + 1.5)).ToList(),
        Reached = hops.LastOrDefault() == target, HopCount = hops.LastOrDefault() == target ? hops.Length : null,
        Ms = hops.LastOrDefault() == target ? hops.Length + 0.5 : null
    };

    private static NetworkReportDto Report(params NetworkRoutesDto[] routes) => NetworkReport.Build(new NetworkReportInput
    {
        Datacenters = [_Paris, _Lyon], PbsServers = [_Pbs], Routes = routes, RoutesReadAt = DateTimeOffset.UnixEpoch
    });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WithRoutesOfSeveralNodes_ShouldSummarizeTheShortestPathAndHowManyNodesReachTheTarget", Build_WithRoutesOfSeveralNodes_ShouldSummarizeTheShortestPathAndHowManyNodesReachTheTarget),
            ("Build_WithRoutes_ShouldNameEachTraceOfANodeAndDropUnknownTargets", Build_WithRoutes_ShouldNameEachTraceOfANodeAndDropUnknownTargets),
            ("RouteTargets_ShouldBeTheOtherDatacentersGatewaysThenThePbsAddresses", RouteTargets_ShouldBeTheOtherDatacentersGatewaysThenThePbsAddresses),
            ("Build_WhenANodeIsNotRead_ShouldKeepItsReasonAndLeaveItOutOfTheSummary", Build_WhenANodeIsNotRead_ShouldKeepItsReasonAndLeaveItOutOfTheSummary),
            ("RouteTargets_ShouldKeepOnlyIpv4Targets", RouteTargets_ShouldKeepOnlyIpv4Targets));

        void Build_WithRoutesOfSeveralNodes_ShouldSummarizeTheShortestPathAndHowManyNodesReachTheTarget()
        {
            var report = Report(
                new NetworkRoutesDto { DatacenterId = "paris", Node = "pve-01", Traces = [Trace("10.30.0.1", "172.21.3.1", "172.16.0.1", null, "10.30.0.1")] },
                new NetworkRoutesDto { DatacenterId = "paris", Node = "pve-02", Traces = [Trace("10.30.0.1", "172.21.3.1", "172.16.0.1", "10.30.0.1")] },
                new NetworkRoutesDto { DatacenterId = "lyon", Node = "pve-lyon-01", Traces = [Trace("172.21.3.1", "10.30.0.1", null, null)] });

            var toLyon = report.Routes.Single(r => r is { FromId: "paris", Target.Ip: "10.30.0.1" });
            var toParis = report.Routes.Single(r => r is { FromId: "lyon", Target.Ip: "172.21.3.1" });
            Assert.Multiple(() =>
            {
                Assert.That(toLyon.HopCount, Is.EqualTo(3), "le plus court");
                Assert.That(toLyon.Node, Is.EqualTo("pve-02"));
                Assert.That((toLyon.Nodes, toLyon.ReachedBy), Is.EqualTo((2, 2)));
                Assert.That(toParis.HopCount, Is.Null, "aucun nœud ne l'atteint");
                Assert.That((toParis.Nodes, toParis.ReachedBy), Is.EqualTo((1, 0)));
                Assert.That(toParis.Hops, Has.Count.EqualTo(3), "chemin relevé gardé pour le survol");
                Assert.That(report.Routes.Any(r => r.Target.Kind == NetworkRouteTargetKind.Pbs), Is.False, "cible tracée par aucun nœud : rien sur le schéma");
            });
        }

        void Build_WithRoutes_ShouldNameEachTraceOfANodeAndDropUnknownTargets()
        {
            var report = Report(new NetworkRoutesDto
            {
                DatacenterId = "paris", Node = "pve-01", Tool = "traceroute",
                Traces = [Trace("10.30.0.1", "172.21.3.1", null, "10.30.0.1"), Trace("172.21.3.20", "172.21.3.20"), Trace("192.0.2.9", "172.21.3.1")]
            });

            var routes = report.Hosts.Single(h => h.Name == "pve-01").Routes!;
            Assert.Multiple(() =>
            {
                Assert.That(routes.Traces.Select(t => (t.TargetName, t.TargetKind, t.TargetDatacenterId)), Is.EqualTo(new (string?, NetworkRouteTargetKind?, string?)[]
                {
                    ("Lyon", NetworkRouteTargetKind.Gateway, "lyon"), ("pbs-paris", NetworkRouteTargetKind.Pbs, "paris")
                }), "une cible que le rapport ne connaît pas (plus) n'est pas montrée");
                Assert.That(report.Hosts.Single(h => h.Name == "pve-02").Routes, Is.Null, "pas encore relevé");
                Assert.That(report.Hosts.Single(h => h.Name == "pbs-paris").Routes, Is.Null, "relevés depuis les nœuds seulement");
                Assert.That(report.RoutesReadAt, Is.EqualTo(DateTimeOffset.UnixEpoch));
            });
        }

        void RouteTargets_ShouldBeTheOtherDatacentersGatewaysThenThePbsAddresses()
        {
            var targets = NetworkReport.RouteTargets([_Paris, _Lyon], [_Pbs]);

            Assert.Multiple(() =>
            {
                Assert.That(targets["paris"], Is.EqualTo(new[]
                {
                    new NetworkRouteTarget("10.30.0.1", NetworkRouteTargetKind.Gateway, "Lyon", "lyon"),
                    new NetworkRouteTarget("172.21.3.20", NetworkRouteTargetKind.Pbs, "pbs-paris", "paris")
                }), "jamais sa propre passerelle ; le PBS par son adresse IPv4, pas par son nom");
                Assert.That(targets["lyon"].Select(t => t.Ip), Is.EqualTo(new[] { "172.21.3.1", "172.21.3.20" }));
            });
        }

        void Build_WhenANodeIsNotRead_ShouldKeepItsReasonAndLeaveItOutOfTheSummary()
        {
            var report = Report(new NetworkRoutesDto { DatacenterId = "paris", Node = "pve-01", Error = "script trop ancien" });

            Assert.Multiple(() =>
            {
                Assert.That(report.Hosts.Single(h => h.Name == "pve-01").Routes!.Error, Is.EqualTo("script trop ancien"));
                Assert.That(report.Routes, Is.Empty);
            });
        }

        void RouteTargets_ShouldKeepOnlyIpv4Targets()
        {
            var v6 = _Lyon with { Nodes = [Node("pve-lyon-01", "fd00::11/64", "fd00::1")] };

            var targets = NetworkReport.RouteTargets([_Paris, v6], []);

            Assert.That(targets["paris"], Is.Empty, "le script n'accepte que des IPv4");
        }
    }
}
