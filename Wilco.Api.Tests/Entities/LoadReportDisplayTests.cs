using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Load and optimization, display: heat legend, RAM sorting and badge, coverage, tile, two datacenters.</summary>
[TestFixture]
public sealed class LoadReportDisplayTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("HostHardware_WhenSpecsRead_ShouldShowFrequencyRamTypeAndDiskKinds", HostHardware_WhenSpecsRead_ShouldShowFrequencyRamTypeAndDiskKinds),
            ("Tile_WhenTwoDatacenters_ShouldShowTheLargestPeakOfOneDatacenterNeverASum", Tile_WhenTwoDatacenters_ShouldShowTheLargestPeakOfOneDatacenterNeverASum),
            ("CoverageWarning_WhenRrdCoversLess_ShouldWarnWithDaysAndFirstPoint", CoverageWarning_WhenRrdCoversLess_ShouldWarnWithDaysAndFirstPoint),
            ("HostHardware_WhenNotRead_ShouldShowDashes", HostHardware_WhenNotRead_ShouldShowDashes),
            ("Numbers_WhenFrench_ShouldUseCommasAndBinaryUnits", Numbers_WhenFrench_ShouldUseCommasAndBinaryUnits),
            ("HeatLevel_WhenValueRelativeToTheDarkest_ShouldUseOneHueFromOneToFive", HeatLevel_WhenValueRelativeToTheDarkest_ShouldUseOneHueFromOneToFive),
            ("AboveAllocated_WhenRatioPastTheDtoThreshold_ShouldBadgeOnlyThen", AboveAllocated_WhenRatioPastTheDtoThreshold_ShouldBadgeOnlyThen),
            ("ReferencePeriodWarning_WhenPeriodOrValueDiffers_ShouldNameTheReferencePeriod", ReferencePeriodWarning_WhenPeriodOrValueDiffers_ShouldNameTheReferencePeriod),
            ("At_WhenSummerTime_ShouldShowParisTime", At_WhenSummerTime_ShouldShowParisTime),
            ("Counts_WhenTwoDatacenters_ShouldCountSaturatedAndAboveAllocatedOfReadOnes", Counts_WhenTwoDatacenters_ShouldCountSaturatedAndAboveAllocatedOfReadOnes),
            ("SortGuests_WhenMixed_ShouldPutTheLargestPeakOverAllocatedFirstAndUnknownLast", SortGuests_WhenMixed_ShouldPutTheLargestPeakOverAllocatedFirstAndUnknownLast),
            ("HeatTooltip_WhenCellGiven_ShouldGiveTheMaximumItsDateAndThePointCount", HeatTooltip_WhenCellGiven_ShouldGiveTheMaximumItsDateAndThePointCount),
            ("""HeatLegend_WhenConsolidationChosen_ShouldNameTheSeriesAverageInEachCell ("MAX", "Moyenne de la série Maximum dans chaque case")""", () => HeatLegend_WhenConsolidationChosen_ShouldNameTheSeriesAverageInEachCell("MAX", "Moyenne de la série Maximum dans chaque case")),
            ("""HeatLegend_WhenConsolidationChosen_ShouldNameTheSeriesAverageInEachCell ("AVERAGE", "Moyenne de la série Moyenne dans chaque case")""", () => HeatLegend_WhenConsolidationChosen_ShouldNameTheSeriesAverageInEachCell("AVERAGE", "Moyenne de la série Moyenne dans chaque case")),
            ("""UpperBoundNote_WhenConsolidation_ShouldWarnOnlyForMaximum ("MAX", "somme = majorant")""", () => UpperBoundNote_WhenConsolidation_ShouldWarnOnlyForMaximum("MAX", "somme = majorant")),
            ("""UpperBoundNote_WhenConsolidation_ShouldWarnOnlyForMaximum ("AVERAGE", null)""", () => UpperBoundNote_WhenConsolidation_ShouldWarnOnlyForMaximum("AVERAGE", null)));

        void HostHardware_WhenSpecsRead_ShouldShowFrequencyRamTypeAndDiskKinds()
        {
            using var _ = new CultureScope("fr-FR");
            var specs = new NodeHardwareSpecs
            {
                Cpu = new NodeCpuSpecs { Model = "Intel(R) Xeon(R) Gold 6330 CPU @ 2.00GHz", Sockets = 2, Cores = 28, Threads = 112, NominalMhz = 2000, CurrentMhz = 2800 },
                Ram = new NodeRamSpecs { TotalBytes = 256L << 30, Type = "DDR4", SpeedMtPerSecond = 3200, Modules = 8 },
                Disks =
                [
                    new NodeDiskSpecs { Name = "sda", Kind = "SATA ou SAS", SizeBytes = 1L << 40 }, new NodeDiskSpecs { Name = "nvme0n1", Kind = "NVMe", SizeBytes = 2L << 40 },
                    new NodeDiskSpecs { Name = "nvme1n1", Kind = "NVMe", SizeBytes = 2L << 40 }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.CpuText(specs), Is.EqualTo("Xeon Gold 6330, 2,0 GHz"));
                Assert.That(LoadReportDisplay.RamText(specs), Is.EqualTo("DDR4 3200"));
                Assert.That(LoadReportDisplay.DisksText(specs), Is.EqualTo("2 NVMe, 1 SATA ou SAS"));
                Assert.That(LoadReportDisplay.CpuTooltip(specs), Does.Contain("Intel(R) Xeon(R) Gold 6330").And.Contain("2,80 GHz"));
                Assert.That(LoadReportDisplay.DisksTooltip(specs), Does.Contain("nvme0n1 NVMe"));
            });
        }

        void Tile_WhenTwoDatacenters_ShouldShowTheLargestPeakOfOneDatacenterNeverASum()
        {
            using var _ = new CultureScope("fr-FR");
            var report = new LoadReportDto
            {
                Datacenters =
                [
                    Datacenter("lab", "Labo", 4.3, 12),
                    Datacenter("prod", "Prod", 2.0, 64),
                    new LoadDatacenterDto { DatacenterId = "off", DatacenterName = "Hors ligne", Error = "injoignable" }
                ]
            };

            var tile = LoadReportDisplay.Tile(report);

            Assert.Multiple(() =>
            {
                Assert.That(tile!.Figure, Is.EqualTo("4,3 vCPU sur 12 cœurs"));
                Assert.That(tile.Datacenter, Is.EqualTo("Labo"));
                Assert.That(LoadReportDisplay.Tile(new LoadReportDto()), Is.Null);
                Assert.That(LoadReportDisplay.Counts(report), Is.EqualTo((Saturated: 0, AboveAllocated: 0)));
            });
        }

        void CoverageWarning_WhenRrdCoversLess_ShouldWarnWithDaysAndFirstPoint()
        {
            using var _ = new CultureScope("fr-FR");
            var dc = new LoadDatacenterDto
            {
                DatacenterId = "lab", DatacenterName = "Labo", CoverageShort = true, CoveredSeconds = 28 * 86400L,
                CoveredFrom = new DateTimeOffset(2026, 9, 28, 12, 0, 0, TimeSpan.Zero)
            };

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.CoverageWarning(dc), Is.EqualTo("L'historique couvre moins que la période demandée."));
                Assert.That(LoadReportDisplay.CoverageDetail(dc, 30 * 86400L, _Paris), Does.Contain("28j").And.Contain("30j").And.Contain("28/09 à 14:00"));
                Assert.That(LoadReportDisplay.CoverageWarning(new LoadDatacenterDto { DatacenterId = "x", DatacenterName = "x" }), Is.Null);
            });
        }

        void HostHardware_WhenNotRead_ShouldShowDashes()
        {
            using var _ = new CultureScope("fr-FR");
            var noCard = new NodeHardwareSpecs { Cpu = new NodeCpuSpecs { Model = "AMD EPYC 7543 32-Core Processor", CurrentMhz = 2800 }, Ram = new NodeRamSpecs { TotalBytes = 1 } };

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.CpuText(null), Is.EqualTo("—"));
                Assert.That(LoadReportDisplay.RamText(null), Is.EqualTo("—"));
                Assert.That(LoadReportDisplay.DisksText(null), Is.EqualTo("—"));
                Assert.That(LoadReportDisplay.CpuText(noCard), Is.EqualTo("EPYC 7543, 2,8 GHz"), "à défaut du nominal, la fréquence courante");
                Assert.That(LoadReportDisplay.RamText(noCard), Is.EqualTo("—"), "pas de carte de gestion : ni type ni vitesse");
                Assert.That(LoadReportDisplay.DisksText(noCard), Is.EqualTo("—"));
            });
        }

        void Numbers_WhenFrench_ShouldUseCommasAndBinaryUnits()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.Number(4.3), Is.EqualTo("4,3"));
                Assert.That(LoadReportDisplay.Number(12), Is.EqualTo("12"));
                Assert.That(LoadReportDisplay.Number(null), Is.EqualTo("—"));
                Assert.That(LoadReportDisplay.Gib(8.06 * 1073741824), Is.EqualTo("8,06 Go"));
                Assert.That(LoadReportDisplay.Ratio(2.02), Is.EqualTo("202 %"));
                Assert.That(LoadReportDisplay.Share(0.027), Is.EqualTo("2,7 %"));
            });
        }

        void HeatLevel_WhenValueRelativeToTheDarkest_ShouldUseOneHueFromOneToFive()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.HeatLevel(0, 4.3), Is.Zero);
                Assert.That(LoadReportDisplay.HeatLevel(0.1, 4.3), Is.EqualTo(1));
                Assert.That(LoadReportDisplay.HeatLevel(2.15, 4.3), Is.EqualTo(3));
                Assert.That(LoadReportDisplay.HeatLevel(4.3, 4.3), Is.EqualTo(LoadReportDisplay.HeatLevels));
                Assert.That(LoadReportDisplay.HeatLevel(5, 0), Is.Zero);
            });
        }

        void AboveAllocated_WhenRatioPastTheDtoThreshold_ShouldBadgeOnlyThen()
        {
            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.AboveAllocated(Guest(1, "a", 2.02), 105), Is.True);
                Assert.That(LoadReportDisplay.AboveAllocated(Guest(1, "a", 1.05), 105), Is.False, "au-delà du seuil, pas au seuil");
                Assert.That(LoadReportDisplay.AboveAllocated(Guest(1, "a", 1.06), 105), Is.True);
                Assert.That(LoadReportDisplay.AboveAllocated(Guest(1, "a", 1.06), 110), Is.False, "le seuil est celui du DTO");
                Assert.That(LoadReportDisplay.AboveAllocated(Guest(1, "a", null), 105), Is.False);
            });
        }

        void ReferencePeriodWarning_WhenPeriodOrValueDiffers_ShouldNameTheReferencePeriod()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.ReferencePeriodWarning("month", "MAX", "month", "MAX"), Is.Null);
                Assert.That(LoadReportDisplay.ReferencePeriodWarning("month", "MAX", "week", "MAX"), Is.EqualTo("Référence prise sur mois, maximum : comparez sur la même période."));
                Assert.That(LoadReportDisplay.ReferencePeriodWarning("month", "MAX", "month", "AVERAGE"), Does.Contain("mois, maximum"));
            });
        }

        void At_WhenSummerTime_ShouldShowParisTime()
        {
            using var _ = new CultureScope("fr-FR");

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.At(new DateTimeOffset(2026, 10, 13, 11, 0, 0, TimeSpan.Zero), _Paris), Is.EqualTo("13/10 13:00"));
                Assert.That(LoadReportDisplay.At(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero), _Paris), Is.EqualTo("26/10 13:00"));
                Assert.That(LoadReportDisplay.At(null), Is.EqualTo("—"));
            });
        }

        void Counts_WhenTwoDatacenters_ShouldCountSaturatedAndAboveAllocatedOfReadOnes()
        {
            var lab = Datacenter("lab", "Labo", 4.3, 12) with
            {
                Saturated = [new LoadSaturatedDto { VmId = 1, Name = "a" }, new LoadSaturatedDto { VmId = 2, Name = "b" }],
                MemoryAboveAllocated = [Guest(3, "c", 2.0)]
            };
            var report = new LoadReportDto { Datacenters = [lab, Datacenter("prod", "Prod", 1, 8) with { Saturated = [new LoadSaturatedDto { VmId = 9, Name = "z" }] }] };

            Assert.That(LoadReportDisplay.Counts(report), Is.EqualTo((Saturated: 3, AboveAllocated: 1)));
        }

        void SortGuests_WhenMixed_ShouldPutTheLargestPeakOverAllocatedFirstAndUnknownLast()
        {
            var guests = new[]
            {
                Guest(1, "db-demo1", 0.93), Guest(2, "vm-win1", 2.02), Guest(3, "lab-x", null), Guest(4, "web-demo1", 0.95)
            };

            var sorted = LoadReportDisplay.SortGuests(guests);

            Assert.That(sorted.Select(g => g.Name), Is.EqualTo(new[] { "vm-win1", "web-demo1", "db-demo1", "lab-x" }));
        }

        void HeatTooltip_WhenCellGiven_ShouldGiveTheMaximumItsDateAndThePointCount()
        {
            using var _ = new CultureScope("fr-FR");
            var cell = new LoadHeatCellDto { Day = 2, Hour = 13, Average = 3.1, Max = 4.3, MaxAt = new DateTimeOffset(2026, 10, 13, 11, 0, 0, TimeSpan.Zero), Points = 4 };

            var text = LoadReportDisplay.HeatTooltip(cell, _Paris);

            Assert.That(text, Does.Contain("13:00").And.Contain("4,3").And.Contain("13/10 13:00").And.Contain("4 points"));
        }

        void HeatLegend_WhenConsolidationChosen_ShouldNameTheSeriesAverageInEachCell(string cf, string expected)
        {
            using var _ = new CultureScope("fr-FR");

            Assert.That(LoadReportDisplay.HeatLegend(cf), Does.StartWith(expected).And.Contain("heure du serveur").And.Not.Contain("pic"));
        }

        void UpperBoundNote_WhenConsolidation_ShouldWarnOnlyForMaximum(string cf, string? expected)
        {
            using var _ = new CultureScope("fr-FR");

            Assert.That(LoadReportDisplay.UpperBoundNote(cf), Is.EqualTo(expected));
        }
    }

    private static LoadMemoryGuestDto Guest(int id, string name, double? ratio) =>
        new() { VmId = id, Name = name, Allocated = 4L << 30, Peak = (ratio ?? 0) * (4L << 30), PeakRatio = ratio };

    private static LoadDatacenterDto Datacenter(string id, string name, double peak, double cores) =>
        new() { DatacenterId = id, DatacenterName = name, Cluster = new LoadVcpuDto { PeakVcpu = peak, Cores = cores } };
}
