using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class UsagePeakTests
{
    private const double Gib = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Peak_WhenSamplesBeforeThePeriod_ShouldKeepTheHighestOfThePeriodOnly", Peak_WhenSamplesBeforeThePeriod_ShouldKeepTheHighestOfThePeriodOnly),
            ("OfGuest_WhenSinceIsGiven_ShouldKeepOnlyTheLaterPointsWhateverTheCaller", OfGuest_WhenSinceIsGiven_ShouldKeepOnlyTheLaterPointsWhateverTheCaller),
            ("Aggregate_ShouldSumTheSeriesPointByPointAndNotTheirPeaks", Aggregate_ShouldSumTheSeriesPointByPointAndNotTheirPeaks),
            ("Label_WhenHoursAndPeakGiven_ShouldReadMaxHoursAndPercent", Label_WhenHoursAndPeakGiven_ShouldReadMaxHoursAndPercent),
            ("Arc_WhenPeakAboveCurrent_ShouldDrawADottedArcThatStartsAtTheFill", Arc_WhenPeakAboveCurrent_ShouldDrawADottedArcThatStartsAtTheFill),
            ("Aggregate_WhenNoCommonInstantOrNoSeries_ShouldBeNull", Aggregate_WhenNoCommonInstantOrNoSeries_ShouldBeNull),
            ("Aggregate_WhenRamOfTwoNodes_ShouldWeightByCapacity", Aggregate_WhenRamOfTwoNodes_ShouldWeightByCapacity),
            ("Aggregate_WhenAConstantPartIsAdded_ShouldCountItAtEveryInstant", Aggregate_WhenAConstantPartIsAdded_ShouldCountItAtEveryInstant),
            ("Max_WhenSeriesIsEmptyOrBlank_ShouldBeNull", Max_WhenSeriesIsEmptyOrBlank_ShouldBeNull),
            ("Max_WhenSeriesHasGaps_ShouldIgnoreThem", Max_WhenSeriesHasGaps_ShouldIgnoreThem),
            ("Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful (0.0, 0.44, 0.44) : juste démarrée : le max suit la valeur actuelle", () => Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(0.0, 0.44, 0.44)),
            ("Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful (0.8, 0.44, 0.8) : pic plus haut gardé", () => Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(0.8, 0.44, 0.8)),
            ("Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful (0.0, null, null) : arrêtée depuis 24 h : rien", () => Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(0.0, null, null)),
            ("Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful (null, null, null)", () => Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(null, null, null)),
            ("Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful (1.3, 0.2, 1.0) : jamais au-delà de 100 %", () => Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(1.3, 0.2, 1.0)),
            ("ShownRead_WhenNoPeakRead_ShouldShowNothing (null, 0.37, null) : aucun max lu : le courant n'est pas un max", () => ShownRead_WhenNoPeakRead_ShouldShowNothing(null, 0.37, null)),
            ("ShownRead_WhenNoPeakRead_ShouldShowNothing (0.0, 0.44, 0.44) : max lu, juste démarrée", () => ShownRead_WhenNoPeakRead_ShouldShowNothing(0.0, 0.44, 0.44)),
            ("ShownRead_WhenNoPeakRead_ShouldShowNothing (0.8, 0.44, 0.8)", () => ShownRead_WhenNoPeakRead_ShouldShowNothing(0.8, 0.44, 0.8)),
            ("""BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst (0.2, "usage-progress")""", () => BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst(0.2, "usage-progress")),
            ("""BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst (0.75, "usage-warning")""", () => BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst(0.75, "usage-warning")),
            ("""BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst (0.95, "usage-critical")""", () => BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst(0.95, "usage-critical")),
            ("LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight (0.61, false)", () => LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight(0.61, false)),
            ("LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight (0.8, true)", () => LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight(0.8, true)),
            ("LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight (0.95, true)", () => LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight(0.95, true)),
            ("LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft (0.02, true)", () => LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft(0.02, true)),
            ("LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft (0.19, true)", () => LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft(0.19, true)),
            ("LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft (0.2, false)", () => LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft(0.2, false)),
            ("LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft (0.61, false)", () => LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft(0.61, false)),
            ("Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull (0.5, 0.5)", () => Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull(0.5, 0.5)),
            ("Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull (0.6, 0.4)", () => Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull(0.6, 0.4)),
            ("Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull (0.5, 0.503)", () => Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull(0.5, 0.503)),
            ("OfGuest_WhenRamCapacityIsUnknown_ShouldGiveNoRamPeak", OfGuest_WhenRamCapacityIsUnknown_ShouldGiveNoRamPeak),
            ("Peak_WhenNoHistory_ShouldBeNull", Peak_WhenNoHistory_ShouldBeNull));

        void Peak_WhenSamplesBeforeThePeriod_ShouldKeepTheHighestOfThePeriodOnly()
        {
            UsageSample[] samples =
            [
                new(100, 60 * Gib, 64 * Gib), // before the period: ignored
                new(200, 20 * Gib, 64 * Gib),
                new(300, 32 * Gib, 64 * Gib),
                new(400, null, 64 * Gib),
                new(500, 10 * Gib, 0)
            ];

            var peak = UsagePeak.Peak(samples, 200);

            Assert.Multiple(() =>
            {
                Assert.That(peak!.Fraction, Is.EqualTo(0.5));
                Assert.That(peak.Time, Is.EqualTo(300));
                Assert.That(peak.Used, Is.EqualTo(32 * Gib));
            });
        }

        void OfGuest_WhenSinceIsGiven_ShouldKeepOnlyTheLaterPointsWhateverTheCaller()
        {
            var now = DateTimeOffset.UtcNow;
            RrdPoint[] points =
            [
                new() { Time = now.AddHours(-30), Cpu = 0.9, MemUsed = 3 * Gib },
                new() { Time = now.AddHours(-2), Cpu = 0.4, MemUsed = 1 * Gib },
                new() { Time = now.AddHours(-1), Cpu = null, MemUsed = 2 * Gib }
            ];
            Assert.Multiple(() =>
            {
                Assert.That(UsagePeak.OfGuest(points, (long)(4 * Gib), UsagePeak.Since(now, 24)), Is.EqualTo(((double?)0.4, (double?)0.5)), "24 h : fiche VM, état du client et MCP");
                Assert.That(UsagePeak.OfGuest(points, (long)(4 * Gib), UsagePeak.Since(now, 48)), Is.EqualTo(((double?)0.9, (double?)0.75)));
                Assert.That(UsagePeak.Since(now, 0), Is.EqualTo(now.AddHours(-1)), "au moins 1 h");
            });
        }

        void Aggregate_ShouldSumTheSeriesPointByPointAndNotTheirPeaks()
        {
            // Two nodes whose peaks do not fall at the same moment: the sum of the peaks (100% + 100%) never happened.
            IReadOnlyList<UsageSample> big = [new(100, 48, 48), new(200, 12, 48), new(300, 48, 48)];
            IReadOnlyList<UsageSample> small = [new(100, 0, 16), new(200, 16, 16)];

            var peak = UsagePeak.Aggregate([big, small], 0);

            Assert.Multiple(() =>
            {
                // t=100: 48 / 64 = 0.75; t=200: 28 / 64; t=300 unknown to the small node, ignored.
                Assert.That(peak!.Fraction, Is.EqualTo(0.75));
                Assert.That(peak.Time, Is.EqualTo(100));
                Assert.That(peak.Used, Is.EqualTo(48));
                Assert.That(peak.Total, Is.EqualTo(64));
            });
        }

        void Label_WhenHoursAndPeakGiven_ShouldReadMaxHoursAndPercent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(UsagePeak.Label(24, 0.614), Is.EqualTo("max 24 h · 61 %"));
                Assert.That(UsagePeak.Title(12, 0.234, 0.614), Is.EqualTo("Actuel 23 % · max 12 h 61 %"));
                Assert.That(UsagePeak.Title(24, null, 0.5), Is.EqualTo("Actuel — · max 24 h 50 %"));
                Assert.That(UsagePeak.Suffix(24, 0.614, 0.2), Is.EqualTo(" · max 24 h 61 %"));
                Assert.That(UsagePeak.Suffix(24, null, 0.2), Is.Empty, "pas encore lu");
                Assert.That(UsagePeak.Suffix(24, 0.1, 0.2), Is.Empty, "jamais sous l'actuel : rien à ajouter");
                Assert.That(UsagePeak.Suffix(24, 0.652, 0.648), Is.Empty, "même pourcentage une fois arrondi");
                Assert.That(UsagePeak.Beyond(0.7, 0.648), Is.EqualTo(0.7));
            });
        }

        void Arc_WhenPeakAboveCurrent_ShouldDrawADottedArcThatStartsAtTheFill()
        {
            var arc = UsagePeak.Arc(0.2, 0.25, dash: 1, gap: 1.5);

            Assert.Multiple(() =>
            {
                Assert.That(arc!.Start, Is.EqualTo(20));
                Assert.That(arc.Length, Is.EqualTo(5).Within(1e-9));
                // 1 + 1.5 + 1 + 1.5 = 5: the last blank also covers the rest of the circle (95).
                Assert.That(arc.DashArray, Is.EqualTo("1 1.5 1 96.5"));
                Assert.That(arc.DashOffset, Is.EqualTo("-20"));
            });
        }

        void Aggregate_WhenNoCommonInstantOrNoSeries_ShouldBeNull()
        {
            IReadOnlyList<UsageSample> a = [new(100, 1, 2)];
            IReadOnlyList<UsageSample> b = [new(200, 1, 2)];

            Assert.Multiple(() =>
            {
                Assert.That(UsagePeak.Aggregate([a, b], 0), Is.Null);
                Assert.That(UsagePeak.Aggregate([], 0), Is.Null);
            });
        }

        void Aggregate_WhenRamOfTwoNodes_ShouldWeightByCapacity()
        {
            IReadOnlyList<UsageSample> big = [new(100, 32 * Gib, 128 * Gib), new(200, 64 * Gib, 128 * Gib)];
            IReadOnlyList<UsageSample> small = [new(100, 32 * Gib, 64 * Gib), new(200, 32 * Gib, 64 * Gib)];

            Assert.That(UsagePeak.Aggregate([big, small], 0)!.Fraction, Is.EqualTo(0.5));
        }

        void Aggregate_WhenAConstantPartIsAdded_ShouldCountItAtEveryInstant()
        {
            IReadOnlyList<UsageSample> nfs = [new(100, 10, 100), new(200, 50, 100)];

            var peak = UsagePeak.Aggregate([nfs], 0, (Used: 50, Total: 100));

            Assert.That(peak!.Fraction, Is.EqualTo(0.5));
        }

        void Max_WhenSeriesIsEmptyOrBlank_ShouldBeNull()
        {
            Assert.That(UsagePeak.Max([]), Is.Null);
            Assert.That(UsagePeak.Max([null, null]), Is.Null);
        }

        void Max_WhenSeriesHasGaps_ShouldIgnoreThem() =>
            Assert.That(UsagePeak.Max([0.2, null, 0.61, double.NaN, 0.4]), Is.EqualTo(0.61));

        void Shown_WhenCurrentIsAboveOrPeakIsZero_ShouldStayMeaningful(double? peak, double? current, double? expected) =>
            Assert.That(UsagePeak.Shown(peak, current), Is.EqualTo(expected));

        void ShownRead_WhenNoPeakRead_ShouldShowNothing(double? peak, double? current, double? expected) =>
            Assert.That(UsagePeak.ShownRead(peak, current), Is.EqualTo(expected));

        void BlueLevel_WhenLoadCrossesThresholds_ShouldStayBlueBelowTheFirst(double fraction, string expected) =>
            Assert.That(UsagePeak.BlueLevel(fraction), Is.EqualTo(expected));

        void LabelAtEnd_WhenPeakNearsTheEdge_ShouldAlignRight(double peak, bool expected) =>
            Assert.That(UsagePeak.LabelAtEnd(peak), Is.EqualTo(expected));

        void LabelAtStart_WhenPeakIsNearTheLeftEdge_ShouldAlignLeft(double peak, bool expected) =>
            Assert.That(UsagePeak.LabelAtStart(peak), Is.EqualTo(expected));

        void Arc_WhenPeakIsNotBeyondTheFill_ShouldBeNull(double current, double peak) =>
            Assert.That(UsagePeak.Arc(current, peak), Is.Null);

        void OfGuest_WhenRamCapacityIsUnknown_ShouldGiveNoRamPeak() =>
            Assert.That(UsagePeak.OfGuest([new RrdPoint { Cpu = 0.2, MemUsed = Gib }], 0, DateTimeOffset.MinValue), Is.EqualTo(((double?)0.2, (double?)null)));

        void Peak_WhenNoHistory_ShouldBeNull() => Assert.That(UsagePeak.Peak([], 0), Is.Null);
    }
}
