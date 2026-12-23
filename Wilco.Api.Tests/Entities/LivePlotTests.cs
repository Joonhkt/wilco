using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Live curves: round scale, SVG path (points, gaps, window) and series built from the readings.</summary>
[TestFixture]
public sealed class LivePlotTests
{
    private static readonly DateTimeOffset _End = new(2026, 10, 23, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Nice_WhenGivenAValue_ShouldRoundUpToARoundStep", Nice_WhenGivenAValue_ShouldRoundUpToARoundStep),
            ("DownSince_WhenTheLastSamplesAreUnreachable_ShouldGiveTheFirstOfThem", DownSince_WhenTheLastSamplesAreUnreachable_ShouldGiveTheFirstOfThem),
            ("ClusterCpu_WhenThreadsAreKnown_ShouldWeightEachNode", ClusterCpu_WhenThreadsAreKnown_ShouldWeightEachNode),
            ("Trace_WhenPointsSpanTheWindow_ShouldPlaceThemByTimeAndValue", Trace_WhenPointsSpanTheWindow_ShouldPlaceThemByTimeAndValue),
            ("Trace_WhenAValueIsMissing_ShouldBreakTheLine", Trace_WhenAValueIsMissing_ShouldBreakTheLine),
            ("ClusterMemory_WhenNodesAreRead_ShouldDivideTheirSums", ClusterMemory_WhenNodesAreRead_ShouldDivideTheirSums),
            ("Maximum_WhenSeriesHaveEmptyPoints_ShouldIgnoreThemAndTakeTheHighestOfBoth", Maximum_WhenSeriesHaveEmptyPoints_ShouldIgnoreThemAndTakeTheHighestOfBoth),
            ("NetworkRate_WhenTheLiveReadingIsMissing_ShouldFallBackOnTheLastHistoryPoint", NetworkRate_WhenTheLiveReadingIsMissing_ShouldFallBackOnTheLastHistoryPoint),
            ("NetworkRate_WhenTheLiveReadingIsZero_ShouldShowTheSameRateAsTheActivityBlock", NetworkRate_WhenTheLiveReadingIsZero_ShouldShowTheSameRateAsTheActivityBlock),
            ("NetworkFigures_WhenTheLegendIsShown_ShouldAddUpToTheBigFigure", NetworkFigures_WhenTheLegendIsShown_ShouldAddUpToTheBigFigure),
            ("Trace_WhenAPointIsOutsideTheWindowOrAboveTheTop_ShouldDropOrClampIt", Trace_WhenAPointIsOutsideTheWindowOrAboveTheTop_ShouldDropOrClampIt),
            ("Node_WhenASampleIsUnreachable_ShouldLeaveAGap", Node_WhenASampleIsUnreachable_ShouldLeaveAGap),
            ("Shown_WhenPointsAreGiven_ShouldMatchTheTracedOnes", Shown_WhenPointsAreGiven_ShouldMatchTheTracedOnes),
            ("Top_WhenACeilingIsGiven_ShouldKeepIt", Top_WhenACeilingIsGiven_ShouldKeepIt),
            ("Top_WhenNoValueIsPositive_ShouldBeOne", Top_WhenNoValueIsPositive_ShouldBeOne),
            ("Top_WhenValuesAreGiven_ShouldRoundTheirMaximum", Top_WhenValuesAreGiven_ShouldRoundTheirMaximum),
            ("Trace_WhenNothingIsShown_ShouldBeEmpty", Trace_WhenNothingIsShown_ShouldBeEmpty),
            ("End_WhenThereIsNoSample_ShouldBeNow", End_WhenThereIsNoSample_ShouldBeNow),
            ("GridLabels_WhenTheScaleChanges_ShouldGiveTheValueOfEachDashedLine", GridLabels_WhenTheScaleChanges_ShouldGiveTheValueOfEachDashedLine),
            ("MaxLabelPlacement_WhenTheCurveEndsHigh_ShouldMoveTheLabelToTheLeftAndNeverOverlapTheCurve", MaxLabelPlacement_WhenTheCurveEndsHigh_ShouldMoveTheLabelToTheLeftAndNeverOverlapTheCurve));

