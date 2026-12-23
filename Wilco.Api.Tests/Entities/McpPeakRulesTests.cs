using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class McpPeakRulesTests
{
    private static RrdRow Row(long time, double cpu, double maxcpu, double mem = 0) =>
        new(time, new Dictionary<string, double> { ["cpu"] = cpu, ["maxcpu"] = maxcpu, ["mem"] = mem });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Peaks_WhenGuestsPeakTogether_ShouldSumTheirVcpuAndFindTheSaturatedOnes", Peaks_WhenGuestsPeakTogether_ShouldSumTheirVcpuAndFindTheSaturatedOnes),
            ("Peaks_WhenTheHostPeaks_ShouldGiveItsPercentilesTheGuestsAtTheSameStepAndTheLoadOutsideThem", Peaks_WhenTheHostPeaks_ShouldGiveItsPercentilesTheGuestsAtTheSameStepAndTheLoadOutsideThem),
            ("Peaks_WhenThePointsCrossTheClockChangeOf25October_ShouldUseTheLocalHourOfEachPoint", Peaks_WhenThePointsCrossTheClockChangeOf25October_ShouldUseTheLocalHourOfEachPoint),
            ("Visible_WhenTheTokenOnlyReads_ShouldHideTheWriteToolsAndKeepTheReads", Visible_WhenTheTokenOnlyReads_ShouldHideTheWriteToolsAndKeepTheReads),
            ("Parse_WhenNumbersAreTextOrOnlyCapacitiesArePresent_ShouldKeepMeasuredPointsInTimeOrder", Parse_WhenNumbersAreTextOrOnlyCapacitiesArePresent_ShouldKeepMeasuredPointsInTimeOrder),
            ("Peaks_WhenTheNodeHasNoGuestOrNoMeasure_ShouldKeepTheNewFieldsEmptyOrZero", Peaks_WhenTheNodeHasNoGuestOrNoMeasure_ShouldKeepTheNewFieldsEmptyOrZero),
            ("History_WhenAGuestHasPoints_ShouldWriteOneCompactLinePerPointWithTheStep", History_WhenAGuestHasPoints_ShouldWriteOneCompactLinePerPointWithTheStep),
            ("PeaksText_WhenANodeHasTheNewFields_ShouldAppendThemAfterTheCurrentOnes", PeaksText_WhenANodeHasTheNewFields_ShouldAppendThemAfterTheCurrentOnes),
            ("Percentile_WhenThereAreHundredValues_ShouldTakeTheNearestRank", Percentile_WhenThereAreHundredValues_ShouldTakeTheNearestRank),
            ("PeaksText_WhenThePeakIsInSummer_ShouldWriteTheParisDateWithItsSummerOffset", PeaksText_WhenThePeakIsInSummer_ShouldWriteTheParisDateWithItsSummerOffset),
            ("Pressure_WhenProxmoxGivesNoPressure_ShouldBeNull", Pressure_WhenProxmoxGivesNoPressure_ShouldBeNull),
            ("PeaksText_WhenFrench_ShouldNotMixEnglishProseNorEnglishDayNames", PeaksText_WhenFrench_ShouldNotMixEnglishProseNorEnglishDayNames),
            ("CephText_WhenFrenchOrEnglish_ShouldWriteOneLanguageAndKeepTheIdentifiers", CephText_WhenFrenchOrEnglish_ShouldWriteOneLanguageAndKeepTheIdentifiers));

        void Peaks_WhenGuestsPeakTogether_ShouldSumTheirVcpuAndFindTheSaturatedOnes()
        {
            // pve1: web (2 vCPUs) saturated at points 60 and 120; db (4 vCPUs) goes up to 3 vCPUs at point 120; pve2: app (2 vCPUs) calm.
            var web = new PeakGuest(101, "web", "pve1", 2, 4L << 30, [Row(0, 0.1, 2, 1L << 30), Row(60, 1, 2, 2L << 30), Row(120, 0.98, 2, 2L << 30)]);
            var db = new PeakGuest(102, "db", "pve1", 4, 8L << 30, [Row(0, 0.25, 4, 4L << 30), Row(60, 0.25, 4, 4L << 30), Row(120, 0.75, 4, 6L << 30)]);
            var app = new PeakGuest(201, "app", "pve2", 2, 2L << 30, [Row(0, 0.5, 2), Row(60, 0.5, 2), Row(120, 0.5, 2)]);
            var nodes = new[] { new PeakNode("pve1", [Row(0, 0.1, 8), Row(60, 0.5, 8), Row(120, 0.75, 8)]), new PeakNode("pve2", []) };

            var peaks = LoadAnalysisRules.Peaks(nodes, [web, db, app], 0.95, TimeZoneInfo.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(peaks.PeakVcpu, Is.EqualTo(1.96 + 3 + 1).Within(1e-9), "pic simultané : somme au même instant");
                Assert.That(peaks.PeakAt, Is.EqualTo(120));
                Assert.That(peaks.P95, Is.EqualTo(peaks.PeakVcpu), "3 points : le 95e centile est le plus haut");
                var pve1 = peaks.Nodes.Single(n => n.Node == "pve1");
                Assert.That(pve1.PeakVcpu, Is.EqualTo(4.96).Within(1e-9));
                Assert.That(pve1.Cores, Is.EqualTo(8));
                Assert.That(pve1.HostPeakCores, Is.EqualTo(6));
                Assert.That(pve1.AllocatedVcpus, Is.EqualTo(6));
                Assert.That(pve1.MemAllocated, Is.EqualTo(12L << 30), "RAM allouée");
                Assert.That(pve1.GuestMemUsedPeak, Is.EqualTo((double)(8L << 30)), "RAM utilisée au plus haut");
                Assert.That(peaks.Saturated.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "seule web atteint ses vCPU");
                Assert.That(peaks.Saturated[0].Share, Is.EqualTo(2 / 3d).Within(1e-9));
                Assert.That(peaks.Saturated[0].LongestSeconds, Is.EqualTo(120), "deux points d'affilée de 60 s");
                Assert.That(peaks.TopHours.Single().Hour, Is.EqualTo(0));
            });
        }

        void Peaks_WhenTheHostPeaks_ShouldGiveItsPercentilesTheGuestsAtTheSameStepAndTheLoadOutsideThem()
        {
            // 8-core host: 1, 3.2 (peak), 2 cores. At 60 s: web (2 vCPUs) 2 + db (4 vCPUs) 1 = 3 vCPUs, hence 0.2 core outside VMs.
            var web = new PeakGuest(101, "web", "pve1", 2, 0, [Row(0, 0.5, 2), Row(60, 1, 2), Row(120, 0.25, 2)]);
            var db = new PeakGuest(102, "db", "pve1", 4, 0, [Row(0, 0.25, 4), Row(60, 0.25, 4), Row(120, 0.5, 4)]);
            var node = new PeakNode("pve1", [HostRow(0, 0.125, 1L << 20, 0.01), HostRow(60, 0.4, 3L << 30, 0.1), HostRow(120, 0.25, 2L << 30, 0.02)]);

            var n = LoadAnalysisRules.Peaks([node], [web, db], 0.95, TimeZoneInfo.Utc).Nodes.Single();

            Assert.Multiple(() =>
            {
                Assert.That(n.HostPeakCores, Is.EqualTo(3.2).Within(1e-9));
                Assert.That(n.HostP95Cores, Is.EqualTo(3.2).Within(1e-9), "3 points : le 95e centile est le plus haut");
                Assert.That(n.HostP99Cores, Is.EqualTo(3.2).Within(1e-9));
                Assert.That(n.HostPeakAt, Is.EqualTo(60));
                Assert.That(n.GuestVcpuAtHostPeak, Is.EqualTo(3).Within(1e-9), "somme des vCPU utilisés au même pas que le pic hôte");
                Assert.That(n.OutsideGuestsAtHostPeak, Is.EqualTo(0.2).Within(1e-9), "charge hors VM : 3,2 - 3");
                Assert.That(n.SwapPeak, Is.EqualTo(3d * (1L << 30)));
                Assert.That(n.IowaitPeak, Is.EqualTo(0.1));
                Assert.That(n.IowaitP95, Is.EqualTo(0.1));
            });
        }

        void Peaks_WhenThePointsCrossTheClockChangeOf25October_ShouldUseTheLocalHourOfEachPoint()
        {
            // Winter time on 25/10/2026 at 01:00 UTC: 23:00 UTC = 01:00 +02:00, 00:00 UTC = 02:00 +02:00, 01:00 UTC = 02:00 +01:00, 02:00 UTC = 03:00 +01:00.
            var guest = new PeakGuest(101, "web", "pve1", 4, 0,
                [Row(Utc(10, 24, 23), 0.25, 4), Row(Utc(10, 25, 0), 0.5, 4), Row(Utc(10, 25, 1), 0.75, 4), Row(Utc(10, 25, 2), 1, 4)]);

            var peaks = LoadAnalysisRules.Peaks([], [guest], 0.95, Paris);
            var text = LanguageScope.Render(Languages.English, () => McpMetricsRules.PeaksText("datacenter lab", "day", "MAX", peaks, 1, 0, 20, Paris));

            Assert.Multiple(() =>
            {
                Assert.That(peaks.TopHours.Select(h => h.Hour), Is.EqualTo(new[] { 3, 2, 1 }), "02h local compte deux points (avant et après le changement)");
                Assert.That(peaks.TopHours[1].Average, Is.EqualTo(2.5).Within(1e-9), "(2 + 3) / 2 vCPU à 02h local");
                Assert.That(peaks.TopDays.Single().Day, Is.EqualTo(DayOfWeek.Sunday));
                Assert.That(text, Does.Contain("at 2026-10-25 03:00 +01:00"), "après le changement : +01:00");
                Assert.That(LoadAnalysisRules.Local(Utc(10, 24, 23), Paris).ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo("2026-10-25 01:00 +02:00"), "avant : +02:00");
            });
        }

        void Visible_WhenTheTokenOnlyReads_ShouldHideTheWriteToolsAndKeepTheReads()
        {
            string[] reader = [UserRoles.Support];

            Assert.Multiple(() =>
            {
                Assert.That(McpToolVisibility.Visible("start_guest", reader), Is.False);
                Assert.That(McpToolVisibility.Visible("delete_guest", reader), Is.False);
                Assert.That(McpToolVisibility.Visible("get_history", reader), Is.True);
                Assert.That(McpToolVisibility.Visible("get_peaks", reader), Is.True);
                Assert.That(McpToolVisibility.Visible("start_guest", [UserRoles.DevOps]), Is.True);
                Assert.That(McpToolVisibility.Visible("list_templates", reader), Is.True, "outil du labo : ses propres contrôles");
            });
        }

        void Parse_WhenNumbersAreTextOrOnlyCapacitiesArePresent_ShouldKeepMeasuredPointsInTimeOrder()
        {
            var data = JsonDocument.Parse("""
                [{"time":120,"cpu":"0.5","maxcpu":4},{"time":60,"cpu":0.25,"maxcpu":4,"name":"x"},{"time":180,"maxcpu":4,"maxmem":1024}]
                """).RootElement;

            var rows = McpMetricsRules.Parse(data);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.Time), Is.EqualTo(new long[] { 60, 120 }), "point sans mesure (VM arrêtée) écarté");
                Assert.That(McpMetricsRules.Vcpu(rows[1]), Is.EqualTo(2), "CPU en vCPU : cpu × maxcpu");
                Assert.That(McpMetricsRules.Step(rows), Is.EqualTo(60));
            });
        }

        void Peaks_WhenTheNodeHasNoGuestOrNoMeasure_ShouldKeepTheNewFieldsEmptyOrZero()
        {
            var empty = LoadAnalysisRules.Peaks([new PeakNode("pve1", [HostRow(0, 0.5, 0, 0)]), new PeakNode("pve2", [])], [], 0.95, TimeZoneInfo.Utc).Nodes;

            Assert.Multiple(() =>
            {
                Assert.That(empty.Single(x => x.Node == "pve1").GuestVcpuAtHostPeak, Is.Zero, "aucune VM : tout est hors VM");
                Assert.That(empty.Single(x => x.Node == "pve1").OutsideGuestsAtHostPeak, Is.EqualTo(4));
                Assert.That(empty.Single(x => x.Node == "pve2").HostP95Cores, Is.Null);
                Assert.That(empty.Single(x => x.Node == "pve2").OutsideGuestsAtHostPeak, Is.Null);
                Assert.That(empty.Single(x => x.Node == "pve2").SwapPeak, Is.Null);
            });
        }

        void History_WhenAGuestHasPoints_ShouldWriteOneCompactLinePerPointWithTheStep()
        {
            var rows = new[] { Row(0, 0.5, 4, 2d * (1 << 30)), Row(60, 1, 4, 3d * (1 << 30)) };

            var french = LanguageScope.Render(Languages.French, () => McpMetricsRules.History("vm 101 web sur pve1", HistoryKind.Guest, "hour", "AVERAGE", rows));
            var english = LanguageScope.Render(Languages.English, () => McpMetricsRules.History("vm 101 web on pve1", HistoryKind.Guest, "hour", "AVERAGE", rows));

            Assert.Multiple(() =>
            {
                Assert.That(french.Split('\n'), Is.EqualTo(new[]
                {
                    "vm 101 web sur pve1 · hour AVERAGE · pas 60 s · 2 points · vcpus 4 · mem_max_gib -",
                    "time vcpu mem_gib disk_read_bps disk_write_bps net_in_bps net_out_bps",
                    "1970-01-01T00:00Z 2 2 - - - -",
                    "1970-01-01T00:01Z 4 3 - - - -"
                }), "texte en français, identifiants de colonnes en anglais");
                Assert.That(english.Split('\n')[0], Is.EqualTo("vm 101 web on pve1 · hour AVERAGE · step 60 s · 2 points · vcpus 4 · mem_max_gib -"));
                Assert.That(english.Split('\n')[1], Is.EqualTo(french.Split('\n')[1]), "colonnes identiques dans les deux langues");
            });
        }

        void PeaksText_WhenANodeHasTheNewFields_ShouldAppendThemAfterTheCurrentOnes()
        {
            var web = new PeakGuest(101, "web", "pve1", 2, 0, [Row(Utc(10, 13, 11), 1, 2)]);
            var node = new PeakNode("pve1", [HostRow(Utc(10, 13, 11), 0.4, 3L << 30, 0.1)]);
            var peaks = LoadAnalysisRules.Peaks([node], [web], 0.95, Paris);

            var line = LanguageScope.Render(Languages.English, () => McpMetricsRules.PeaksText("datacenter lab", "month", "MAX", peaks, 1, 0, 20, Paris))
                .Split('\n').Single(l => l.StartsWith("node pve1", StringComparison.Ordinal));
            var ligne = LanguageScope.Render(Languages.French, () => McpMetricsRules.PeaksText("datacenter lab", "month", "MAX", peaks, 1, 0, 20, Paris))
                .Split('\n').Single(l => l.StartsWith("nœud pve1", StringComparison.Ordinal));

            Assert.That(ligne, Does.StartWith("nœud pve1 : cœurs 8 · VM 1 · vCPU alloués 2 · pic de vCPU des VM 2 le 2026-10-13 13:00 +02:00 · p95 2 · p99 2 · pic de cœurs de l'hôte 3.2 · ")
                .And.EndWith(" · pic de swap utilisé 3 Gio · pic d'iowait 10 % · p95 10 %"), "même ligne en français");
            Assert.That(line, Does.EndWith(" · host ram used peak - / - GiB · host cores used p95 3.2 · p99 3.2 · at host peak (2026-10-13 13:00 +02:00): host cores 3.2 · " +
                                           "guest vcpu 2 · outside guests 1.2 · swap used peak 3 GiB · iowait peak 10 % · p95 10 %"));
            Assert.That(line, Does.StartWith("node pve1: cores 8 · guests 1 · vcpu allocated 2 · guest vcpu used peak 2 at 2026-10-13 13:00 +02:00 · p95 2 · p99 2 · host cores used peak 3.2 · "),
                "champs actuels inchangés et dans le même ordre");
        }

        void Percentile_WhenThereAreHundredValues_ShouldTakeTheNearestRank()
        {
            var values = Enumerable.Range(1, 100).Select(v => (double)v).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(McpMetricsRules.Percentile(values, 0.95), Is.EqualTo(95));
                Assert.That(McpMetricsRules.Percentile(values, 0.99), Is.EqualTo(99));
                Assert.That(McpMetricsRules.Percentile([], 0.95), Is.Zero);
            });
        }

        void PeaksText_WhenThePeakIsInSummer_ShouldWriteTheParisDateWithItsSummerOffset()
        {
            var guest = new PeakGuest(101, "web", "pve1", 2, 0, [Row(Utc(10, 13, 10), 0.5, 2), Row(Utc(10, 13, 11), 1, 2), Row(Utc(10, 13, 12), 0.5, 2)]);
            var peaks = LoadAnalysisRules.Peaks([], [guest], 0.95, Paris);

            var text = LanguageScope.Render(Languages.English, () => McpMetricsRules.PeaksText("datacenter lab", "month", "MAX", peaks, 1, 0, 20, Paris));
            var texte = LanguageScope.Render(Languages.French, () => McpMetricsRules.PeaksText("datacenter lab", "month", "MAX", peaks, 1, 0, 20, Paris));

            Assert.That(text, Does.Contain("peak 2 at 2026-10-13 13:00 +02:00"), "11:00 UTC en octobre : 13:00 +02:00, jamais +01:00 fixe");
            Assert.That(texte, Does.Contain("pic 2 le 2026-10-13 13:00 +02:00"));
        }

        void PeaksText_WhenFrench_ShouldNotMixEnglishProseNorEnglishDayNames()
        {
            var web = new PeakGuest(101, "web", "pve1", 2, 0, [Row(Utc(10, 25, 10), 1, 2), Row(Utc(10, 25, 11), 1, 2)]);
            var peaks = LoadAnalysisRules.Peaks([], [web], 0.95, Paris);

            var french = LanguageScope.Render(Languages.French, () => McpMetricsRules.PeaksText("datacenter lab", "week", "MAX", peaks, 1, 2, 20, Paris));
            var english = LanguageScope.Render(Languages.English, () => McpMetricsRules.PeaksText("datacenter lab", "week", "MAX", peaks, 1, 2, 20, Paris));

            Assert.Multiple(() =>
            {
                Assert.That(french, Does.Contain("pas ").And.Contain(" · 1 VM · 2 illisibles").And.Contain("heures les plus chargées").And.Contain("jours les plus chargés (vCPU moyens) : dimanche")
                    .And.Contain("VM au maximum de leurs vCPU : 1").And.Contain("web (VMID 101, pve1, 2 vCPU) : 100 % des points · plus long 120 min"));
                Assert.That(french, Does.Not.Contain("step").And.Not.Contain("busiest").And.Not.Contain("guests").And.Not.Contain("Sunday").And.Not.Contain("unreadable"));
                Assert.That(english, Does.Contain("step ").And.Contain(" · 1 guests · 2 unreadable").And.Contain("busiest hours").And.Contain("busiest days (avg vCPU): Sunday")
                    .And.Contain("guests at their vCPU count: 1").And.Contain("web (VMID 101, pve1, 2 vCPU): 100 % of points · longest 120 min"));
                Assert.That(english, Does.Not.Contain("pas ").And.Not.Contain("illisibles").And.Not.Contain("heures"));
            });
        }

        void CephText_WhenFrenchOrEnglish_ShouldWriteOneLanguageAndKeepTheIdentifiers()
        {
            var overview = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc1", "Labo", DatacenterProtection.Production), Installed = true, Health = "HEALTH_WARN", Release = "squid",
                Checks = [new CephCheckDto { Code = "OSD_DOWN", Severity = "HEALTH_WARN", Message = "1 osds down", Muted = true }],
                Pools = [new CephPoolDto { Name = "rbd", Applications = ["rbd"], Osds = 3 }]
            };

            var french = LanguageScope.Render(Languages.French, () => InfraMcpMetrics.CephText(overview));
            var english = LanguageScope.Render(Languages.English, () => InfraMcpMetrics.CephText(overview));

            Assert.Multiple(() =>
            {
                Assert.That(french, Does.Contain("contrôle OSD_DOWN (HEALTH_WARN, muet) : 1 osds down").And.Contain("E/S : lecture 0 o/s").And.Contain("pool rbd (-, rbd) : OSD 3")
                    .And.Contain("Débit et IOPS par pool"));
                Assert.That(french, Does.Not.Contain("check ").And.Not.Contain("io: read").And.Not.Contain("Per-pool"));
                Assert.That(english, Does.Contain("check OSD_DOWN (HEALTH_WARN, muted): 1 osds down").And.Contain("io: read 0 B/s").And.Contain("pool rbd (-, rbd): osds 3")
                    .And.Contain("Per-pool throughput and IOPS"));
                Assert.That(english, Does.Not.Contain("contrôle").And.Not.Contain("Débit"));
            });
        }

        void Pressure_WhenProxmoxGivesNoPressure_ShouldBeNull()
        {
            Assert.That(McpMetricsRules.Pressure([Row(0, 0.5, 4)]), Is.Null, "Proxmox VE 8 : pas de pression");
        }
    }

    private static TimeZoneInfo Paris => TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");

    private static long Utc(int month, int day, int hour) => new DateTimeOffset(2026, month, day, hour, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static RrdRow HostRow(long time, double cpu, double swap, double iowait) =>
        new(time, new Dictionary<string, double> { ["cpu"] = cpu, ["maxcpu"] = 8, ["swapused"] = swap, ["iowait"] = iowait });
}
