using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Simulation of losing a node (Capacity and N+1 report): node shown, receivers, RAM gap, overcommit bars, amounts.</summary>
[TestFixture]
public sealed class CapacitySimulationTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Receivers_ShouldSumWhatEachOtherOnlineNodeReceives", Receivers_ShouldSumWhatEachOtherOnlineNodeReceives),
            ("Spread_ShouldCompareOnlineNodesOnly", Spread_ShouldCompareOnlineNodesOnly),
            ("Selected_WhenNothingIsRequested_ShouldShowTheWorstLossThenTheMostRamToRelocate", Selected_WhenNothingIsRequested_ShouldShowTheWorstLossThenTheMostRamToRelocate),
            ("""Bar_WhenCpu_ShouldFillUpToTwiceTheWarning (0.66, 0.0825, "usage-ok")""", () => Bar_WhenCpu_ShouldFillUpToTwiceTheWarning(0.66, 0.0825, "usage-ok")),
            ("""Bar_WhenCpu_ShouldFillUpToTwiceTheWarning (4, 0.5, "usage-warning")""", () => Bar_WhenCpu_ShouldFillUpToTwiceTheWarning(4, 0.5, "usage-warning")),
            ("""Bar_WhenCpu_ShouldFillUpToTwiceTheWarning (8, 1, "usage-critical")""", () => Bar_WhenCpu_ShouldFillUpToTwiceTheWarning(8, 1, "usage-critical")),
            ("""Bar_WhenCpu_ShouldFillUpToTwiceTheWarning (12, 1, "usage-critical")""", () => Bar_WhenCpu_ShouldFillUpToTwiceTheWarning(12, 1, "usage-critical")),
            ("Bar_WhenCriticalIsAboveTwiceTheWarning_ShouldScaleOnTheCritical", Bar_WhenCriticalIsAboveTwiceTheWarning_ShouldScaleOnTheCritical),
            ("RamBar_ShouldUseTheRamThresholds", RamBar_ShouldUseTheRamThresholds),
            ("""Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline ("n1", "n1")""", () => Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline("n1", "n1")),
            ("""Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline ("n4", "n2")""", () => Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline("n4", "n2")),
            ("""Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline ("inconnu", "n2")""", () => Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline("inconnu", "n2")),
            ("Selected_WhenNoNodeIsOnline_ShouldReturnNull", Selected_WhenNoNodeIsOnline_ShouldReturnNull),
            ("Threshold_ShouldBeOneHundredPercentMinusTheReserve", Threshold_ShouldBeOneHundredPercentMinusTheReserve),
            ("Bar_WhenCriticalIsBelowTheWarning_ShouldTurnRedAtTheWarning", Bar_WhenCriticalIsBelowTheWarning_ShouldTurnRedAtTheWarning),
            ("""Amount_ShouldGiveAShortAmount (0L, "0 o")""", () => Amount_ShouldGiveAShortAmount(0L, "0 o")),
            ("""Amount_ShouldGiveAShortAmount (58 * Gib, "58 Go")""", () => Amount_ShouldGiveAShortAmount(58 * Gib, "58 Go")),
            ("""Amount_ShouldGiveAShortAmount (5 * Gib / 2, "2,5 Go")""", () => Amount_ShouldGiveAShortAmount(5 * Gib / 2, "2,5 Go")),
            ("""Amount_ShouldGiveAShortAmount (2 * Gib, "2 Go")""", () => Amount_ShouldGiveAShortAmount(2 * Gib, "2 Go")),
            ("""Amount_ShouldGiveAShortAmount (1536L * Gib, "1,5 To")""", () => Amount_ShouldGiveAShortAmount(1536L * Gib, "1,5 To")),
            ("Ratio_ShouldGiveTwoDecimals", Ratio_ShouldGiveTwoDecimals));

        void Receivers_ShouldSumWhatEachOtherOnlineNodeReceives()
        {
            var lost = Node("n3", placements: [Placement(1, 28 * Gib, "n1"), Placement(2, 16 * Gib, "n1"), Placement(3, 32 * Gib, "n2"), Placement(4, 4 * Gib, null)]);
            var report = Report([Node("n1", used: 100 * Gib), Node("n2", used: 64 * Gib), lost, Node("n4", online: false)]);

            var receivers = CapacitySimulation.Receivers(report, lost);

            Assert.Multiple(() =>
            {
                Assert.That(receivers.Select(r => (r.Node, r.Received)), Is.EqualTo(new[] { ("n1", 44 * Gib), ("n2", 32 * Gib) }), "hors ligne et nœud perdu exclus");
                Assert.That(receivers[0].Guests.Select(g => g.VmId), Is.EqualTo(new[] { 1, 2 }));
                Assert.That(receivers[0].Before, Is.EqualTo(100.0 / 256).Within(1e-9));
                Assert.That(receivers[0].After, Is.EqualTo(144.0 / 256).Within(1e-9));
                Assert.That(CapacitySimulation.Unplaced(lost).Select(p => p.VmId), Is.EqualTo(new[] { 4 }));
                Assert.That(CapacitySimulation.ToRelocate(lost), Is.EqualTo(80 * Gib));
            });
        }

        void Spread_ShouldCompareOnlineNodesOnly()
        {
            var nodes = new[] { Node("n1", used: 64 * Gib), Node("n2", used: 192 * Gib), Node("n3", used: 0, online: false) };

            Assert.Multiple(() =>
            {
                Assert.That(CapacitySimulation.Spread(nodes), Is.EqualTo(0.5).Within(1e-9));
                Assert.That(CapacitySimulation.Spread([Node("n1", used: 64 * Gib)]), Is.Zero, "un seul nœud : pas d'écart");
                Assert.That(CapacitySimulation.RebalanceAdvised(Report(nodes) with { RamSpreadThresholdPoints = 10 }), Is.True);
                Assert.That(CapacitySimulation.RebalanceAdvised(Report(nodes) with { RamSpreadThresholdPoints = 50 }), Is.False, "au seuil : pas encore");
            });
        }

        void Selected_WhenNothingIsRequested_ShouldShowTheWorstLossThenTheMostRamToRelocate()
        {
            var nodes = new[]
            {
                Node("n1", verdict: NodeLossVerdict.Absorbed, placements: [Placement(1, 40 * Gib, "n2")]),
                Node("n2", verdict: NodeLossVerdict.Partial, placements: [Placement(2, 8 * Gib, "n1")]),
                Node("n3", verdict: NodeLossVerdict.Partial, placements: [Placement(3, 16 * Gib, "n1")]),
                Node("n4", online: false, verdict: NodeLossVerdict.QuorumLost)
            };

            Assert.That(CapacitySimulation.Selected(nodes, null)?.Node, Is.EqualTo("n3"), "hors ligne ignoré ; à verdict égal, le plus de RAM à reloger");
        }

        void Bar_WhenCpu_ShouldFillUpToTwiceTheWarning(double value, double fraction, string level)
        {
            var bar = CapacitySimulation.Bar(value, 4, 8);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Fraction, Is.EqualTo(fraction).Within(1e-9));
                Assert.That(bar.Marker, Is.EqualTo(0.5).Within(1e-9));
                Assert.That(bar.Level, Is.EqualTo(level));
            });
        }

        void Bar_WhenCriticalIsAboveTwiceTheWarning_ShouldScaleOnTheCritical()
        {
            var bar = CapacitySimulation.Bar(1, 1, 4);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Fraction, Is.EqualTo(0.25).Within(1e-9));
                Assert.That(bar.Marker, Is.EqualTo(0.25).Within(1e-9));
                Assert.That(bar.Level, Is.EqualTo("usage-warning"));
            });
        }

        void RamBar_ShouldUseTheRamThresholds()
        {
            var node = Node("n1") with { VramRunning = 148 * Gib, MemTotal = 256 * Gib };

            var bar = CapacitySimulation.RamBar(node, OvercommitThresholds.Default);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Fraction, Is.EqualTo(148.0 / 256 / 2).Within(1e-9));
                Assert.That(bar.Level, Is.EqualTo("usage-ok"));
            });
        }

        void Selected_WhenANodeIsRequested_ShouldKeepItOnlyIfOnline(string requested, string expected)
        {
            var nodes = new[]
            {
                Node("n1"), Node("n2", verdict: NodeLossVerdict.NotAbsorbed), Node("n4", online: false)
            };

            Assert.That(CapacitySimulation.Selected(nodes, requested)?.Node, Is.EqualTo(expected));
        }

        void Selected_WhenNoNodeIsOnline_ShouldReturnNull() =>
            Assert.That(CapacitySimulation.Selected([Node("n1", online: false)], null), Is.Null);

        void Threshold_ShouldBeOneHundredPercentMinusTheReserve() =>
            Assert.That(CapacitySimulation.Threshold(Report([]) with { ReservePercent = 10 }), Is.EqualTo(0.9).Within(1e-9));

        void Bar_WhenCriticalIsBelowTheWarning_ShouldTurnRedAtTheWarning() =>
            Assert.That(CapacitySimulation.Bar(1, 1, 0.5).Level, Is.EqualTo("usage-critical"));

        void Amount_ShouldGiveAShortAmount(long bytes, string expected) => Assert.That(CapacitySimulation.Amount(bytes), Is.EqualTo(expected));

        void Ratio_ShouldGiveTwoDecimals() => Assert.That(CapacitySimulation.Ratio(0.6612), Is.EqualTo("0,66 ×"));
    }

    private static CapacityPlacementDto Placement(int vmId, long mem, string? target, bool ha = true) =>
        new() { VmId = vmId, Name = $"vm-{vmId}", Mem = mem, Target = target, Ha = ha };

    private static NodeCapacityDto Node(string name, long used = 0, bool online = true, NodeLossVerdict verdict = NodeLossVerdict.Absorbed,
        IReadOnlyList<CapacityPlacementDto>? placements = null) =>
        new() { Node = name, Online = online, MemTotal = 256 * Gib, MemUsed = used, LossVerdict = verdict, Placements = placements ?? [] };

    private static CapacityReportDto Report(IReadOnlyList<NodeCapacityDto> nodes) =>
        new() { Datacenter = new DatacenterRef("dc", "dc", DatacenterProtection.Test), Nodes = nodes, ReservePercent = 10 };
}