        void GridLabels_WhenTheScaleChanges_ShouldGiveTheValueOfEachDashedLine()
        {
            var percent = LivePlot.GridLabels(1, LiveFormat.Percent);
            Assert.That(percent.Select(l => l.FromTop), Is.EqualTo(new[] { 0.0, 0.5 }), "top line then middle line");
            Assert.That(percent[0].Text, Is.EqualTo(LiveFormat.Percent(1)), "top = whole scale");
            Assert.That(percent[1].Text, Is.EqualTo(LiveFormat.Percent(0.5)), "middle = half the scale");
            var rate = LivePlot.GridLabels(100 * 1024 * 1024, LiveFormat.Rate);
            Assert.That(rate[0].Text, Is.EqualTo(LiveFormat.Rate(100 * 1024 * 1024)));
            Assert.That(rate[1].Text, Is.EqualTo(LiveFormat.Rate(50 * 1024 * 1024)), "scale-aware: half of a 100 Mo/s top");
            Assert.That(LivePlot.GridLabels(1, LiveFormat.Iops)[1].Text, Does.Not.StartWith("0 ").And.Contain("5"), "top of 1 IOPS: middle line says 0,5, never 0");
            Assert.That(LivePlot.GridLabels(1, LiveFormat.Rate)[1].Text, Does.Not.StartWith("0 ").And.Contain("5"), "top of 1 o/s: middle line says 0,5, never 0");
            Assert.That(LivePlot.LabelBelow(0), Is.True, "line close to the top: label below");
            Assert.That(LivePlot.LabelBelow(0.5), Is.False, "line lower down: label above");
        }

        void MaxLabelPlacement_WhenTheCurveEndsHigh_ShouldMoveTheLabelToTheLeftAndNeverOverlapTheCurve()
        {
            double[] lowEnd = [0.1, 0.2, 1, 0.3, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1];
            double[] highEnd = [0.1, 0.1, 0.1, 0.1, 0.2, 0.3, 0.6, 0.9, 0.95, 1];
            double[] highBothEnds = [1, 0.9, 0.1, 0.1, 0.1, 0.1, 0.1, 0.1, 0.9, 1];
            Assert.That(LivePlot.MaxLabelPlacement(lowEnd, null, 2), Is.EqualTo((false, false)), "peak mid-height: above the line, right");
            Assert.That(LivePlot.MaxLabelPlacement([0.5, 0.5, 0.5, 0.5], null, 1), Is.EqualTo((false, false)), "flat curve at half the scale");
            Assert.That(LivePlot.MaxLabelPlacement(lowEnd, null, 1), Is.EqualTo((true, false)), "peak on the top line, curve low at the right edge: below the line, right");
            Assert.That(LivePlot.MaxLabelPlacement(highEnd, null, 1), Is.EqualTo((true, true)), "high end: below the line, left");
            Assert.That(LivePlot.MaxLabelPlacement(highBothEnds, null, 1), Is.EqualTo((true, false)), "high at both ends: right (no free side)");
            Assert.That(LivePlot.MaxLabelPlacement([], null, 1), Is.EqualTo((false, false)), "no value");
        }

