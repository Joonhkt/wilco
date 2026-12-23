using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RebalanceProjectionTests
{
    private const long Gib = 1L << 30;

    private static readonly NodeProjectionDto[] _Nodes =
    [
        new("pve1", 0.9, 0.7, 100 * Gib),
        new("pve2", 0.5, 0.6, 100 * Gib),
        new("pve3", 0.4, 0.5, 100 * Gib)
    ];

    private static readonly ToolMoveDto[] _Moves = [new(101, "web", "pve1", "pve2", 10 * Gib), new(102, "db", "pve1", "pve3", 10 * Gib)];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Toggle_ShouldExcludeANodeThenPutItBack", Toggle_ShouldExcludeANodeThenPutItBack),
            ("Apply_WhenEveryMoveIsChosen_ShouldMoveTheRamAndCountDeparturesAndArrivals", Apply_WhenEveryMoveIsChosen_ShouldMoveTheRamAndCountDeparturesAndArrivals),
            ("Apply_WhenAMoveIsUnchecked_ShouldLeaveItsRamWhereItIs", Apply_WhenAMoveIsUnchecked_ShouldLeaveItsRamWhereItIs),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.5, 80, 95, "ok")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.5, 80, 95, "ok")),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.85, 80, 95, "warn")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.85, 80, 95, "warn")),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.92, 80, 95, "warn")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.92, 80, 95, "warn")),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.95, 80, 95, "refused")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.95, 80, 95, "refused")),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.75, 70, 85, "warn")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.75, 70, 85, "warn")),
            ("""Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing (0.86, 70, 85, "refused")""", () => Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(0.86, 70, 85, "refused")),
            ("Apply_WhenANodeIsExcluded_ShouldKeepItsRamAndFlag", Apply_WhenANodeIsExcluded_ShouldKeepItsRamAndFlag),
            ("Apply_WhenCapacityIsUnknown_ShouldKeepTheProjectionOfTheApi", Apply_WhenCapacityIsUnknown_ShouldKeepTheProjectionOfTheApi),
            ("Spread_WhenNodesDiffer_ShouldBeTheGapBetweenTheMostAndLeastLoaded", Spread_WhenNodesDiffer_ShouldBeTheGapBetweenTheMostAndLeastLoaded));

        void Toggle_ShouldExcludeANodeThenPutItBack()
        {
            var once = RebalanceProjection.Toggle("", "pve2");
            var twice = RebalanceProjection.Toggle(RebalanceProjection.Toggle(once, "pve1"), "pve2");

            Assert.Multiple(() =>
            {
                Assert.That(once, Is.EqualTo("pve2"));
                Assert.That(RebalanceProjection.Toggle(once, "pve1"), Is.EqualTo("pve1,pve2"), "noms triés");
                Assert.That(twice, Is.EqualTo("pve1"));
                Assert.That(RebalanceProjection.Excluded(" pve1 , ,pve3"), Is.EquivalentTo(new[] { "pve1", "pve3" }));
            });
        }

        void Apply_WhenEveryMoveIsChosen_ShouldMoveTheRamAndCountDeparturesAndArrivals()
        {
            var nodes = RebalanceProjection.Apply(_Nodes, _Moves);

            Assert.Multiple(() =>
            {
                Assert.That(nodes[0].RamAfter, Is.EqualTo(0.7).Within(1e-9));
                Assert.That((nodes[0].Leaving, nodes[0].Arriving), Is.EqualTo((2, 0)));
                Assert.That(nodes[1].RamAfter, Is.EqualTo(0.6).Within(1e-9));
                Assert.That((nodes[2].Leaving, nodes[2].Arriving), Is.EqualTo((0, 1)));
            });
        }

        void Apply_WhenAMoveIsUnchecked_ShouldLeaveItsRamWhereItIs()
        {
            var nodes = RebalanceProjection.Apply(_Nodes, [_Moves[0]]);

            Assert.Multiple(() =>
            {
                Assert.That(nodes[0].RamAfter, Is.EqualTo(0.8).Within(1e-9));
                Assert.That(nodes[2].RamAfter, Is.EqualTo(0.4).Within(1e-9), "rien n'arrive sur pve3");
            });
        }

        // <summary>RAM thresholds of a node in Health (80 / 95 by default), plus 80 / 90 hard-coded.</summary>
        void Tone_WhenRamCrossesTheHealthThresholds_ShouldColourTheRing(double ram, int warning, int critical, string expected) =>
            Assert.Multiple(() =>
            {
                Assert.That(RebalanceProjection.Tone(ram, (warning, critical)), Is.EqualTo(expected));
                Assert.That(RebalanceProjection.BarLevel(ram, (warning, critical)),
                    Is.EqualTo(expected switch { "refused" => "usage-critical", "warn" => "usage-warning", _ => "legend-ram" }));
            });

        void Apply_WhenANodeIsExcluded_ShouldKeepItsRamAndFlag() =>
            Assert.That(RebalanceProjection.Apply([new NodeProjectionDto("pve9", 0.7, 0.7, 64 * Gib, true)], []).Single(),
                Is.EqualTo(new RebalanceNodeView("pve9", 0.7, 0.7, 0, 0, true, 64 * Gib)));

        void Apply_WhenCapacityIsUnknown_ShouldKeepTheProjectionOfTheApi() =>
            Assert.That(RebalanceProjection.Apply([new NodeProjectionDto("pve1", 0.9, 0.7)], []).Single().RamAfter, Is.EqualTo(0.7));

        void Spread_WhenNodesDiffer_ShouldBeTheGapBetweenTheMostAndLeastLoaded() =>
            Assert.That(RebalanceProjection.Spread([0.9, 0.5, 0.4]), Is.EqualTo(0.5).Within(1e-9));
    }
}
