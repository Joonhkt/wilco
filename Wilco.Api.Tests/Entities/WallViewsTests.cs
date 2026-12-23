using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Widgets of the wall screen catalog, pure core: badges, figure, nodes, states, pages, scope.</summary>
[TestFixture]
public sealed class WallViewsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    // TV of a display link: "storage 53%" where the signed-in wall said "Ceph 54%" (the TV did not pass the Ceph share).
    [Test]
    public void CephUsage_WhenCephIsInstalledAndRead_ShouldGiveItsUsedShareByDatacenter()
    {
        var usage = WallViews.CephUsage(
        [
            new CephDatacenterDto { Datacenter = new DatacenterRef("dc-a", "Metz", DatacenterProtection.Test), Installed = true, Capacity = new CephCapacityDto { Total = 200, Used = 50 } },
            new CephDatacenterDto { Datacenter = new DatacenterRef("dc-b", "Datacenter B", DatacenterProtection.Test), Installed = true },
            new CephDatacenterDto { Datacenter = new DatacenterRef("dc-c", "X", DatacenterProtection.Test), Installed = false, Capacity = new CephCapacityDto { Total = 10, Used = 5 } }
        ]);

        Assert.That(usage, Is.EqualTo(new Dictionary<string, double> { ["dc-a"] = 0.25 }));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Problems_WhenMeasuresOverThresholds_ShouldGiveOnePillPerMeasureWorstFirstAndHideNormalOnes", Problems_WhenMeasuresOverThresholds_ShouldGiveOnePillPerMeasureWorstFirstAndHideNormalOnes),
            ("Problems_WhenGroupedOrDatacenterChosen_ShouldGroupAndStayInScope", Problems_WhenGroupedOrDatacenterChosen_ShouldGroupAndStayInScope),
            ("NodeBars_WhenThreeKinds_ShouldReadRamCpuAndIoWaitWorstFirst", NodeBars_WhenThreeKinds_ShouldReadRamCpuAndIoWaitWorstFirst),
            ("Status_WhenBackupsCephTasksProbesCertificates_ShouldCountAndLevelEach", Status_WhenBackupsCephTasksProbesCertificates_ShouldCountAndLevelEach),
            ("Build_WhenSeveralPages_ShouldCountPagesAndKeepEachBlockOnItsPage", Build_WhenSeveralPages_ShouldCountPagesAndKeepEachBlockOnItsPage),
            ("Problems_WhenDiskServiceThresholdsPerMeasureAndSort_ShouldPillAndOrder", Problems_WhenDiskServiceThresholdsPerMeasureAndSort_ShouldPillAndOrder),
            ("Problems_WhenTracked_ShouldGiveSinceTrendAndNewOnlyAfterTheFirstRead", Problems_WhenTracked_ShouldGiveSinceTrendAndNewOnlyAfterTheFirstRead),
            ("Curves_WhenHourOfPointsOrTooFew_ShouldAverageCpuPerNodeIoWaitAndWait", Curves_WhenHourOfPointsOrTooFew_ShouldAverageCpuPerNodeIoWaitAndWait),
            ("NodeLoss_WhenBiggestNodeFalls_ShouldSayIfTheOthersCarryIt", NodeLoss_WhenBiggestNodeFalls_ShouldSayIfTheOthersCarryIt),
            ("DiskFractions_WhenTwoDatacentersHaveTheSameVm_ShouldMatchEachOnItsDatacenter", DiskFractions_WhenTwoDatacentersHaveTheSameVm_ShouldMatchEachOnItsDatacenter));

        // VM 100 "web" in two datacenters, each with its own disk %.
        static void DiskFractions_WhenTwoDatacentersHaveTheSameVm_ShouldMatchEachOnItsDatacenter()
        {
            ClientDiskDto Disk(string dc, long used) => new() { DatacenterId = dc, VmId = 100, VmName = "web", TotalBytes = 100, UsedBytes = used };
            GuestSummary Guest(string dc) => new() { DatacenterId = dc, DatacenterName = dc, VmId = 100, Name = "web", Status = "running" };

            var fractions = Wilco.Api.Services.WallExtrasService.DiskFractions([Disk("a", 90), Disk("b", 20), Disk("b", 30)], [Guest("a"), Guest("b"), Guest("c")]);

            Assert.That(fractions, Is.EqualTo(new Dictionary<string, double> { ["a|100"] = 0.9, ["b|100"] = 0.3 }));
        }

        static GuestSummary Guest(string name, int vmId, double cpu, double ram, string dc = "dc-a", string status = "running", string? ha = null) => new()
        {
            DatacenterId = dc, DatacenterName = dc, VmId = vmId, Name = name, Status = status, CpuUsage = cpu, MemUsed = (long)(ram * 100), MemTotal = 100, HaState = ha, Pool = "Compta SA"
        };

        static NodeSummary Node(string name, double ram, double cpu, double? io, string dc = "dc-a", string status = "online") => new()
        {
            DatacenterId = dc, DatacenterName = dc, Name = name, Status = status, MemUsed = (long)(ram * 100), MemTotal = 100, CpuUsage = cpu, IoWaitPeak = io
        };

        static WallInputs Inputs() => new()
        {
            Datacenters =
            [
                new DatacenterHealth { Datacenter = new DatacenterRef("dc-a", "Metz", DatacenterProtection.Test), Reachable = true },
                new DatacenterHealth { Datacenter = new DatacenterRef("dc-b", "Datacenter B", DatacenterProtection.Test), Reachable = true }
            ],
            Numbers = new Dictionary<string, int> { ["dc-a"] = 1, ["dc-b"] = 2 }, Now = _Now
        };

        static WallBlockView One(WallBlockDto block, WallInputs inputs) =>
            WallViews.Build(new WallDto(1, "w", "W", false, null, true, [block], _Now), inputs).Blocks.Single();

        static WallBlockDto Block(WallBlockKind kind, IReadOnlyList<int>? dcs = null, int? rows = null, int page = 0, bool grouped = false) =>
            new(kind, 0, 0, 6, 3, dcs, null, null, rows, page, grouped);

        void Problems_WhenMeasuresOverThresholds_ShouldGiveOnePillPerMeasureWorstFirstAndHideNormalOnes()
        {
            var inputs = Inputs() with
            {
                Guests =
                [
                    Guest("ok", 1, 0.10, 0.20), Guest("warn", 2, 0.85, 0.20), Guest("both", 3, 0.97, 0.96), Guest("down", 4, 0, 0, status: "stopped", ha: "started"),
                    Guest("off", 5, 0, 0, status: "stopped")
                ]
            };
            var view = One(Block(WallBlockKind.Problems, rows: 2), inputs);
            var count = One(Block(WallBlockKind.ProblemCount), inputs);
            var both = view.Machines[0];
            Assert.Multiple(() =>
            {
                Assert.That(view.MachineCount, Is.EqualTo(3), "ok et la VM éteinte voulue ne sont pas des problèmes");
                Assert.That(view.Machines.Select(m => m.Name), Is.EqualTo(new[] { "both", "down" }), "les plus graves d'abord, limite aux lignes");
                Assert.That(view.HiddenMachines, Is.EqualTo(1));
                Assert.That(both.Pills.Select(p => (p.Measure, p.Percent, p.Critical)), Is.EquivalentTo(new[] { (WallMeasure.Cpu, 97, true), (WallMeasure.Ram, 96, true) }));
                Assert.That(view.Machines[1].Pills.Single().Measure, Is.EqualTo(WallMeasure.Stopped));
                Assert.That(count.MachineCount, Is.EqualTo(3));
                Assert.That(count.Level, Is.EqualTo(WallLevel.Critical));
                Assert.That(One(Block(WallBlockKind.Problems), Inputs()).MachineCount, Is.Zero, "rien : « Tout va bien »");
            });
        }

        void Problems_WhenGroupedOrDatacenterChosen_ShouldGroupAndStayInScope()
        {
            var inputs = Inputs() with { Guests = [Guest("a1", 1, 0.9, 0.1), Guest("a2", 2, 0.9, 0.1), Guest("b1", 3, 0.99, 0.1, "dc-b")] };
            var grouped = One(Block(WallBlockKind.Problems, rows: 1, grouped: true), inputs);
            var onlyB = One(Block(WallBlockKind.Problems, [2]), inputs);
            Assert.Multiple(() =>
            {
                Assert.That(grouped.Grouped, Is.True);
                Assert.That(grouped.MachineGroups.Select(g => (g.Datacenter, g.Count, g.Hidden)), Is.EquivalentTo(new[] { ("Metz", 2, 1), ("Datacenter B", 1, 0) }));
                Assert.That(onlyB.Machines.Single().Name, Is.EqualTo("b1"), "seul le datacenter choisi (par son n°)");
            });
        }

        void NodeBars_WhenThreeKinds_ShouldReadRamCpuAndIoWaitWorstFirst()
        {
            var inputs = Inputs() with { Nodes = [Node("n1", 0.30, 0.10, 0.02), Node("n2", 0.92, 0.50, 0.30), Node("n3", 0, 0, null, status: "offline"), Node("x", 0.9, 0.9, 0.9, "dc-b")] };
            var ram = One(Block(WallBlockKind.NodeRam, [1]), inputs);
            var cpu = One(Block(WallBlockKind.NodeCpu, [1]), inputs);
            var io = One(Block(WallBlockKind.NodeIoWait, [1]), inputs);
            Assert.Multiple(() =>
            {
                Assert.That(ram.NodeBars.Select(b => b.Name), Is.EqualTo(new[] { "n2", "n1", "n3" }), "le pire d'abord, le nœud éteint à la fin");
                Assert.That(ram.NodeBars[0].Value, Is.EqualTo(0.92).Within(1e-9));
                Assert.That(cpu.NodeBars[0].Value, Is.EqualTo(0.50).Within(1e-9));
                Assert.That(io.NodeBars[0].Value, Is.EqualTo(0.30).Within(1e-9));
                Assert.That(ram.NodeBars[2].Value, Is.Null, "nœud hors ligne : pas de valeur");
                Assert.That(ram.NodeBars.Any(b => b.Name == "x"), Is.False);
            });
        }

        void Status_WhenBackupsCephTasksProbesCertificates_ShouldCountAndLevelEach()
        {
            var inputs = Inputs() with
            {
                Findings =
                [
                    new HealthFindingDto { Severity = HealthSeverity.Critical, Category = "c", Title = "VM sans sauvegarde", Check = "backups-missing", DatacenterName = "Metz", Items = [new HealthItemDto { Label = "a" }, new HealthItemDto { Label = "b" }] },
                    new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "c", Title = "Certificat proche", Check = "node-certificate-default", DatacenterName = "Datacenter B" }
                ],
                CephHealth = new Dictionary<string, string> { ["dc-a"] = "HEALTH_WARN", ["dc-b"] = "HEALTH_OK" },
                Tasks =
                [
                    new TaskDto { Upid = "1", DatacenterId = "dc-a", DatacenterName = "Metz", Node = "n", State = TaskState.Error, StartedAt = _Now.AddHours(-2), Type = "vzdump" },
                    new TaskDto { Upid = "2", DatacenterId = "dc-a", DatacenterName = "Metz", Node = "n", State = TaskState.Error, StartedAt = _Now.AddHours(-30), Type = "qmstart" }
                ],
                Probes = [new GatusEndpointDto { Key = "k", Name = "site", Healthy = false, Group = "acme" }, new GatusEndpointDto { Key = "j", Name = "ok", Healthy = true }]
            };
            var backups = One(Block(WallBlockKind.FailedBackups), inputs);
            var certificates = One(Block(WallBlockKind.Certificates, [1]), inputs);
            var ceph = One(Block(WallBlockKind.CephState), inputs);
            var tasks = One(Block(WallBlockKind.FailedTasks), inputs);
            var probes = One(Block(WallBlockKind.Probes), inputs);
            Assert.Multiple(() =>
            {
                Assert.That((backups.StatusCount, backups.Level), Is.EqualTo((2, WallLevel.Critical)), "deux VM concernées");
                Assert.That(certificates.StatusCount, Is.Zero, "le point est dans Datacenter B, pas dans Metz");
                Assert.That(ceph.Level, Is.EqualTo(WallLevel.Warning), "santé de Ceph, pas le stockage");
                Assert.That(ceph.Lines.Select(l => l.Label), Is.EqualTo(new[] { "Metz", "Datacenter B" }));
                Assert.That(tasks.StatusCount, Is.EqualTo(1), "seulement les 24 dernières heures");
                Assert.That(probes.Lines.Single().Label, Is.EqualTo("site"));
                Assert.That(One(Block(WallBlockKind.Probes), Inputs()).Readable, Is.False, "Gatus illisible : dit, jamais « tout répond »");
            });
        }

        void Build_WhenSeveralPages_ShouldCountPagesAndKeepEachBlockOnItsPage()
        {
            var wall = new WallDto(1, "w", "W", false, null, true,
                [Block(WallBlockKind.RunningVms), Block(WallBlockKind.Problems, page: 2) with { Y = 4 }, Block(WallBlockKind.CephState, page: 1)], _Now);
            var view = WallViews.Build(wall, Inputs() with { PageSeconds = 12 });
            Assert.Multiple(() =>
            {
                Assert.That((view.Pages, view.PageSeconds), Is.EqualTo((3, 12)));
                Assert.That(view.Blocks.Select(b => b.Page), Is.EqualTo(new[] { 0, 1, 2 }));
                Assert.That(WallGrid.Add([Block(WallBlockKind.RunningVms) with { W = 12, H = 8 }], WallBlockKind.RunningVms, 1)[^1].Y, Is.Zero, "une autre page ne gêne pas");
                Assert.That(WallRules.Validate(new WallSaveRequest("w", "W", null, false, [Block(WallBlockKind.Problems, page: WallRules.MaxPages)]), false), Is.Not.Null);
            });
        }

        void Problems_WhenDiskServiceThresholdsPerMeasureAndSort_ShouldPillAndOrder()
        {
            var extras = new WallExtras
            {
                Disks = new Dictionary<string, double> { [WallExtras.GuestKey("dc-a", 1)] = 0.97, [WallExtras.GuestKey("dc-a", 2)] = 0.50 },
                ServicesStopped = [WallExtras.GuestKey("dc-a", 3)]
            };
            var inputs = Inputs() with { Guests = [Guest("disk", 1, 0.1, 0.1), Guest("fine", 2, 0.1, 0.1), Guest("svc", 3, 0.1, 0.1), Guest("cpu", 4, 0.70, 0.1)], Extras = extras };
            var view = One(Block(WallBlockKind.Problems), inputs);
            var cpuLow = One(Block(WallBlockKind.Problems) with { CpuWarning = 60, CpuCritical = 90, DiskWarning = 99, DiskCritical = 100 }, inputs);
            var byName = One(Block(WallBlockKind.Problems) with { Sort = WallSort.Name }, inputs);
            Assert.Multiple(() =>
            {
                Assert.That(view.Machines.Select(m => m.Name), Is.EqualTo(new[] { "disk", "svc" }).Or.EqualTo(new[] { "svc", "disk" }), "70 % de CPU est sous le seuil général de 80 %");
                Assert.That(view.Machines.Single(m => m.Name == "disk").Pills.Single(), Is.EqualTo(new WallPill(WallMeasure.Disk, 97, true)));
                Assert.That(view.Machines.Single(m => m.Name == "svc").Pills.Single(), Is.EqualTo(new WallPill(WallMeasure.ServiceStopped, 0, true)));
                Assert.That(cpuLow.Machines.Select(m => m.Name), Is.EquivalentTo(new[] { "svc", "cpu" }), "seuil CPU propre au bloc, disque relevé hors d'atteinte");
                Assert.That(byName.Machines.Select(m => m.Name), Is.EqualTo(new[] { "disk", "svc" }), "tri par nom");
                Assert.That(One(Block(WallBlockKind.Problems), inputs with { Extras = null }).MachineCount, Is.Zero, "sans lecture des VM : ni disque ni service");
            });
        }

        void Problems_WhenTracked_ShouldGiveSinceTrendAndNewOnlyAfterTheFirstRead()
        {
            var tracker = new WallTracker();
            var block = Block(WallBlockKind.Problems);
            WallBlockView Read(DateTimeOffset at, params GuestSummary[] guests) =>
                One(block, Inputs() with { Guests = guests, Tracker = tracker, TrackScope = "w", Now = at, RefreshSeconds = 30, NewSeconds = 60 });
            var first = Read(_Now, Guest("a", 1, 0.90, 0.1));
            var second = Read(_Now.AddMinutes(5), Guest("a", 1, 0.95, 0.1), Guest("b", 2, 0.90, 0.1));
            var third = Read(_Now.AddMinutes(10), Guest("a", 1, 0.85, 0.1), Guest("b", 2, 0.90, 0.1));
            Assert.Multiple(() =>
            {
                Assert.That(first.Machines.Single().IsNew, Is.False, "première lecture : rien n'est « Nouveau »");
                Assert.That(second.Machines.Single(m => m.Name == "b").IsNew, Is.True);
                Assert.That(second.Machines.Single(m => m.Name == "a"), Has.Property("Trend").EqualTo(WallTrend.Up).And.Property("SinceMinutes").EqualTo(5));
                Assert.That(third.Machines.Single(m => m.Name == "a").Trend, Is.EqualTo(WallTrend.Down));
                Assert.That(third.Machines.Single(m => m.Name == "b"), Has.Property("IsNew").False.And.Property("SinceMinutes").EqualTo(5).And.Property("Trend").EqualTo(WallTrend.Flat));
                Assert.That(third.Machines.Single(m => m.Name == "a").SinceMinutes, Is.EqualTo(10));
            });
        }

        void Curves_WhenHourOfPointsOrTooFew_ShouldAverageCpuPerNodeIoWaitAndWait()
        {
            WallCurvePoint[] Hour(double cpu, double io) => [.. Enumerable.Range(0, 60).Select(i => new WallCurvePoint(_Now.AddMinutes(i - 59), cpu, io))];
            var extras = new WallExtras
            {
                Curves = new Dictionary<string, IReadOnlyList<WallCurvePoint>>
                {
                    [WallExtras.NodeKey("dc-a", "n1")] = Hour(0.2, 0.01), [WallExtras.NodeKey("dc-a", "n2")] = Hour(0.6, 0.05), [WallExtras.NodeKey("dc-a", "n3")] = Hour(0.5, 0.02)[..3]
                }
            };
            var inputs = Inputs() with { Nodes = [Node("n1", 0.1, 0.2, null), Node("n2", 0.1, 0.6, null), Node("n3", 0.1, 0.5, null)], Extras = extras };
            var cpu = One(Block(WallBlockKind.NodeCpu), inputs);
            var io = One(Block(WallBlockKind.NodeIoWait, rows: 2), inputs);
            var waiting = One(Block(WallBlockKind.NodeCpu), Inputs() with { Nodes = [Node("n3", 0.1, 0.5, null)], Extras = extras });
            var bars = One(Block(WallBlockKind.NodeCpu), inputs with { Extras = null });
            Assert.Multiple(() =>
            {
                Assert.That(cpu.Curves.Single().Values.Where(v => v is not null).Average(), Is.EqualTo(0.4).Within(0.05), "moyenne des nœuds lus (n3 n'a que 3 points)");
                Assert.That(io.Curves.Select(c => c.Name), Is.EqualTo(new[] { "n2", "n1" }), "les plus chargés, limite aux lignes");
                Assert.That(waiting, Has.Property("CurveWaiting").True.And.Property("Curves").Empty, "moins de dix points : pas encore de mesure");
                Assert.That(bars.Curves, Is.Empty, "courbes non lues : les barres du moment restent");
                Assert.That(bars.NodeBars, Is.Not.Empty);
            });
        }

        void NodeLoss_WhenBiggestNodeFalls_ShouldSayIfTheOthersCarryIt()
        {
            static NodeSummary Big(string name, long total, long used, string dc) => new()
            {
                DatacenterId = dc, DatacenterName = dc, Name = name, Status = "online", MemTotal = total, MemUsed = used, CpuCores = 8, CpuUsage = 0.1
            };
            var inputs = Inputs() with
            {
                Nodes = [Big("a1", 200, 100, "dc-a"), Big("a2", 100, 50, "dc-a"), Big("b1", 100, 90, "dc-b"), Big("b2", 100, 90, "dc-b"), Big("solo", 100, 10, "dc-c")]
            };
            var view = One(Block(WallBlockKind.NodeLoss), inputs);
            Assert.Multiple(() =>
            {
                Assert.That(view.Loss.Select(l => (l.Datacenter, l.Node, l.Fits)), Is.EqualTo(new[] { ("Datacenter B", "b1", false), ("Metz", "a1", false) }), "le plus gros tombe ; un seul nœud : pas de ligne");
                Assert.That(view.Loss.Select(l => l.RamPercent), Is.EqualTo(new int?[] { 180, 150 }), "plus de 100 % de la RAM restante : ne tient pas");
                Assert.That(view.Level, Is.EqualTo(WallLevel.Critical));
                Assert.That(One(Block(WallBlockKind.NodeLoss), inputs with { Nodes = [Big("a1", 200, 20, "dc-a"), Big("a2", 100, 10, "dc-a")] }).Loss.Single(), Has.Property("Fits").True.And.Property("Level").EqualTo(WallLevel.Ok));
            });
        }
    }
}