        void Nice_WhenGivenAValue_ShouldRoundUpToARoundStep()
        {
            (double value, double expected)[] table =
            [
                (0.7, 1),
                (1, 1),
                (180, 200),
                (250, 250),
                (2100, 2500),
                (3100, 4000),
                (4600, 5000),
                (7000, 10000),
                (0.012, 0.02),
            ];
            var fautes = new List<string>();
            foreach (var (value, expected) in table)
                try { Nice_WhenGivenAValue_ShouldRoundUpToARoundStepCas(value, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({value}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void DownSince_WhenTheLastSamplesAreUnreachable_ShouldGiveTheFirstOfThem()
        {
            var samples = new[]
            {
                Sample(_End.AddSeconds(-9), 0.2), new LiveSampleDto { DatacenterId = "dc", At = _End.AddSeconds(-6), Reachable = false },
                new LiveSampleDto { DatacenterId = "dc", At = _End, Reachable = false }
            };

            Assert.Multiple(() =>
            {
                Assert.That(LivePlot.DownSince(samples), Is.EqualTo(_End.AddSeconds(-6)));
                Assert.That(LivePlot.End(samples, _End.AddMinutes(1)), Is.EqualTo(_End.AddSeconds(-6)));
                Assert.That(LivePlot.DownSince([.. samples, Sample(_End.AddSeconds(3), 0.3)]), Is.Null);
            });
        }

        void ClusterCpu_WhenThreadsAreKnown_ShouldWeightEachNode()
        {
            var sample = new LiveSampleDto
            {
                DatacenterId = "dc", At = _End,
                Nodes = [new LiveNodePoint("a", new LiveMeasures { Cpu = 0.9 }), new LiveNodePoint("b", new LiveMeasures { Cpu = 0.1 })]
            };

            Assert.Multiple(() =>
            {
                Assert.That(LivePlot.ClusterCpu([sample])[0].Value, Is.EqualTo(0.5).Within(1e-9));
                Assert.That(LivePlot.ClusterCpu([sample], new Dictionary<string, int> { ["a"] = 48, ["b"] = 16 })[0].Value, Is.EqualTo(0.7).Within(1e-9));
            });
        }

        void Trace_WhenPointsSpanTheWindow_ShouldPlaceThemByTimeAndValue()
        {
            // 5 min window, 100 × 22 frame: 0% at the bottom (y = 21), 100% at the top (y = 1), the middle at x = 50.
            LivePoint[] points = [new(_End.AddMinutes(-5), 0), new(_End.AddMinutes(-2.5), 0.5), new(_End, 1)];

            var trace = LivePlot.Trace(points, _End, TimeSpan.FromMinutes(5), 1, 100, 22);

            Assert.Multiple(() =>
            {
                Assert.That(trace.Line, Is.EqualTo("M0,21 L50,11 L100,1"));
                Assert.That(trace.Area, Is.EqualTo("M0,22 L0,21 L50,11 L100,1 L100,22 Z"));
                Assert.That(trace.Xs, Is.EqualTo(new[] { 0d, 50d, 100d }));
            });
        }

        void Trace_WhenAValueIsMissing_ShouldBreakTheLine()
        {
            LivePoint[] points = [new(_End.AddMinutes(-4), 0.5), new(_End.AddMinutes(-3), 0.5), new(_End.AddMinutes(-2), null), new(_End.AddMinutes(-1), 0.5), new(_End, 0.5)];

            var trace = LivePlot.Trace(points, _End, TimeSpan.FromMinutes(5), 1, 100, 22);

            Assert.Multiple(() =>
            {
                Assert.That(trace.Line, Is.EqualTo("M20,11 L40,11 M80,11 L100,11"));
                Assert.That(trace.Xs, Has.Count.EqualTo(4));
            });
        }

        void ClusterMemory_WhenNodesAreRead_ShouldDivideTheirSums()
        {
            var sample = new LiveSampleDto
            {
                DatacenterId = "dc", At = _End,
                Nodes = [new LiveNodePoint("a", new LiveMeasures { MemUsed = 30, MemTotal = 100 }), new LiveNodePoint("b", new LiveMeasures { MemUsed = 10, MemTotal = 100 })]
            };

            Assert.That(LivePlot.ClusterMemory([sample])[0].Value, Is.EqualTo(0.2).Within(1e-9));
        }

        void Maximum_WhenSeriesHaveEmptyPoints_ShouldIgnoreThemAndTakeTheHighestOfBoth()
        {
            Assert.That(LivePlot.Maximum([0.1, double.NaN, 0.4, 0.2]), Is.EqualTo(0.4));
            Assert.That(LivePlot.Maximum([1, 5, double.PositiveInfinity], [2, 9, double.NaN]), Is.EqualTo(9));
            Assert.That(LivePlot.Maximum([double.NaN], []), Is.Null);
            Assert.That(LivePlot.Maximum([]), Is.Null);
        }

        void NetworkRate_WhenTheLiveReadingIsMissing_ShouldFallBackOnTheLastHistoryPoint()
        {
            Assert.That(LivePlot.NetworkRate(120, [1, 2], [3, 4]), Is.EqualTo(120));
            Assert.That(LivePlot.NetworkRate(null, [1, 2], [3, 4]), Is.EqualTo(6));
            Assert.That(LivePlot.NetworkRate(null, [], []), Is.Null);
        }

        void NetworkRate_WhenTheLiveReadingIsZero_ShouldShowTheSameRateAsTheActivityBlock()
        {
            Assert.That(LivePlot.NetworkRate(0, [11], [3]), Is.EqualTo(14));
            Assert.That(LivePlot.NetworkRate(0, [], []), Is.EqualTo(0));
            Assert.That(LivePlot.NetworkRate(0, [0], [0]), Is.EqualTo(0));
        }

        void NetworkFigures_WhenTheLegendIsShown_ShouldAddUpToTheBigFigure()
        {
            // Live at 0: the big figure and the caption read the last point of the history (11 and 3), not a "0" and a "14".
            Assert.That(LivePlot.NetworkFigures(0, 0, [11], [3]), Is.EqualTo((14d, 11d, 3d)));
            // Non-zero live: the caption keeps the live value; total = sum of the whole bytes displayed (0.8 + 0.8 = "0" + "0").
            Assert.That(LivePlot.NetworkFigures(0.8, 0.8, [11], [3]), Is.EqualTo((0d, 0.8, 0.8)));
            Assert.That(LivePlot.NetworkFigures(5.9, 2, [], []), Is.EqualTo((7d, 5.9, 2d)));
            Assert.That(LivePlot.NetworkFigures(null, null, [], []), Is.EqualTo(((double?)null, (double?)null, (double?)null)));
        }

        void Trace_WhenAPointIsOutsideTheWindowOrAboveTheTop_ShouldDropOrClampIt()
        {
            LivePoint[] points = [new(_End.AddMinutes(-10), 0.1), new(_End.AddMinutes(-5), 3), new(_End, 0.5)];

            var trace = LivePlot.Trace(points, _End, TimeSpan.FromMinutes(5), 1, 100, 22);

            Assert.That(trace.Line, Is.EqualTo("M0,1 L100,11"));
        }

        void Node_WhenASampleIsUnreachable_ShouldLeaveAGap()
        {
            var samples = new[] { Sample(_End.AddSeconds(-6), 0.2), new LiveSampleDto { DatacenterId = "dc", At = _End.AddSeconds(-3), Reachable = false }, Sample(_End, 0.4) };

            var series = LivePlot.Node(samples, "pve1", m => m.Cpu);

            Assert.That(series.Select(p => p.Value), Is.EqualTo(new double?[] { 0.2, null, 0.4 }));
        }

        void Shown_WhenPointsAreGiven_ShouldMatchTheTracedOnes()
        {
            LivePoint[] points = [new(_End.AddMinutes(-10), 0.1), new(_End.AddMinutes(-2), null), new(_End, 0.5)];

            Assert.That(LivePlot.Shown(points, _End, TimeSpan.FromMinutes(5)), Is.EqualTo(new[] { new LivePoint(_End, 0.5) }));
        }

        void Top_WhenACeilingIsGiven_ShouldKeepIt() =>
            Assert.That(LivePlot.Top([0.2, 0.4], 1), Is.EqualTo(1));

        void Top_WhenNoValueIsPositive_ShouldBeOne() =>
            Assert.That(LivePlot.Top([null, 0]), Is.EqualTo(1));

        void Top_WhenValuesAreGiven_ShouldRoundTheirMaximum() =>
            Assert.That(LivePlot.Top([120e6, null, 230e6]), Is.EqualTo(250e6));

        void Trace_WhenNothingIsShown_ShouldBeEmpty() =>
            Assert.That(LivePlot.Trace([new(_End, null)], _End, TimeSpan.FromMinutes(5), 1, 100, 22), Is.SameAs(LiveTrace.Empty));

        void End_WhenThereIsNoSample_ShouldBeNow() =>
            Assert.That(LivePlot.End([], _End), Is.EqualTo(_End));
    }

    private static void Nice_WhenGivenAValue_ShouldRoundUpToARoundStepCas(double value, double expected) =>
        Assert.That(LivePlot.Nice(value), Is.EqualTo(expected).Within(1e-9));

    private static LiveSampleDto Sample(DateTimeOffset at, double cpu) =>
        new() { DatacenterId = "dc", At = at, Nodes = [new LiveNodePoint("pve1", new LiveMeasures { Cpu = cpu })] };
}
