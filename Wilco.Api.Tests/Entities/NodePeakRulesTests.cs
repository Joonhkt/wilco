using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodePeakRulesTests
{
    private static readonly NodePeakThresholds _Ninety = new(0.9, 0.9, 0.9);

    private static UsageSample[] Series(params (long Time, double Fraction)[] points) =>
        [.. points.Select(p => new UsageSample(p.Time, p.Fraction * 100, 100))];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Breaches_WhenPeakWentAboveThenBackDown_ShouldReportThePeakAndItsTime", Breaches_WhenPeakWentAboveThenBackDown_ShouldReportThePeakAndItsTime),
            ("Title_WhenBreachIsGiven_ShouldNameNodeMeasurePeakAndPeriod", Title_WhenBreachIsGiven_ShouldNameNodeMeasurePeakAndPeriod),
            ("Breaches_WhenEachMeasureHasItsOwnThreshold_ShouldCompareToTheRightOne", Breaches_WhenEachMeasureHasItsOwnThreshold_ShouldCompareToTheRightOne),
            ("Breaches_WhenPeakIsBeforeThePeriod_ShouldIgnoreIt", Breaches_WhenPeakIsBeforeThePeriod_ShouldIgnoreIt),
            ("Breaches_WhenSamplesAreEmptyOrBlank_ShouldReportNothing", Breaches_WhenSamplesAreEmptyOrBlank_ShouldReportNothing),
            ("Detail_WhenBreachIsGiven_ShouldCiteTheThresholdOfItsMeasure", Detail_WhenBreachIsGiven_ShouldCiteTheThresholdOfItsMeasure),
            ("ReliefAfter_WhenAVmLeftTheNodeAfterThePeak_ShouldReturnTheLastGestureTime", ReliefAfter_WhenAVmLeftTheNodeAfterThePeak_ShouldReturnTheLastGestureTime),
            ("ReliefAfter_WhenMigrationIsBeforeThePeakFailedOrFromAnotherNode_ShouldIgnoreIt", ReliefAfter_WhenMigrationIsBeforeThePeakFailedOrFromAnotherNode_ShouldIgnoreIt),
            ("PeakAfterRelief_WhenOnlyTheOldPeakIsAbove_ShouldReportNothingUntilANewMeasureIsAbove", PeakAfterRelief_WhenOnlyTheOldPeakIsAbove_ShouldReportNothingUntilANewMeasureIsAbove));

        AuditEntryDto Migration(long at, string route, bool success = true, string? task = "OK") => new()
        {
            Action = AuditActions.Migrate, Timestamp = DateTimeOffset.FromUnixTimeSeconds(at), Success = success, TaskStatus = task, Details = $"{route}; online=True"
        };

        void ReliefAfter_WhenAVmLeftTheNodeAfterThePeak_ShouldReturnTheLastGestureTime()
        {
            var entries = new[] { Migration(5000, "pve1 → pve2"), Migration(7000, "pve1 → pve3", task: "Running"), Migration(9000, "pve2 → pve1") };

            Assert.That(NodePeakRules.ReliefAfter(entries, "pve1", peakTime: 4000), Is.EqualTo(7000), "la dernière migration hors du nœud, en cours comprise");
        }

        void ReliefAfter_WhenMigrationIsBeforeThePeakFailedOrFromAnotherNode_ShouldIgnoreIt()
        {
            var entries = new[]
            {
                Migration(3000, "pve1 → pve2"), Migration(5000, "pve1 → pve2", success: false), Migration(6000, "pve10 → pve2"),
                Migration(7000, "pve2 → pve1")
            };

            Assert.That(NodePeakRules.ReliefAfter(entries, "pve1", peakTime: 4000), Is.Null);
        }

        void PeakAfterRelief_WhenOnlyTheOldPeakIsAbove_ShouldReportNothingUntilANewMeasureIsAbove()
        {
            // Peak at 1000, action at 2000: the reading of 3000 (less than one interval after the action) may still carry the old peak.
            var calm = Series((1000, 0.97), (3000, 0.95), (5000, 0.5));
            var again = Series((1000, 0.97), (3000, 0.5), (5000, 0.93));

            Assert.Multiple(() =>
            {
                Assert.That(NodePeakRules.PeakAfterRelief(NodePeakMetric.Memory, calm, 0.9, relief: 2000, step: 1800), Is.Null);
                Assert.That(NodePeakRules.PeakAfterRelief(NodePeakMetric.Memory, again, 0.9, relief: 2000, step: 1800)?.Time, Is.EqualTo(5000));
                Assert.That(NodePeakRules.MigrationFrom("pve1"), Is.EqualTo("pve1 → "));
            });
        }

        void Breaches_WhenPeakWentAboveThenBackDown_ShouldReportThePeakAndItsTime()
        {
            var cpu = Series((1000, 0.4), (2800, 0.96), (4600, 0.3));

            var breaches = NodePeakRules.Breaches(cpu, Series((1000, 0.5)), Series((1000, 0.2)), _Ninety, since: 0);

            Assert.That(breaches, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(breaches[0].Metric, Is.EqualTo(NodePeakMetric.Cpu));
                Assert.That(breaches[0].Peak, Is.EqualTo(0.96).Within(1e-9));
                Assert.That(breaches[0].Time, Is.EqualTo(2800));
            });
        }

        void Title_WhenBreachIsGiven_ShouldNameNodeMeasurePeakAndPeriod()
        {
            var at = new DateTimeOffset(2026, 10, 7, 14, 30, 0, TimeSpan.Zero);
            var breach = new NodePeakBreach(NodePeakMetric.Memory, 0.934, at.ToUnixTimeSeconds());

            var title = NodePeakRules.Title("pve1", breach, 24);

            Assert.Multiple(() =>
            {
                Assert.That(title, Does.StartWith("pve1 : pic de RAM à 93 % le "));
                Assert.That(title, Does.Contain(at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)));
                Assert.That(title, Does.EndWith("(24 dernières heures)"));
            });
        }

        void Breaches_WhenEachMeasureHasItsOwnThreshold_ShouldCompareToTheRightOne()
        {
            var thresholds = new NodePeakThresholds(0.95, 0.8, 0.9);

            var breaches = NodePeakRules.Breaches(Series((10, 0.92)), Series((10, 0.85)), Series((10, 0.9)), thresholds, since: 0);

            Assert.That(breaches.Select(b => b.Metric), Is.EqualTo(new[] { NodePeakMetric.Memory, NodePeakMetric.RootDisk }));
        }

        void Breaches_WhenPeakIsBeforeThePeriod_ShouldIgnoreIt()
        {
            var mem = Series((1000, 0.97), (5000, 0.6));

            Assert.That(NodePeakRules.Breaches([], mem, [], _Ninety, since: 2000), Is.Empty);
        }

        void Breaches_WhenSamplesAreEmptyOrBlank_ShouldReportNothing()
        {
            UsageSample[] blank = [new(10, null, 100), new(20, 50, null)];

            Assert.That(NodePeakRules.Breaches(blank, [], blank, _Ninety, since: 0), Is.Empty);
        }

        void Detail_WhenBreachIsGiven_ShouldCiteTheThresholdOfItsMeasure() =>
            Assert.That(NodePeakRules.Detail(new NodePeakBreach(NodePeakMetric.RootDisk, 0.95, 0), new NodePeakThresholds(0.9, 0.9, 0.85)),
                Does.Contain("85 %"));
    }
}
