using System.IO.Compression;
using System.Text;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Load and optimization" report: pure core (heat map, episodes, RAM, coverage) and zip of the raw data.</summary>
[TestFixture]
public sealed class LoadReportRulesTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");

    private static long Utc(int month, int day, int hour, int minute = 0) => new DateTimeOffset(2026, month, day, hour, minute, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static RrdRow Row(long time, double cpu, double maxcpu, double? mem = null, double? maxmem = null)
    {
        var values = new Dictionary<string, double> { ["cpu"] = cpu, ["maxcpu"] = maxcpu };
        if (mem is { } m)
            values["mem"] = m;
        if (maxmem is { } x)
            values["maxmem"] = x;
        return new RrdRow(time, values);
    }

    private static PeakGuest Guest(int id, string node, int vcpus, long mem, string status, params RrdRow[] rows) =>
        new(id, "vm" + id, node, vcpus, mem, rows, status);

    private static LoadReportContext Context(string timeframe = "month", string cf = "MAX") =>
        new(timeframe, cf, null, 0.95, 105, _Paris, new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("BlockAndInventory_WhenSpecsRead_ShouldCarryThemOnTheHostAndAppendColumnsToTheInventory", () => { BlockAndInventory_WhenSpecsRead_ShouldCarryThemOnTheHostAndAppendColumnsToTheInventory(); return Task.CompletedTask; }),
            ("Zip_WhenTwoDatacenters_ShouldHaveTheFiveFilesPerDatacenterWithTheLongFormatColumnsAndNoSecret", Zip_WhenTwoDatacenters_ShouldHaveTheFiveFilesPerDatacenterWithTheLongFormatColumnsAndNoSecret),
            ("Block_WhenCephIsRead_ShouldGiveHealthRawCapacityAndOsdsSlowestFirst", () => { Block_WhenCephIsRead_ShouldGiveHealthRawCapacityAndOsdsSlowestFirst(); return Task.CompletedTask; }),
            ("Block_WhenTheCfIsMax_ShouldGiveVcpuPerNodeAndClusterWithTheUpperBoundFlagAndRunningAllocation", () => { Block_WhenTheCfIsMax_ShouldGiveVcpuPerNodeAndClusterWithTheUpperBoundFlagAndRunningAllocation(); return Task.CompletedTask; }),
            ("GuestMemories_WhenPeaksVary_ShouldSortByPeakOverAllocatedAndKeepTheRawValueAboveAllocated", () => { GuestMemories_WhenPeaksVary_ShouldSortByPeakOverAllocatedAndKeepTheRawValueAboveAllocated(); return Task.CompletedTask; }),
            ("GuestMemories_WhenSomePointsExceedTheThreshold_ShouldDateThePeakAndCountPointsAbove", () => { GuestMemories_WhenSomePointsExceedTheThreshold_ShouldDateThePeakAndCountPointsAbove(); return Task.CompletedTask; }),
            ("Heatmap_WhenSeveralPointsFallInTheSameSlot_ShouldGiveTheirAverageTheMaximumItsDateAndTheCount", () => { Heatmap_WhenSeveralPointsFallInTheSameSlot_ShouldGiveTheirAverageTheMaximumItsDateAndTheCount(); return Task.CompletedTask; }),
            ("Episodes_WhenAGuestReachesItsVcpusInTwoStretches_ShouldCountEpisodesTotalAndLongest", () => { Episodes_WhenAGuestReachesItsVcpusInTwoStretches_ShouldCountEpisodesTotalAndLongest(); return Task.CompletedTask; }),
            ("Cover_WhenTheRrdIsShorterThanRequested_ShouldWarn", () => { Cover_WhenTheRrdIsShorterThanRequested_ShouldWarn(); return Task.CompletedTask; }),
            ("Block_WhenAGuestAllocatedRamIsExceeded_ShouldKeepItInTheListAndInTheSeparateOne", () => { Block_WhenAGuestAllocatedRamIsExceeded_ShouldKeepItInTheListAndInTheSeparateOne(); return Task.CompletedTask; }),
            ("Heatmap_WhenThePointsCrossTheClockChangeOf25October_ShouldPutBothTwoOClockHoursInTheSameSlot", () => { Heatmap_WhenThePointsCrossTheClockChangeOf25October_ShouldPutBothTwoOClockHoursInTheSameSlot(); return Task.CompletedTask; }),
            ("Report_WhenSeveralDatacenters_ShouldGiveOneBlockEachWithoutSummingThem", () => { Report_WhenSeveralDatacenters_ShouldGiveOneBlockEachWithoutSummingThem(); return Task.CompletedTask; }),
            ("Episodes_WhenAnRrdHoleSeparatesTwoSaturatedPoints_ShouldCountTwoEpisodes", () => { Episodes_WhenAnRrdHoleSeparatesTwoSaturatedPoints_ShouldCountTwoEpisodes(); return Task.CompletedTask; }),
            ("Block_WhenOneNodeIsFiltered_ShouldMarkTheClusterRowAsPartial", () => { Block_WhenOneNodeIsFiltered_ShouldMarkTheClusterRowAsPartial(); return Task.CompletedTask; }),
            ("Block_WhenTheDatacenterCouldNotBeRead_ShouldGiveAnEmptyBlockWithTheError", () => { Block_WhenTheDatacenterCouldNotBeRead_ShouldGiveAnEmptyBlockWithTheError(); return Task.CompletedTask; }),
            ("Zip_WhenTwoDatacenterNamesCleanToTheSameFolder_ShouldSuffixTheirIdentifiers", Zip_WhenTwoDatacenterNamesCleanToTheSameFolder_ShouldSuffixTheirIdentifiers),
            ("Inventory_WhenAnameLooksLikeAFormula_ShouldBePrefixed", () => { Inventory_WhenAnameLooksLikeAFormula_ShouldBePrefixed(); return Task.CompletedTask; }),
            ("Episodes_WhenPointsAreMissingBetweenTwoSaturatedOnes_ShouldCutAtTheGap", () => { Episodes_WhenPointsAreMissingBetweenTwoSaturatedOnes_ShouldCutAtTheGap(); return Task.CompletedTask; }),
            ("Zip_WhenAWriteOnlyStreamIsGiven_ShouldWriteWithoutSeeking", Zip_WhenAWriteOnlyStreamIsGiven_ShouldWriteWithoutSeeking),
            ("Zip_WhenOneDatacenter_ShouldPutTheFilesAtTheRoot", Zip_WhenOneDatacenter_ShouldPutTheFilesAtTheRoot),
            ("AboveAllocated_WhenThePeakIsExactlyTheThreshold_ShouldNotList", () => { AboveAllocated_WhenThePeakIsExactlyTheThreshold_ShouldNotList(); return Task.CompletedTask; }),
            ("MissingPoints_WhenAPointIsMissingInTheSeries_ShouldCountIt", () => { MissingPoints_WhenAPointIsMissingInTheSeries_ShouldCountIt(); return Task.CompletedTask; }),
            ("Episodes_WhenAGuestNeverReachesItsVcpus_ShouldBeNull", () => { Episodes_WhenAGuestNeverReachesItsVcpus_ShouldBeNull(); return Task.CompletedTask; }),
            ("Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep (60L)", () => { Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep(60L); return Task.CompletedTask; }),
            ("Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep (1800L)", () => { Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep(1800L); return Task.CompletedTask; }),
            ("Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep (21600L)", () => { Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep(21600L); return Task.CompletedTask; }));

        void BlockAndInventory_WhenSpecsRead_ShouldCarryThemOnTheHostAndAppendColumnsToTheInventory()
        {
            var specs = new NodeHardwareSpecs
            {
                Cpu = new NodeCpuSpecs { Model = "Xeon Gold 6330 CPU @ 2.00GHz", NominalMhz = 2000, CurrentMhz = 2100 },
                Ram = new NodeRamSpecs { TotalBytes = 1, Type = "DDR4", SpeedMtPerSecond = 3200, Modules = 8 },
                Disks = [new NodeDiskSpecs { Name = "nvme0n1", Kind = "NVMe", SizeBytes = 100 }]
            };
            var basis = TwoNodesInput("dc1", "Lab");
            var input = basis with
            {
                Analysis = basis.Analysis! with
                {
                    InventoryNodes =
                    [
                        new NodeSummary { DatacenterId = "dc1", DatacenterName = "Lab", Name = "pve1", Status = "online", CpuCores = 8 },
                        new NodeSummary { DatacenterId = "dc1", DatacenterName = "Lab", Name = "pve2", Status = "online", CpuCores = 8 }
                    ]
                },
                Specs = new Dictionary<string, NodeHardwareSpecs?> { ["pve1"] = specs, ["pve2"] = null }
            };

            var block = LoadReportRules.Block(input, new LoadReportContext("week", "MAX", null, 0.95, 105, _Paris, DateTimeOffset.UnixEpoch));
            var lines = LoadReportRules.Inventory(input).Split('\n');

            Assert.Multiple(() =>
            {
                Assert.That(block.Hosts.Single(h => h.Node == "pve1").Specs, Is.SameAs(specs));
                Assert.That(block.Hosts.Single(h => h.Node == "pve2").Specs, Is.Null);
                Assert.That(lines[0], Does.StartWith("datacenter,noeud,type,id,nom,statut,vcpu,cores,ram_octets,").And.EndWith(",cpu_modele,cpu_mhz_nominal,cpu_mhz_courant,ram_type,ram_vitesse_mts,ram_barrettes,disques"));
                Assert.That(lines.Single(l => l.StartsWith("Lab,pve1,node,", StringComparison.Ordinal)), Does.EndWith(",Xeon Gold 6330 CPU @ 2.00GHz,2000,2100,DDR4,3200,8,nvme0n1:NVMe:100"));
                Assert.That(lines.Single(l => l.StartsWith("Lab,pve2,node,", StringComparison.Ordinal)), Does.EndWith(",,,,,,,"), "illisible : colonnes vides");
            });
        }

        async Task Zip_WhenTwoDatacenters_ShouldHaveTheFiveFilesPerDatacenterWithTheLongFormatColumnsAndNoSecret()
        {
            var zip = await ZipBytes([TwoNodesInput("dc1", "Lab"), TwoNodesInput("dc2", "Prod")]);

            using var archive = new ZipArchive(new MemoryStream(zip));
            string Read(string name)
            {
                using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
                return reader.ReadToEnd();
            }

            var names = archive.Entries.Select(e => e.FullName).Order().ToList();
            var vm = Read("Lab/vm-metrics.csv").Split('\n');
            Assert.Multiple(() =>
            {
                Assert.That(names, Is.EqualTo(new[]
                {
                    "Lab/ceph.csv", "Lab/inventaire.csv", "Lab/node-metrics.csv", "Lab/source.txt", "Lab/vm-metrics.csv",
                    "Prod/ceph.csv", "Prod/inventaire.csv", "Prod/node-metrics.csv", "Prod/source.txt", "Prod/vm-metrics.csv"
                }));
                Assert.That(vm[0], Is.EqualTo("horodatage_utc,noeud,id,metrique,valeur,type,timeframe,cf,pas_s"));
                Assert.That(vm[1], Is.EqualTo($"2026-10-13T11:00:00Z,pve1,101,cpu,1,qemu,month,MAX,3600"));
                Assert.That(Read("Lab/node-metrics.csv"), Does.Contain(",pve1,pve1,cpu,0.5,node,month,MAX,3600"));
                Assert.That(Read("Lab/source.txt"), Does.Contain("pas_reel_s: 3600").And.Contain("pas_manquants_par_serie:").And.Contain("qemu 101: 0"));
                Assert.That(Read("Lab/ceph.csv"), Is.EqualTo("horodatage_utc,rubrique,nom,metrique,valeur\n"));
                Assert.That(string.Join('\n', names.Select(Read)), Does.Not.Contain("token").And.Not.Contain("secret").And.Not.Contain("TokenSecret"));
            });
        }

        void Block_WhenCephIsRead_ShouldGiveHealthRawCapacityAndOsdsSlowestFirst()
        {
            var ceph = new CephOverviewDto
            {
                Datacenter = new DatacenterRef("dc1", "Lab", DatacenterProtection.Test), Installed = true, Health = "HEALTH_WARN",
                Capacity = new CephCapacityDto { Total = 1000, Used = 250 },
                Pgs = new CephPgSummaryDto { ReadBytesPerSecond = 10, WriteBytesPerSecond = 20, ReadOpsPerSecond = 3, WriteOpsPerSecond = 4 },
                Hosts = [new CephOsdHostDto { Name = "pve1", Osds = [new CephOsdDto { Id = 0, Name = "osd.0", CommitLatencyMs = 2 }, new CephOsdDto { Id = 1, Name = "osd.1", CommitLatencyMs = 9 }] }]
            };
            var at = new DateTimeOffset(2026, 10, 26, 11, 30, 0, TimeSpan.Zero);
            var input = TwoNodesInput("dc1", "Lab") with { Ceph = ceph, CephReadAt = at };

            var block = LoadReportRules.Block(input, Context());

            Assert.Multiple(() =>
            {
                Assert.That(block.Ceph.Health, Is.EqualTo("HEALTH_WARN"));
                Assert.That(block.Ceph.RawUsed, Is.EqualTo(250));
                Assert.That(block.Ceph.ReadAt, Is.EqualTo(at), "instantané à");
                Assert.That(block.Ceph.Osds.Select(o => o.Name), Is.EqualTo(new[] { "osd.1", "osd.0" }));
                Assert.That(block.Ceph.WriteOpsPerSecond, Is.EqualTo(4));
            });
        }

        void Block_WhenTheCfIsMax_ShouldGiveVcpuPerNodeAndClusterWithTheUpperBoundFlagAndRunningAllocation()
        {
            var block = LoadReportRules.Block(TwoNodesInput("dc1", "Lab"), Context());

            Assert.Multiple(() =>
            {
                Assert.That(block.Cluster.Cores, Is.EqualTo(16));
                Assert.That(block.Cluster.AllocatedAll, Is.EqualTo(6));
                Assert.That(block.Cluster.AllocatedRunning, Is.EqualTo(4), "web arrêtée");
                Assert.That(block.Cluster.RatioAll, Is.EqualTo(6 / 16d));
                Assert.That(block.Cluster.PeakVcpu, Is.EqualTo(5).Within(1e-9), "4 + 1 vCPU au même point");
                Assert.That(block.Cluster.PeakAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(Utc(10, 13, 11))));
                Assert.That(block.Cluster.UpperBound, Is.True, "MAX : majorant");
                Assert.That(block.Cluster.HostPeakCores, Is.EqualTo(5).Within(1e-9), "somme des hôtes au même point (4 + 1), pas des pics (4 + 2)");
                Assert.That(block.Cluster.OutsideGuestsAtHostPeak, Is.EqualTo(0).Within(1e-9), "5 cœurs hôtes - 5 vCPU des VM");
                Assert.That(block.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "pve1", "pve2" }));
                Assert.That(block.Nodes[0].AllocatedRunning, Is.EqualTo(4));
                Assert.That(block.Nodes[1].AllocatedRunning, Is.Zero);
                Assert.That(LoadReportRules.Block(TwoNodesInput("dc1", "Lab"), Context(cf: "AVERAGE")).Cluster.UpperBound, Is.False);
            });
        }

        void GuestMemories_WhenPeaksVary_ShouldSortByPeakOverAllocatedAndKeepTheRawValueAboveAllocated()
        {
            const long gib = 1L << 30;
            // vm-win1: 4 GiB allocated, the RRD goes up to 8.06 GiB (kept as is); web: 4 GiB, peak 2 GiB; db: 8 GiB, peak 7.6 GiB (95%).
            var win = Guest(101, "pve1", 4, 4 * gib, "running", Row(0, 0.1, 4, 8.06 * gib), Row(60, 0.1, 4, 4 * gib));
            var web = Guest(102, "pve1", 2, 4 * gib, "stopped", Row(0, 0.1, 2, 1 * gib), Row(60, 0.1, 2, 2 * gib));
            var db = Guest(103, "pve2", 4, 8 * gib, "running", Row(0, 0.1, 4, 7.6 * gib));

            var memories = LoadAnalysisRules.GuestMemories([web, db, win]);
            var above = LoadAnalysisRules.AboveAllocated(memories, 105);

            Assert.Multiple(() =>
            {
                Assert.That(memories.Select(m => m.Guest.VmId), Is.EqualTo(new[] { 101, 103, 102 }), "pic / allouée décroissant");
                Assert.That(memories[0].Peak, Is.EqualTo(8.06 * gib), "valeur RRD brute, jamais bornée");
                Assert.That(memories[0].PeakRatio, Is.EqualTo(8.06 / 4).Within(1e-9));
                Assert.That(memories[0].Average, Is.EqualTo((8.06 + 4) / 2 * gib).Within(1));
                Assert.That(above.Select(m => m.Guest.VmId), Is.EqualTo(new[] { 101 }), "seuil > 105 % : 95 % n'y est pas");
                Assert.That(LoadAnalysisRules.AboveAllocated(memories, 200).Select(m => m.Guest.VmId), Is.EqualTo(new[] { 101 }), "201 % > 200 %");
                Assert.That(LoadAnalysisRules.AboveAllocated(memories, 210), Is.Empty);
            });
        }

        void GuestMemories_WhenSomePointsExceedTheThreshold_ShouldDateThePeakAndCountPointsAbove()
        {
            const long gib = 1L << 30;
            var guest = Guest(101, "pve1", 4, 4 * gib, "running", Row(Utc(10, 13, 11), 0.1, 4, 4 * gib), Row(Utc(10, 13, 12), 0.1, 4, 8.06 * gib),
                Row(Utc(10, 13, 13), 0.1, 4, 4.5 * gib), Row(Utc(10, 13, 14), 0.1, 4, 2 * gib));

            var memory = LoadAnalysisRules.GuestMemories([guest], 105)[0];
            var dto = LoadReportRules.Block(TwoNodesInput("dc1", "Lab"), new LoadReportContext("week", "MAX", null, 0.95, 105, _Paris, DateTimeOffset.UnixEpoch))
                .MemoryAboveAllocated.Single();

            Assert.Multiple(() =>
            {
                Assert.That(memory.PeakAt, Is.EqualTo(Utc(10, 13, 12)), "date du point le plus haut");
                Assert.That(memory.PointsAbove, Is.EqualTo(2), "8,06 et 4,5 Gio dépassent 105 % de 4 Gio");
                Assert.That(memory.Points, Is.EqualTo(4));
                Assert.That(dto.PeakAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(Utc(10, 13, 11))), "le DTO porte la date du pic");
                Assert.That((dto.PointsAbove, dto.Points), Is.EqualTo((1, 2)), "seuil de 105 % : 8,06 Gio seulement");
                Assert.That(LoadReportDisplay.PointsAbove(dto), Is.EqualTo("1 sur 2"));
            });
        }

        void Heatmap_WhenSeveralPointsFallInTheSameSlot_ShouldGiveTheirAverageTheMaximumItsDateAndTheCount()
        {
            // Monday 12/10/2026: 10:00 and 10:30 UTC = 12:00 and 12:30 in Paris (summer); the following Monday at 10:00 UTC = 12:00.
            var guest = Guest(101, "pve1", 4, 0, "running", Row(Utc(10, 12, 10), 0.25, 4), Row(Utc(10, 12, 10, 30), 0.75, 4), Row(Utc(10, 19, 10), 0.5, 4));

            var cells = LoadAnalysisRules.Heatmap([guest], _Paris);

            var noon = cells.Single();
            Assert.Multiple(() =>
            {
                Assert.That(noon.Day, Is.EqualTo(DayOfWeek.Monday));
                Assert.That(noon.Hour, Is.EqualTo(12), "heure de Paris, pas UTC");
                Assert.That(noon.Points, Is.EqualTo(3));
                Assert.That(noon.Average, Is.EqualTo(2).Within(1e-9), "(1 + 3 + 2) / 3 vCPU");
                Assert.That(noon.Max, Is.EqualTo(3));
                Assert.That(noon.MaxAt, Is.EqualTo(Utc(10, 12, 10, 30)));
            });
        }

        void Episodes_WhenAGuestReachesItsVcpusInTwoStretches_ShouldCountEpisodesTotalAndLongest()
        {
            // 4 vCPUs, 95% threshold: at the threshold at points 2, 3, 4 then 7 (1800 s interval).
            double[] cpu = [0.1, 0.2, 1, 0.98, 1, 0.3, 0.2, 0.96, 0.1];
            var guest = Guest(101, "pve1", 4, 0, "running", [.. cpu.Select((c, i) => Row(i * 1800L, c, 4))]);

            var episodes = LoadAnalysisRules.Episodes(guest, 0.95, 1800)!;

            Assert.Multiple(() =>
            {
                Assert.That(episodes.Episodes, Is.EqualTo(2));
                Assert.That(episodes.Share, Is.EqualTo(4 / 9d).Within(1e-9));
                Assert.That(episodes.TotalSeconds, Is.EqualTo(4 * 1800));
                Assert.That(episodes.LongestSeconds, Is.EqualTo(3 * 1800));
            });
        }

        void Cover_WhenTheRrdIsShorterThanRequested_ShouldWarn()
        {
            var day = 86400L;
            PeakNode Node(int days) => new("pve1", [.. Enumerable.Range(0, days).Select(i => Row(i * day, 0.1, 8))]);

            var full = LoadAnalysisRules.Cover([Node(31)], [], "month", day);
            var shorter = LoadAnalysisRules.Cover([Node(10)], [], "month", day);

            Assert.Multiple(() =>
            {
                Assert.That(full.Short, Is.False);
                Assert.That(shorter.Short, Is.True, "9 jours lus pour 30 demandés");
                Assert.That(shorter.Seconds, Is.EqualTo(9 * day));
                Assert.That(LoadAnalysisRules.Cover([], [], "month", null), Is.EqualTo(new LoadAnalysisRules.Coverage(null, null, 0, false)));
            });
        }

        void Block_WhenAGuestAllocatedRamIsExceeded_ShouldKeepItInTheListAndInTheSeparateOne()
        {
            var block = LoadReportRules.Block(TwoNodesInput("dc1", "Lab"), Context());

            Assert.Multiple(() =>
            {
                Assert.That(block.MemoryGuests.Select(m => m.VmId), Is.EqualTo(new[] { 101, 102 }));
                Assert.That(block.MemoryGuests[0].Peak, Is.EqualTo(8.06 * (1L << 30)), "valeur brute");
                Assert.That(block.MemoryGuests[0].Status, Is.EqualTo("running"));
                Assert.That(block.MemoryAboveAllocated.Select(m => m.VmId), Is.EqualTo(new[] { 101 }));
                Assert.That(block.MemoryNodes.Single(n => n.Node == "pve1").KsmSharedBytes, Is.EqualTo(512d * (1 << 20)), "KSM à la lecture");
                Assert.That(block.MemoryNodes.Single(n => n.Node == "pve2").KsmSharedBytes, Is.Null);
            });
        }

        void Heatmap_WhenThePointsCrossTheClockChangeOf25October_ShouldPutBothTwoOClockHoursInTheSameSlot()
        {
            // 25/10/2026: 00:30 UTC = 02:30 +02:00; 01:30 UTC = 02:30 +01:00 (winter time); 23:30 UTC the day before = 01:30 +02:00.
            var guest = Guest(101, "pve1", 4, 0, "running",
                Row(Utc(10, 24, 23, 30), 0.25, 4), Row(Utc(10, 25, 0, 30), 0.5, 4), Row(Utc(10, 25, 1, 30), 1, 4));

            var cells = LoadAnalysisRules.Heatmap([guest], _Paris);

            Assert.Multiple(() =>
            {
                Assert.That(cells.Select(c => (c.Day, c.Hour)), Is.EqualTo(new[] { (DayOfWeek.Sunday, 1), (DayOfWeek.Sunday, 2) }));
                Assert.That(cells[1].Points, Is.EqualTo(2), "02h compte les deux passages");
                Assert.That(cells[1].Average, Is.EqualTo(3).Within(1e-9), "(2 + 4) / 2");
            });
        }

        void Report_WhenSeveralDatacenters_ShouldGiveOneBlockEachWithoutSummingThem()
        {
            var report = LoadReportRules.Report([TwoNodesInput("dc1", "Lab"), TwoNodesInput("dc2", "Prod")], Context());

            Assert.Multiple(() =>
            {
                Assert.That(report.Datacenters.Select(d => d.DatacenterName), Is.EqualTo(new[] { "Lab", "Prod" }));
                Assert.That(report.Datacenters.Select(d => d.Cluster.PeakVcpu), Is.All.EqualTo(5).Within(1e-9), "pas de 10");
                Assert.That(report.RamAboveAllocatedPercent, Is.EqualTo(105));
                Assert.That(report.RequestedSeconds, Is.EqualTo(30 * 86400));
            });
        }

        void Episodes_WhenAnRrdHoleSeparatesTwoSaturatedPoints_ShouldCountTwoEpisodes()
        {
            // Point 2 saturated, point 3 without a value (gap), point 4 saturated: two one-point episodes, not one of two.
            var rows = new[] { Row(0, 1, 4), Row(1800, 1, 4), new RrdRow(3600, new Dictionary<string, double>()), Row(5400, 1, 4) };

            var episodes = LoadAnalysisRules.Episodes(Guest(101, "pve1", 4, 0, "running", rows), 0.95, 1800)!;

            Assert.Multiple(() =>
            {
                Assert.That(episodes.Episodes, Is.EqualTo(2));
                Assert.That(episodes.LongestSeconds, Is.EqualTo(2 * 1800), "les deux premiers points restent un seul épisode");
            });
        }

        void Block_WhenOneNodeIsFiltered_ShouldMarkTheClusterRowAsPartial()
        {
            var input = TwoNodesInput("dc1", "Lab");

            var all = LoadReportRules.Block(input, Context());
            var filtered = LoadReportRules.Block(input, Context() with { Node = "pve1" });

            Assert.Multiple(() =>
            {
                Assert.That(all.Cluster.Partial, Is.False);
                Assert.That(filtered.Cluster.Partial, Is.True, "ligne « Cluster » = total partiel du seul nœud filtré");
            });
        }

        void Block_WhenTheDatacenterCouldNotBeRead_ShouldGiveAnEmptyBlockWithTheError()
        {
            var block = LoadReportRules.Block(new LoadDatacenterInput("dc1", "Lab", null, new Dictionary<string, double?>(), null, DateTimeOffset.UnixEpoch, "injoignable"),
                Context());

            Assert.Multiple(() =>
            {
                Assert.That(block.Error, Is.EqualTo("injoignable"));
                Assert.That(block.Nodes, Is.Empty);
            });
        }

        async Task Zip_WhenTwoDatacenterNamesCleanToTheSameFolder_ShouldSuffixTheirIdentifiers()
        {
            var zip = await ZipBytes([TwoNodesInput("dc1", "DC A"), TwoNodesInput("dc2", "DC_A"), TwoNodesInput("dc3", "Prod")]);

            using var archive = new ZipArchive(new MemoryStream(zip));
            var folders = archive.Entries.Select(e => e.FullName.Split('/')[0]).Distinct().Order().ToList();

            Assert.That(folders, Is.EqualTo(new[] { "DC_A-dc1", "DC_A-dc2", "Prod" }));
        }

        void Inventory_WhenAnameLooksLikeAFormula_ShouldBePrefixed()
        {
            var web = new GuestSummary { DatacenterId = "dc1", DatacenterName = "Lab", VmId = 5, Name = "=cmd()", Node = "pve1", Status = "running", CpuCores = 2 };
            var input = TwoNodesInput("dc1", "Lab") with { Analysis = TwoNodesInput("dc1", "Lab").Analysis! with { InventoryGuests = [web] } };

            var csv = LoadReportRules.Inventory(input);

            Assert.That(csv.Split('\n')[1], Is.EqualTo("Lab,pve1,qemu,5,'=cmd(),running,2,,0"));
        }

        void Episodes_WhenPointsAreMissingBetweenTwoSaturatedOnes_ShouldCutAtTheGap()
        {
            var rows = new[] { Row(0, 1, 4), Row(1800, 1, 4), Row(9000, 1, 4), Row(10800, 1, 4) };

            var episodes = LoadAnalysisRules.Episodes(Guest(101, "pve1", 4, 0, "running", rows), 0.95, 1800)!;

            Assert.That(episodes.Episodes, Is.EqualTo(2));
        }

        async Task Zip_WhenAWriteOnlyStreamIsGiven_ShouldWriteWithoutSeeking()
        {
            using var stream = new WriteOnlyStream();

            await LoadReportRules.ZipAsync([TwoNodesInput("dc1", "Lab")], Context(), stream, CancellationToken.None);

            Assert.That(stream.Written, Is.GreaterThan(0), "écrit au fil de l'eau dans un flux sans retour en arrière (comme une réponse HTTP)");
        }

        async Task Zip_WhenOneDatacenter_ShouldPutTheFilesAtTheRoot()
        {
            var zip = await ZipBytes([TwoNodesInput("dc1", "Lab")]);

            using var archive = new ZipArchive(new MemoryStream(zip));
            Assert.That(archive.Entries.Select(e => e.FullName), Does.Contain("inventaire.csv").And.Contain("source.txt"));
        }

        void AboveAllocated_WhenThePeakIsExactlyTheThreshold_ShouldNotList()
        {
            var guest = Guest(101, "pve1", 2, 100, "running", Row(0, 0.1, 2, 105));

            Assert.That(LoadAnalysisRules.AboveAllocated(LoadAnalysisRules.GuestMemories([guest]), 105), Is.Empty, "strictement au-dessus");
        }

        void MissingPoints_WhenAPointIsMissingInTheSeries_ShouldCountIt()
        {
            var rows = new[] { Row(0, 0.1, 2), Row(60, 0.1, 2), Row(180, 0.1, 2), Row(240, 0.1, 2) };

            Assert.That(LoadAnalysisRules.MissingPoints(rows, 60), Is.EqualTo(1));
        }

        void Episodes_WhenAGuestNeverReachesItsVcpus_ShouldBeNull() =>
            Assert.That(LoadAnalysisRules.Episodes(Guest(101, "pve1", 4, 0, "running", Row(0, 0.5, 4), Row(60, 0.6, 4)), 0.95, 60), Is.Null);

        void Step_WhenTheRrdUsesAStep_ShouldGiveTheRealStep(long step) =>
            Assert.That(McpMetricsRules.Step([.. Enumerable.Range(0, 5).Select(i => Row(i * step, 0.1, 2))]), Is.EqualTo(step));
    }

    private static LoadDatacenterInput TwoNodesInput(string id, string name)
    {
        const long gib = 1L << 30;
        var win = Guest(101, "pve1", 4, 4 * gib, "running", Row(Utc(10, 13, 11), 1, 4, 8.06 * gib), Row(Utc(10, 13, 12), 0.5, 4, 4 * gib));
        var web = Guest(102, "pve2", 2, 2 * gib, "stopped", Row(Utc(10, 13, 11), 0.5, 2, 1 * gib), Row(Utc(10, 13, 12), 0.25, 2, 1 * gib));
        var nodes = new[]
        {
            new PeakNode("pve1", [Row(Utc(10, 13, 11), 0.5, 8), Row(Utc(10, 13, 12), 0.25, 8)]),
            new PeakNode("pve2", [Row(Utc(10, 13, 11), 0.125, 8), Row(Utc(10, 13, 12), 0.25, 8)])
        };
        var summary = LoadAnalysisRules.Peaks(nodes, [win, web], 0.95, _Paris);
        var analysis = new LoadAnalysis(summary, 2, 0, 2, nodes, [win, web], [], []);
        return new LoadDatacenterInput(id, name, analysis, new Dictionary<string, double?> { ["pve1"] = 512L << 20 }, null, DateTimeOffset.UnixEpoch);
    }

    private static async Task<byte[]> ZipBytes(IReadOnlyList<LoadDatacenterInput> inputs)
    {
        using var stream = new MemoryStream();
        await LoadReportRules.ZipAsync(inputs, Context(), stream, CancellationToken.None);
        return stream.ToArray();
    }

    /// <summary>Stream that only accepts forward writing, like the body of a response.</summary>
    private sealed class WriteOnlyStream : Stream
    {
        public long Written { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("écriture synchrone refusée");
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Written += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}
