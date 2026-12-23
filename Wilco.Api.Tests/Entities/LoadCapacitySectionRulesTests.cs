using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Capacity of the Load report, sections: scales, stacked area, host bars, traceability tooltip.</summary>
[TestFixture]
public sealed class LoadCapacitySectionRulesTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 5, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Stack_WhenThreeGroupsAreStacked_ShouldPutDevOnTopOfCiOnTopOfOther", Stack_WhenThreeGroupsAreStacked_ShouldPutDevOnTopOfCiOnTopOfOther),
            ("HostSegments_WhenThreadsAreKnown_ShouldMeasureEachVmAgainstTheThreads", HostSegments_WhenThreadsAreKnown_ShouldMeasureEachVmAgainstTheThreads),
            ("N1RamFits_WhenOnlyTheCpuIsMissing_ShouldStayTrue", N1RamFits_WhenOnlyTheCpuIsMissing_ShouldStayTrue),
            ("SaturatedSeconds_WhenVmIsCappedInBursts_ShouldUseTheTimeAtTheCeiling", SaturatedSeconds_WhenVmIsCappedInBursts_ShouldUseTheTimeAtTheCeiling),
            ("Trace_WhenSourcePeriodStepAndValueAreKnown_ShouldNameThemAll", Trace_WhenSourcePeriodStepAndValueAreKnown_ShouldNameThemAll),
            ("LabelYs_WhenTwoLinesShareTheSameHeight_ShouldPlaceTheSecondLabelBelowItsLine", LabelYs_WhenTwoLinesShareTheSameHeight_ShouldPlaceTheSecondLabelBelowItsLine),
            ("LabelYs_WhenThreeLinesShareTheSameHeight_ShouldNeverOverlapTwoLabels", LabelYs_WhenThreeLinesShareTheSameHeight_ShouldNeverOverlapTwoLabels),
            ("Trace_WhenNothingIsKnown_ShouldSayUnknownRatherThanInventAnything", Trace_WhenNothingIsKnown_ShouldSayUnknownRatherThanInventAnything),
            ("Iowait_WhenHostHasTheAxis_ShouldReturnIt", Iowait_WhenHostHasTheAxis_ShouldReturnIt),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (0, 1)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(0, 1)),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (0.7, 1)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(0.7, 1)),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (3, 5)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(3, 5)),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (5, 5)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(5, 5)),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (11, 20)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(11, 20)),
            ("NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep (130, 200)", () => NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(130, 200)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (0, 1)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(0, 1)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (12, 12)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(12, 12)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (13.8, 15)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(13.8, 15)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (17, 20)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(17, 20)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (31, 40)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(31, 40)),
            ("FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale (130, 150)", () => FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(130, 150)),
            ("LabelYs_WhenLinesAreFarApart_ShouldKeepEachLabelJustAboveItsLine", LabelYs_WhenLinesAreFarApart_ShouldKeepEachLabelJustAboveItsLine),
            ("ZoomMax_WhenPeakIsLow_ShouldKeepTwiceTheThreshold", ZoomMax_WhenPeakIsLow_ShouldKeepTwiceTheThreshold),
            ("ZoomMax_WhenPeakIsAboveTwiceTheThreshold_ShouldFitThePeak", ZoomMax_WhenPeakIsAboveTwiceTheThreshold_ShouldFitThePeak),
            ("Percent_WhenValueExceedsTheScale_ShouldStopAtOneHundred", Percent_WhenValueExceedsTheScale_ShouldStopAtOneHundred),
            ("Percent_WhenValueIsUnknown_ShouldBeZero", Percent_WhenValueIsUnknown_ShouldBeZero),
            ("Stack_WhenSeriesIsEmpty_ShouldGiveNoPolygon", Stack_WhenSeriesIsEmpty_ShouldGiveNoPolygon),
            ("HostSegments_WhenNothingIsUsed_ShouldGiveNoSegment", HostSegments_WhenNothingIsUsed_ShouldGiveNoSegment));

        void Stack_WhenThreeGroupsAreStacked_ShouldPutDevOnTopOfCiOnTopOfOther()
        {
            LoadSplitPointDto[] series =
            [
                new() { Time = _Start, Dev = 2, Ci = 3, Other = 5 },
                new() { Time = _Start.AddHours(1), Dev = 2, Ci = 3, Other = 5 }
            ];

            var areas = LoadCapacitySectionRules.Stack(series, 10, 0, 100, 0, 100);

            Assert.Multiple(() =>
            {
                Assert.That(areas.Top, Is.EqualTo(10));
                Assert.That(areas.Other, Is.EqualTo("0,50 100,50 100,100 0,100"));
                Assert.That(areas.Ci, Is.EqualTo("0,20 100,20 100,50 0,50"));
                Assert.That(areas.Dev, Is.EqualTo("0,0 100,0 100,20 0,20"));
            });
        }

        void HostSegments_WhenThreadsAreKnown_ShouldMeasureEachVmAgainstTheThreads()
        {
            var host = new LoadSplitHostDto
            {
                Node = "pve1", Threads = 20, Cores = 10, OtherCores = 2,
                Top = [new LoadSplitVmDto { VmId = 1, Name = "dev-main", Group = LoadVmGroup.Dev, AverageCores = 5 }]
            };

            var segments = LoadCapacitySectionRules.HostSegments(host);

            Assert.Multiple(() =>
            {
                Assert.That(segments.Select(s => (s.Kind, s.Width)), Is.EqualTo(new[] { ("dev", 25d), ("other", 10d) }));
                Assert.That(segments[0].Label, Is.EqualTo("dev-main"));
            });
        }

        void N1RamFits_WhenOnlyTheCpuIsMissing_ShouldStayTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacitySectionRules.N1RamFits(new LoadN1Dto { Fits = false, CpuMissing = 4, RamMissing = null }), Is.True, "CPU court, RAM qui tient");
                Assert.That(LoadCapacitySectionRules.N1RamFits(new LoadN1Dto { Fits = false, RamMissing = 0 }), Is.True);
                Assert.That(LoadCapacitySectionRules.N1RamFits(new LoadN1Dto { Fits = false, RamMissing = 12 }), Is.False);
            });
        }

        void SaturatedSeconds_WhenVmIsCappedInBursts_ShouldUseTheTimeAtTheCeiling()
        {
            var vm = new LoadSaturatedVmDto { Category = LoadSaturation.Burst, BusySeconds = 7200, CeilingSeconds = 3600 };

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacitySectionRules.SaturatedSeconds(vm), Is.EqualTo(3600));
                Assert.That(LoadCapacitySectionRules.SaturatedSeconds(vm with { Category = LoadSaturation.Undersized }), Is.EqualTo(7200));
            });
        }

        void Trace_WhenSourcePeriodStepAndValueAreKnown_ShouldNameThemAll()
        {
            var text = LoadCapacitySectionRules.Trace(new LoadTraceDto
            {
                Sources = [LoadSource.NodeRrd, LoadSource.Inventory], From = _Start, To = _Start.AddDays(1), StepSeconds = 3600, Cf = "MAX"
            });

            Assert.That(text, Does.Contain("historique des nœuds").And.Contain("inventaire").And.Contain("05/10").And.Contain("06/10").And.Contain("Maximum"));
        }

        void LabelYs_WhenTwoLinesShareTheSameHeight_ShouldPlaceTheSecondLabelBelowItsLine()
        {
            var ys = LoadCapacitySectionRules.LabelYs([40, 40]);

            Assert.That(ys, Is.EqualTo(new[] { 36d, 51d }));
        }

        void LabelYs_WhenThreeLinesShareTheSameHeight_ShouldNeverOverlapTwoLabels()
        {
            var ys = LoadCapacitySectionRules.LabelYs([40, 40, 40]);

            Assert.That(ys.OrderBy(y => y).Zip(ys.OrderBy(y => y).Skip(1), (a, b) => b - a), Has.All.GreaterThanOrEqualTo(13));
        }

        void Trace_WhenNothingIsKnown_ShouldSayUnknownRatherThanInventAnything()
        {
            var text = LoadCapacitySectionRules.Trace("", null, null, null, "");

            Assert.That(text, Does.Contain("inconnu").And.Contain("instantané"));
        }

        void Iowait_WhenHostHasTheAxis_ShouldReturnIt()
        {
            var host = new LoadCapacityHostDto { Node = "pve1", Axes = [new LoadFillDto { Axis = LoadAxis.Cpu }, new LoadFillDto { Axis = LoadAxis.Iowait, P95 = 4 }] };

            Assert.That(LoadCapacitySectionRules.Iowait(host)?.P95, Is.EqualTo(4));
        }

        void NiceMax_WhenValueIsGiven_ShouldRoundUpToAOneTwoFiveStep(double value, double expected) =>
            Assert.That(LoadCapacitySectionRules.NiceMax(value), Is.EqualTo(expected));

        void FineMax_WhenValueIsGiven_ShouldKeepTheClosestScale(double value, double expected) =>
            Assert.That(LoadCapacitySectionRules.FineMax(value), Is.EqualTo(expected).Within(1e-9));

        void LabelYs_WhenLinesAreFarApart_ShouldKeepEachLabelJustAboveItsLine() =>
            Assert.That(LoadCapacitySectionRules.LabelYs([30, 100]), Is.EqualTo(new[] { 26d, 96d }));

        void ZoomMax_WhenPeakIsLow_ShouldKeepTwiceTheThreshold() =>
            Assert.That(LoadCapacitySectionRules.ZoomMax(10, 3), Is.EqualTo(20));

        void ZoomMax_WhenPeakIsAboveTwiceTheThreshold_ShouldFitThePeak() =>
            Assert.That(LoadCapacitySectionRules.ZoomMax(5, 28), Is.EqualTo(50));

        void Percent_WhenValueExceedsTheScale_ShouldStopAtOneHundred() =>
            Assert.That(LoadCapacitySectionRules.Percent(130, 100), Is.EqualTo(100));

        void Percent_WhenValueIsUnknown_ShouldBeZero() =>
            Assert.That(LoadCapacitySectionRules.Percent(null, 100), Is.EqualTo(0));

        void Stack_WhenSeriesIsEmpty_ShouldGiveNoPolygon() =>
            Assert.That(LoadCapacitySectionRules.Stack([], 10, 0, 100, 0, 100).Dev, Is.Empty);

        void HostSegments_WhenNothingIsUsed_ShouldGiveNoSegment() =>
            Assert.That(LoadCapacitySectionRules.HostSegments(new LoadSplitHostDto { Node = "pve1" }), Is.Empty);
    }
}
