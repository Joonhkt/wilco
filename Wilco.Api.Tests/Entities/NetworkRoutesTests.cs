using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Hops of the Network report: reading of the "route" output (traceroute, mtr, tracepath, silent hops, fallback without a tool).</summary>
[TestFixture]
public sealed class NetworkRoutesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WithTracerouteOutput_ShouldReadTheDefaultRouteAndEachHop", Parse_WithTracerouteOutput_ShouldReadTheDefaultRouteAndEachHop),
            ("Hops_WithTracepathOutput_ShouldSkipTheLocalHostKeepTheFirstAnswerAndSilentHops", Hops_WithTracepathOutput_ShouldSkipTheLocalHostKeepTheFirstAnswerAndSilentHops),
            ("Hops_WithMtrReport_ShouldReadTheLastLatencyAndTreatUnknownHostsAsSilent", Hops_WithMtrReport_ShouldReadTheLastLatencyAndTreatUnknownHostsAsSilent),
            ("Parse_WhenNoTraceToolIsInstalled_ShouldKeepTheFirstHopFromTheRoutingTable", Parse_WhenNoTraceToolIsInstalled_ShouldKeepTheFirstHopFromTheRoutingTable),
            ("Parse_WhenTheOutputIsCut_ShouldKeepTheTraceInProgress", Parse_WhenTheOutputIsCut_ShouldKeepTheTraceInProgress),
            ("""Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency (" 2  10.0.0.1  1.204 ms 10.0.0.2  1.300 ms *", 2, "10.0.0.1", 1.204)""", () => Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency(" 2  10.0.0.1  1.204 ms 10.0.0.2  1.300 ms *", 2, "10.0.0.1", 1.204)),
            ("""Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency (" 5  * * *", 5, null, null)""", () => Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency(" 5  * * *", 5, null, null)),
            ("""Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency (" 3  router.example (10.9.0.1)  3.5 ms", 3, "10.9.0.1", 3.5)""", () => Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency(" 3  router.example (10.9.0.1)  3.5 ms", 3, "10.9.0.1", 3.5)),
            ("Parse_WhenTheOutputIsNotTheScripts_ShouldBeNull", Parse_WhenTheOutputIsNotTheScripts_ShouldBeNull),
            ("""RouteLine_ShouldReadTheGatewayAndDevice ("default via 172.21.3.1 dev vmbr0 proto kernel onlink", "172.21.3.1", "vmbr0", false)""", () => RouteLine_ShouldReadTheGatewayAndDevice("default via 172.21.3.1 dev vmbr0 proto kernel onlink", "172.21.3.1", "vmbr0", false)),
            ("""RouteLine_ShouldReadTheGatewayAndDevice ("172.21.3.20 dev vmbr0 src 172.21.3.11 uid 0", null, "vmbr0", false)""", () => RouteLine_ShouldReadTheGatewayAndDevice("172.21.3.20 dev vmbr0 src 172.21.3.11 uid 0", null, "vmbr0", false)),
            ("""RouteLine_ShouldReadTheGatewayAndDevice ("blackhole 10.9.0.0/16", null, null, true)""", () => RouteLine_ShouldReadTheGatewayAndDevice("blackhole 10.9.0.0/16", null, null, true)),
            ("""RouteLine_ShouldReadTheGatewayAndDevice ("", null, null, true)""", () => RouteLine_ShouldReadTheGatewayAndDevice("", null, null, true)),
            ("""Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop (" 4  fe80::1  1.0 ms")""", () => Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop(" 4  fe80::1  1.0 ms")),
            ("""Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop ("traceroute to 172.22.0.1 (172.22.0.1), 15 hops max, 60 byte packets")""", () => Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop("traceroute to 172.22.0.1 (172.22.0.1), 15 hops max, 60 byte packets")),
            ("""Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop ("     Resume: pmtu 1500 hops 3 back 3 ")""", () => Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop("     Resume: pmtu 1500 hops 3 back 3 ")),
            ("""Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop ("HOST: pve-01   Loss%   Snt   Last")""", () => Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop("HOST: pve-01   Loss%   Snt   Last")),
            ("""Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop ("")""", () => Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop("")));

        void Parse_WithTracerouteOutput_ShouldReadTheDefaultRouteAndEachHop()
        {
            const string output = """
                                  tool=traceroute
                                  default=default via 10.0.100.1 dev vmbr0 proto kernel onlink
                                  trace=172.22.0.1
                                  via=172.22.0.1 via 10.0.100.1 dev vmbr0 src 10.0.100.11 uid 0
                                  traceroute to 172.22.0.1 (172.22.0.1), 15 hops max, 60 byte packets
                                   1  10.0.100.1  0.412 ms
                                   2  172.16.1.1  1.900 ms
                                   3  *
                                   4  172.22.0.1  10.700 ms !H
                                  trace-end=172.22.0.1
                                  """;

            var reading = NetworkRoutes.Parse(output)!;

            var trace = reading.Traces.Single();
            Assert.Multiple(() =>
            {
                Assert.That(reading.Tool, Is.EqualTo("traceroute"));
                Assert.That(reading.DefaultGateway, Is.EqualTo("10.0.100.1"));
                Assert.That(reading.DefaultDevice, Is.EqualTo("vmbr0"));
                Assert.That(trace.Target, Is.EqualTo("172.22.0.1"));
                Assert.That(trace.Via, Is.EqualTo("10.0.100.1"));
                Assert.That(trace.Device, Is.EqualTo("vmbr0"));
                Assert.That(trace.Hops, Is.EqualTo(new[]
                {
                    new NetworkHopDto(1, "10.0.100.1", 0.412), new NetworkHopDto(2, "172.16.1.1", 1.9), new NetworkHopDto(3, null, null), new NetworkHopDto(4, "172.22.0.1", 10.7)
                }));
                Assert.That(trace.Reached, Is.True);
                Assert.That(trace.HopCount, Is.EqualTo(4));
                Assert.That(trace.Ms, Is.EqualTo(10.7));
            });
        }

        void Hops_WithTracepathOutput_ShouldSkipTheLocalHostKeepTheFirstAnswerAndSilentHops()
        {
            string[] lines =
            [
                " 1?: [LOCALHOST]                      pmtu 1500",
                " 1:  10.0.100.1                                              0.412ms ",
                " 1:  10.0.100.1                                              0.380ms ",
                " 2:  no reply",
                " 3:  172.22.0.1                                             12.104ms reached",
                "     Resume: pmtu 1500 hops 3 back 3 "
            ];

            Assert.That(NetworkRoutes.Hops(lines), Is.EqualTo(new[]
            {
                new NetworkHopDto(1, "10.0.100.1", 0.412), new NetworkHopDto(2, null, null), new NetworkHopDto(3, "172.22.0.1", 12.104)
            }));
        }

        void Hops_WithMtrReport_ShouldReadTheLastLatencyAndTreatUnknownHostsAsSilent()
        {
            string[] lines =
            [
                "Start: 2026-10-06T10:00:00+0200",
                "HOST: pve-node-03                 Loss%   Snt   Last   Avg  Best  Wrst StDev",
                "  1.|-- 10.0.100.1                   0.0%     1    0.4   0.4   0.4   0.4   0.0",
                "  2.|-- ???                       100.0     1    0.0   0.0   0.0   0.0   0.0",
                "  3.|-- 172.22.0.1                   0.0%     1   15.2  15.2  15.2  15.2   0.0"
            ];

            Assert.That(NetworkRoutes.Hops(lines), Is.EqualTo(new[]
            {
                new NetworkHopDto(1, "10.0.100.1", 0.4), new NetworkHopDto(2, null, null), new NetworkHopDto(3, "172.22.0.1", 15.2)
            }));
        }

        void Parse_WhenNoTraceToolIsInstalled_ShouldKeepTheFirstHopFromTheRoutingTable()
        {
            const string output = "tool=none\ndefault=default via 10.0.100.1 dev vmbr0\ntrace=10.0.100.20\nvia=10.0.100.20 dev vmbr0 src 10.0.100.11 uid 0\ntrace-end=10.0.100.20\n"
                                  + "trace=10.9.9.9\nvia=unreachable 10.9.9.9\ntrace-end=10.9.9.9\n";

            var reading = NetworkRoutes.Parse(output)!;

            Assert.Multiple(() =>
            {
                Assert.That(reading.Tool, Is.Null);
                Assert.That(reading.Traces[0], Has.Property(nameof(NetworkTraceDto.Via)).Null.And.Property(nameof(NetworkTraceDto.Device)).EqualTo("vmbr0")
                    .And.Property(nameof(NetworkTraceDto.NoRoute)).False.And.Property(nameof(NetworkTraceDto.Reached)).False);
                Assert.That(reading.Traces[1].NoRoute, Is.True, "aucune route vers la cible");
                Assert.That(reading.Traces.All(t => t.Hops.Count == 0 && t.HopCount is null), Is.True);
            });
        }

        void Parse_WhenTheOutputIsCut_ShouldKeepTheTraceInProgress()
        {
            const string output = "tool=traceroute\ntrace=172.22.0.1\nvia=172.22.0.1 via 10.0.100.1 dev vmbr0\n 1  10.0.100.1  0.4 ms\n 2  *\n";

            var trace = NetworkRoutes.Parse(output)!.Traces.Single();

            Assert.Multiple(() =>
            {
                Assert.That(trace.Hops, Has.Count.EqualTo(2));
                Assert.That(trace.Reached, Is.False);
                Assert.That(trace.HopCount, Is.Null);
            });
        }

        void Hop_WithTracerouteLines_ShouldTakeTheFirstIpv4AndItsLatency(string line, int index, string? ip, double? ms) =>
            Assert.That(NetworkRoutes.Hop(line), Is.EqualTo(new NetworkHopDto(index, ip, ms)));

        void Parse_WhenTheOutputIsNotTheScripts_ShouldBeNull() =>
            Assert.That(NetworkRoutes.Parse("commande refusée : route\n"), Is.Null);

        void RouteLine_ShouldReadTheGatewayAndDevice(string line, string? via, string? device, bool noRoute) =>
            Assert.That(NetworkRoutes.RouteLine(line), Is.EqualTo((via, device, noRoute)));

        void Hop_WithHeadersSummariesOrIpv6_ShouldNotBeAHop(string line) => Assert.That(NetworkRoutes.Hop(line), Is.Null);
    }
}
