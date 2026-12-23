using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Load report in capacity, top of page: tones, scales, traceability, "If a node goes down", filters, indicators, curves.</summary>
[TestFixture]
public sealed class LoadCapacityTopDisplayTests
{
    private static readonly LoadCapacityThresholds _Thresholds = new();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FillTone_WhenP95Measured_ShouldCompareToTheAxisThreshold", FillTone_WhenP95Measured_ShouldCompareToTheAxisThreshold),
            ("FilterLimits_WhenWhenAndNodeChosen_ShouldKeepOnlyMatchingRows", FilterLimits_WhenWhenAndNodeChosen_ShouldKeepOnlyMatchingRows),
            ("N1Bars_WhenDoesNotFit_ShouldShowWhatIsMissingInRedAndOtherwisePercents", N1Bars_WhenDoesNotFit_ShouldShowWhatIsMissingInRedAndOtherwisePercents),
            ("TraceTip_WhenPeriodAndStepKnown_ShouldNameSourcePeriodStepAndValue", TraceTip_WhenPeriodAndStepKnown_ShouldNameSourcePeriodStepAndValue),
            ("Spark_WhenPointsGiven_ShouldDrawInvariantCoordinatesWithinTheBox", Spark_WhenPointsGiven_ShouldDrawInvariantCoordinatesWithinTheBox),
            ("ScaleMax_WhenIowait_ShouldZoomOnFourTimesTheThresholdAndOthersStayOnOneHundred", ScaleMax_WhenIowait_ShouldZoomOnFourTimesTheThresholdAndOthersStayOnOneHundred),
            ("CpuProjectionLine_WhenTargetKnown_ShouldGivePercentAndMarginOrShortfall", CpuProjectionLine_WhenTargetKnown_ShouldGivePercentAndMarginOrShortfall),
            ("N1ProjectionLine_WhenNodeAndPercentKnown_ShouldSayIfItHolds", N1ProjectionLine_WhenNodeAndPercentKnown_ShouldSayIfItHolds),
            ("CpuLine_WhenTargetSet_ShouldShowCurrentArrowTarget", CpuLine_WhenTargetSet_ShouldShowCurrentArrowTarget),
            ("Lamps_WhenHealthHasUnknownPower_ShouldGiveSixLampsWithPowerMuted", Lamps_WhenHealthHasUnknownPower_ShouldGiveSixLampsWithPowerMuted),
            ("MeasureText_WhenPercentOrUnit_ShouldKeepOneDecimalAtMost", MeasureText_WhenPercentOrUnit_ShouldKeepOneDecimalAtMost),
            ("MissingText_WhenNothingMissingOrIowait_ShouldBeNull", MissingText_WhenNothingMissingOrIowait_ShouldBeNull),
            ("TraceTip_WhenSingleInstant_ShouldSayInstantAndNoStep", TraceTip_WhenSingleInstant_ShouldSayInstantAndNoStep),
            ("MissingText_WhenRamShort_ShouldGiveAmountAndTarget", MissingText_WhenRamShort_ShouldGiveAmountAndTarget),
            ("MissingText_WhenCpuShort_ShouldCountThreads", MissingText_WhenCpuShort_ShouldCountThreads),
            ("LampTip_WhenLampHasHint_ShouldGiveStateThenOneSentence", LampTip_WhenLampHasHint_ShouldGiveStateThenOneSentence),
            ("N1Bars_WhenFits_ShouldBeOkBelowTheThresholds", N1Bars_WhenFits_ShouldBeOkBelowTheThresholds),
            ("FillTone_WhenNoMeasure_ShouldBeMuted", FillTone_WhenNoMeasure_ShouldBeMuted),
            ("VerdictTip_WhenShortOrEnough_ShouldExplainTheWordAndNameTheThreshold", VerdictTip_WhenShortOrEnough_ShouldExplainTheWordAndNameTheThreshold));

        void FillTone_WhenP95Measured_ShouldCompareToTheAxisThreshold()
        {
            (LoadAxis axis, double p95, string expected)[] table =
            [
                (LoadAxis.Cpu, 60.0, "ok"),
                (LoadAxis.Cpu, 80.0, "ok"),
                (LoadAxis.Cpu, 85.0, "warn"),
                (LoadAxis.Cpu, 95.0, "bad"),
                (LoadAxis.Ram, 78.0, "warn"),
                (LoadAxis.Iowait, 3.0, "ok"),
                (LoadAxis.Iowait, 12.0, "warn"),
                (LoadAxis.Iowait, 19.0, "bad"),
            ];
            var fautes = new List<string>();
            foreach (var (axis, p95, expected) in table)
                try { FillTone_WhenP95Measured_ShouldCompareToTheAxisThresholdCas(axis, p95, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({axis}, {p95}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void FilterLimits_WhenWhenAndNodeChosen_ShouldKeepOnlyMatchingRows()
        {
            LoadLimitDto[] limits =
            [
                new() { Finding = "a", When = LoadWhen.Immediate, Nodes = ["n1"] },
                new() { Finding = "b", When = LoadWhen.Purchase, Nodes = ["n1", "n2"] },
                new() { Finding = "c", When = LoadWhen.Purchase, Nodes = [] }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.FilterLimits(limits, new HashSet<LoadWhen>(), new HashSet<string>()), Has.Count.EqualTo(3));
                Assert.That(LoadCapacityTopDisplay.FilterLimits(limits, new HashSet<LoadWhen> { LoadWhen.Purchase }, new HashSet<string>()).Select(l => l.Finding), Is.EqualTo(new[] { "b", "c" }));
                Assert.That(LoadCapacityTopDisplay.FilterLimits(limits, new HashSet<LoadWhen> { LoadWhen.Purchase }, new HashSet<string> { "n2" }).Select(l => l.Finding), Is.EqualTo(new[] { "b" }));
                Assert.That(LoadCapacityTopDisplay.FilterLimits(limits, new HashSet<LoadWhen>(), new HashSet<string> { "n1" }).Select(l => l.Finding), Is.EqualTo(new[] { "a", "b" }));
            });
        }

        void N1Bars_WhenDoesNotFit_ShouldShowWhatIsMissingInRedAndOtherwisePercents()
        {
            using var _ = new CultureScope("fr-FR");
            var n1 = new LoadN1Dto { Node = "paris-02", Fits = false, CpuPercent = 82, RamPercent = 100, RamMissing = 215d * 1073741824, ThreadsLeft = 64 };

            var bars = LoadCapacityTopDisplay.N1Bars(n1, _Thresholds);

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.N1State(n1), Is.EqualTo("Ne tient pas"));
                Assert.That(bars[0].Text, Is.EqualTo("82 %"));
                Assert.That(bars[0].Tone, Is.EqualTo("warn"));
                Assert.That(bars[1].Text, Is.EqualTo("manque 215 Go"));
                Assert.That(bars[1].Tone, Is.EqualTo("bad"));
                Assert.That(bars[1].Fraction, Is.EqualTo(1));
            });
        }

        void TraceTip_WhenPeriodAndStepKnown_ShouldNameSourcePeriodStepAndValue()
        {
            using var _ = new CultureScope("fr-FR");
            var trace = new LoadTraceDto
            {
                Sources = [LoadSource.NodeRrd, LoadSource.Hardware],
                From = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 10, 27, 8, 0, 0, TimeSpan.Zero),
                StepSeconds = 3600,
                Cf = "MAX"
            };

            Assert.That(LoadCapacityTopDisplay.TraceTip(trace), Does.Contain("historique des nœuds").And.Contain("matériel lu").And.Contain("01/10 10:00").And.Contain("pas :").And.Contain("Maximum"));
        }

        void Spark_WhenPointsGiven_ShouldDrawInvariantCoordinatesWithinTheBox()
        {
            using var _ = new CultureScope("fr-FR");
            LoadPointDto[] points = [new() { Value = 0 }, new() { Value = 50 }, new() { Value = 100 }];

            var (line, area) = LoadCapacityTopDisplay.Spark(points, 100);

            Assert.Multiple(() =>
            {
                Assert.That(line, Is.EqualTo("0,55 150,28 300,1"));
                Assert.That(area, Is.EqualTo("0,56 0,55 150,28 300,1 300,56"));
                Assert.That(LoadCapacityTopDisplay.Spark([], 100), Is.EqualTo(("", "")));
            });
        }

        void ScaleMax_WhenIowait_ShouldZoomOnFourTimesTheThresholdAndOthersStayOnOneHundred()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.ScaleMax(LoadAxis.Iowait, _Thresholds), Is.EqualTo(20));
                Assert.That(LoadCapacityTopDisplay.ScaleMax(LoadAxis.Iowait, new LoadCapacityThresholds { IowaitPercent = 1 }), Is.EqualTo(5));
                Assert.That(LoadCapacityTopDisplay.ScaleMax(LoadAxis.Ram, _Thresholds), Is.EqualTo(100));
                Assert.That(LoadCapacityTopDisplay.Fraction(150, 100), Is.EqualTo(1));
                Assert.That(LoadCapacityTopDisplay.Fraction(null, 100), Is.EqualTo(0));
            });
        }

        void CpuProjectionLine_WhenTargetKnown_ShouldGivePercentAndMarginOrShortfall()
        {
            using var _ = new CultureScope("fr-FR");
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.CpuProjectionLine(new LoadCpuProjectionDto { TargetPercent = 38, Margin = 12 }), Is.EqualTo("Avec le CPU cible : 38 %, marge 12 threads"));
                Assert.That(LoadCapacityTopDisplay.CpuProjectionLine(new LoadCpuProjectionDto { TargetPercent = 91, Margin = -3.2 }), Does.Contain("manque 4 threads"));
                Assert.That(LoadCapacityTopDisplay.CpuProjectionLine(null), Is.Null);
                Assert.That(LoadCapacityTopDisplay.CpuProjectionLine(new LoadCpuProjectionDto()), Is.Null);
            });
        }

        void N1ProjectionLine_WhenNodeAndPercentKnown_ShouldSayIfItHolds()
        {
            using var _ = new CultureScope("fr-FR");
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.N1ProjectionLine(new LoadCpuProjectionDto { N1Node = "pve2", N1Percent = 52, N1Fits = true }), Is.EqualTo("Sans pve2 avec le CPU cible : 52 %, tient"));
                Assert.That(LoadCapacityTopDisplay.N1ProjectionLine(new LoadCpuProjectionDto { N1Node = "pve2", N1Percent = 96, N1Fits = false }), Does.EndWith("ne tient pas"));
                Assert.That(LoadCapacityTopDisplay.N1ProjectionLine(new LoadCpuProjectionDto { TargetPercent = 40 }), Is.Null);
            });
        }

        void CpuLine_WhenTargetSet_ShouldShowCurrentArrowTarget()
        {
            var health = new LoadNodeHealthDto { CpuModel = "Intel(R) Xeon(R) Gold 6330 CPU @ 2.00GHz", CpuTarget = "Intel(R) Xeon(R) Gold 6430 CPU @ 2.10GHz" };

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.CpuLine(health), Is.EqualTo("Xeon Gold 6330 → Xeon Gold 6430"));
                Assert.That(LoadCapacityTopDisplay.CpuLine(health with { CpuTarget = null }), Is.EqualTo("Xeon Gold 6330"));
                Assert.That(LoadCapacityTopDisplay.CpuLine(new LoadNodeHealthDto()), Is.Null);
            });
        }

        void Lamps_WhenHealthHasUnknownPower_ShouldGiveSixLampsWithPowerMuted()
        {
            var lamps = LoadCapacityTopDisplay.Lamps(new LoadNodeHealthDto { Node = "n", Cpu = LoadLight.Ok, Ram = LoadLight.Bad, Disk = LoadLight.Warning });

            Assert.Multiple(() =>
            {
                Assert.That(lamps, Has.Count.EqualTo(6));
                Assert.That(lamps.Select(l => LoadCapacityTopDisplay.Tone(l.Light)), Is.EqualTo(new[] { "ok", "muted", "bad", "warn", "muted", "muted" }));
            });
        }

        void MeasureText_WhenPercentOrUnit_ShouldKeepOneDecimalAtMost()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.MeasureText(12.34, "%"), Is.EqualTo("12,3 %"));
                Assert.That(LoadCapacityTopDisplay.MeasureText(120, "Mio"), Is.EqualTo("120 Mio"));
            });
        }

        void MissingText_WhenNothingMissingOrIowait_ShouldBeNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityTopDisplay.MissingText(new LoadFillDto { Axis = LoadAxis.Ram }, _Thresholds), Is.Null);
                Assert.That(LoadCapacityTopDisplay.MissingText(new LoadFillDto { Axis = LoadAxis.Iowait, Missing = 3 }, _Thresholds), Is.Null);
            });
        }

        void TraceTip_WhenSingleInstant_ShouldSayInstantAndNoStep()
        {
            using var _ = new CultureScope("fr-FR");
            var at = new DateTimeOffset(2026, 10, 27, 8, 0, 0, TimeSpan.Zero);

            var tip = LoadCapacityTopDisplay.TraceTip(new LoadTraceDto { Sources = [LoadSource.Ceph], From = at, To = at });

            Assert.That(tip, Does.Contain("instant").And.Not.Contain("pas :"));
        }

        void MissingText_WhenRamShort_ShouldGiveAmountAndTarget()
        {
            using var _ = new CultureScope("fr-FR");
            var fill = new LoadFillDto { Axis = LoadAxis.Ram, Missing = 41d * 1073741824 };

            Assert.That(LoadCapacityTopDisplay.MissingText(fill, _Thresholds), Is.EqualTo("Manque 41 Go pour repasser sous 70 %"));
        }

        void MissingText_WhenCpuShort_ShouldCountThreads()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.That(LoadCapacityTopDisplay.MissingText(new LoadFillDto { Axis = LoadAxis.Cpu, Missing = 11.2 }, _Thresholds), Does.StartWith("Manque 12 threads"));
        }

        void LampTip_WhenLampHasHint_ShouldGiveStateThenOneSentence()
        {
            using var _ = new CultureScope("fr-FR");
            var lamps = LoadCapacityTopDisplay.Lamps(new LoadNodeHealthDto { Node = "n", N1 = LoadLight.Bad });

            Assert.Multiple(() =>
            {
                Assert.That(lamps.All(l => !string.IsNullOrWhiteSpace(l.Hint)), Is.True);
                Assert.That(LoadCapacityTopDisplay.LampTip(lamps[5]), Does.StartWith("N-1 : Mauvais. ").And.Contain("perdre un nœud"));
                Assert.That(LoadCapacityTopDisplay.LampTip(new LoadCapacityTopDisplay.Lamp("X", LoadLight.Ok)), Is.EqualTo("X : Bon"));
            });
        }

        void N1Bars_WhenFits_ShouldBeOkBelowTheThresholds()
        {
            var bars = LoadCapacityTopDisplay.N1Bars(new LoadN1Dto { Node = "lyon-01", Fits = true, CpuPercent = 68, RamPercent = 70 }, _Thresholds);

            Assert.That(bars.Select(b => b.Tone), Is.All.EqualTo("ok"));
        }

        void FillTone_WhenNoMeasure_ShouldBeMuted()
        {
            Assert.That(LoadCapacityTopDisplay.FillTone(new LoadFillDto { Axis = LoadAxis.Cpu }, _Thresholds), Is.EqualTo("muted"));
        }

        void VerdictTip_WhenShortOrEnough_ShouldExplainTheWordAndNameTheThreshold()
        {
            var slow = LoadCapacityTopDisplay.VerdictTip(new LoadFillDto { Axis = LoadAxis.Iowait, Verdict = LoadVerdict.Short }, _Thresholds);
            var enough = LoadCapacityTopDisplay.VerdictTip(new LoadFillDto { Axis = LoadAxis.Storage, Verdict = LoadVerdict.Enough }, _Thresholds);
            Assert.Multiple(() =>
            {
                Assert.That(slow, Does.Contain("IOwait"));
                Assert.That(enough, Does.Contain(_Thresholds.StoragePercent.ToString("0", CultureInfo.CurrentCulture)));
                Assert.That(LoadCapacityTopDisplay.VerdictTip(new LoadFillDto { Axis = LoadAxis.Cpu }, _Thresholds), Is.Not.Empty);
            });
        }
    }

    private static void FillTone_WhenP95Measured_ShouldCompareToTheAxisThresholdCas(LoadAxis axis, double p95, string expected)
    {
        Assert.That(LoadCapacityTopDisplay.FillTone(new LoadFillDto { Axis = axis, P95 = p95 }, _Thresholds), Is.EqualTo(expected));
    }
}
