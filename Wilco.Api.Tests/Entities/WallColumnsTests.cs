using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Column wall editor, pure core: arranging an earlier wall, drag and keyboard, pages and columns, X/Y
///     recomputed for rollback, validation, blocks slower than the wall, scope by tag, pool and client, VM List, Chart.
/// </summary>
[TestFixture]
public sealed class WallColumnsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private static WallBlockDto Grid(WallBlockKind kind, int x, int y, int w, int h, int page = 0) => new(kind, x, y, w, h, null, null, null, null, page);

    private static WallBlockDto Col(WallBlockKind kind, int column, int page = 0) => new(kind, 0, 0, 4, 2, null, null, null, null, page) { Column = column };

    private static WallDto Wall(IReadOnlyList<WallBlockDto> blocks, params int[] columns) =>
        new(1, "w", "W", false, null, false, blocks, _Now, columns.Length == 0 ? null : [.. columns.Select(c => new WallPageDto(c))]);

    private static GuestSummary Guest(string name, int vmId, double cpu, double ram, string dc = "dc-a", string? pool = null, string node = "pve1", string[]? tags = null) => new()
    {
        DatacenterId = dc, DatacenterName = dc, VmId = vmId, Name = name, Node = node, Status = "running", CpuUsage = cpu, MemUsed = (long)(ram * 100), MemTotal = 100,
        Pool = pool, Tags = tags ?? []
    };

    private static NodeSummary Node(string name, string dc = "dc-a") => new()
    {
        DatacenterId = dc, DatacenterName = dc, Name = name, Status = "online", MemUsed = 50, MemTotal = 100, CpuUsage = 0.2
    };

    private static WallInputs Inputs() => new()
    {
        Datacenters =
        [
            new DatacenterHealth { Datacenter = new DatacenterRef("dc-a", "Metz", DatacenterProtection.Test), Reachable = true },
            new DatacenterHealth { Datacenter = new DatacenterRef("dc-b", "Datacenter B", DatacenterProtection.Test), Reachable = true }
        ],
        Numbers = new Dictionary<string, int> { ["dc-a"] = 1, ["dc-b"] = 2 }, Now = _Now
    };

    private static WallBlockView One(WallBlockDto block, WallInputs inputs) => WallViews.Build(Wall([block], 3), inputs).Blocks.Single();

    [Test]
    public void Arrange_WhenALegacyWallIsOpened_ShouldPutEachBlockInTheColumnOfItsMiddleInReadingOrder()
    {
        IReadOnlyList<WallBlockDto> legacy =
        [
            Grid(WallBlockKind.Ongoing, 8, 4, 8, 4), Grid(WallBlockKind.Datacenters, 0, 0, 16, 4), Grid(WallBlockKind.HealthAlerts, 0, 4, 5, 2),
            Grid(WallBlockKind.RunningVms, 5, 4, 3, 3)
        ];

        var (blocks, pages) = WallColumns.Arrange(legacy, 3);

        Assert.Multiple(() =>
        {
            Assert.That(pages, Is.EqualTo(new[] { new WallPageDto(3) }));
            Assert.That(blocks.Select(b => (b.Kind, b.Column)), Is.EqualTo(new[]
            {
                (WallBlockKind.HealthAlerts, 0), (WallBlockKind.Datacenters, 1), (WallBlockKind.RunningVms, 1), (WallBlockKind.Ongoing, 2)
            }));
            Assert.That(blocks.Select(b => b.Size), Is.EqualTo(new[] { WallBlockSize.S, WallBlockSize.L, WallBlockSize.M, WallBlockSize.L }));
            Assert.That(blocks[1].X, Is.EqualTo(0), "les X/Y d'avant restent tant que le mur n'est pas enregistré");
        });
    }

    [Test]
    public void MoveTo_WhenABlockIsDroppedAboveAnother_ShouldTakeItsRankAndKeepTheOthersInOrder()
    {
        IReadOnlyList<WallBlockDto> blocks = [Col(WallBlockKind.Problems, 0), Col(WallBlockKind.NodeRam, 0), Col(WallBlockKind.Chart, 1), Col(WallBlockKind.VmList, 1)];

        var (moved, index) = WallColumns.MoveTo(blocks, 3, 0, 0, 1);

        Assert.Multiple(() =>
        {
            Assert.That(WallColumns.InColumn(moved, 0, 0).Select(i => moved[i].Kind), Is.EqualTo(new[] { WallBlockKind.Problems, WallBlockKind.VmList, WallBlockKind.NodeRam }));
            Assert.That(WallColumns.InColumn(moved, 0, 1).Select(i => moved[i].Kind), Is.EqualTo(new[] { WallBlockKind.Chart }));
            Assert.That(moved[index].Kind, Is.EqualTo(WallBlockKind.VmList));
            Assert.That(WallColumns.PositionOf(moved, index), Is.EqualTo(1));
        });
    }

    [Test]
    public void MoveBy_WhenArrowsArePressed_ShouldChangeTheRankThenTheColumnWithinBounds()
    {
        IReadOnlyList<WallBlockDto> blocks = [Col(WallBlockKind.Problems, 0), Col(WallBlockKind.NodeRam, 0), Col(WallBlockKind.Chart, 2)];

        var (up, upIndex) = WallColumns.MoveBy(blocks, 1, 3, 0, -1);
        var (right, rightIndex) = WallColumns.MoveBy(blocks, 2, 3, 1, 0);
        var (left, leftIndex) = WallColumns.MoveBy(blocks, 0, 3, 1, 0);

        Assert.Multiple(() =>
        {
            Assert.That(WallColumns.InColumn(up, 0, 0).Select(i => up[i].Kind), Is.EqualTo(new[] { WallBlockKind.NodeRam, WallBlockKind.Problems }));
            Assert.That(up[upIndex].Kind, Is.EqualTo(WallBlockKind.NodeRam));
            Assert.That(right, Is.SameAs(blocks), "déjà dans la dernière colonne : rien ne bouge");
            Assert.That(rightIndex, Is.EqualTo(2));
            Assert.That(left[leftIndex] is { Kind: WallBlockKind.Problems, Column: 1 });
        });
    }

    [Test]
    public void Add_WhenABlockIsAdded_ShouldGoOnTopOfTheColumnWithASizeForItsKind()
    {
        IReadOnlyList<WallBlockDto> blocks = [Col(WallBlockKind.Problems, 0), Col(WallBlockKind.NodeRam, 1)];

        var (added, index) = WallColumns.Add(blocks, WallBlockKind.VmList, 0);

        Assert.Multiple(() =>
        {
            Assert.That(index, Is.EqualTo(0));
            Assert.That(added[0] is { Kind: WallBlockKind.VmList, Column: 0, Page: 0, Size: WallBlockSize.M });
            Assert.That(WallRules.Validate(new WallSaveRequest("w", "W", null, false, added, [new WallPageDto(3)]), false), Is.Null);
        });
    }

    [Test]
    public void RemovePage_WhenAPageIsRemoved_ShouldDropItsBlocksAndRenumberTheNext()
    {
        IReadOnlyList<WallBlockDto> blocks = [Col(WallBlockKind.Problems, 0), Col(WallBlockKind.NodeRam, 0, page: 1), Col(WallBlockKind.Chart, 1, page: 2)];

        var (left, pages) = WallColumns.RemovePage(blocks, [new(3), new(2), new(4)], 1);
        var (single, one) = WallColumns.RemovePage([Col(WallBlockKind.Problems, 0)], [new(3)], 0);

        Assert.Multiple(() =>
        {
            Assert.That(left.Select(b => (b.Kind, b.Page)), Is.EqualTo(new[] { (WallBlockKind.Problems, 0), (WallBlockKind.Chart, 1) }));
            Assert.That(pages.Select(p => p.Columns), Is.EqualTo(new[] { 3, 4 }));
            Assert.That(one, Has.Count.EqualTo(1), "il reste toujours une page");
            Assert.That(single, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void SetColumns_WhenAColumnIsRemoved_ShouldMoveItsBlocksToTheBottomOfTheLastOne()
    {
        IReadOnlyList<WallBlockDto> blocks = [Col(WallBlockKind.Chart, 3), Col(WallBlockKind.Problems, 1), Col(WallBlockKind.NodeRam, 2, page: 1)];

        var (set, pages) = WallColumns.SetColumns(blocks, [new(4), new(3)], 0, 2);

        Assert.Multiple(() =>
        {
            Assert.That(pages.Select(p => p.Columns), Is.EqualTo(new[] { 2, 3 }));
            Assert.That(WallColumns.InColumn(set, 0, 1).Select(i => set[i].Kind), Is.EqualTo(new[] { WallBlockKind.Problems, WallBlockKind.Chart }));
            Assert.That(set.Single(b => b.Page == 1).Column, Is.EqualTo(2), "l'autre page ne bouge pas");
        });
    }

    // Rollback: an earlier version reads X/Y/W/H; they follow the columns, without empty page, in the grid.
    [Test]
    public void Prepare_WhenTheWallIsSaved_ShouldPlaceBlocksOnTheGridLikeTheirColumnsAndDropEmptyPages()
    {
        IReadOnlyList<WallBlockDto> blocks =
        [
            Col(WallBlockKind.Problems, 0) with { Size = WallBlockSize.L }, Col(WallBlockKind.NodeRam, 0) with { Size = WallBlockSize.S },
            Col(WallBlockKind.Chart, 2, page: 2) with { Collapsed = true }
        ];

        var (placed, pages) = WallColumns.Prepare(blocks, [new(3), new(2), new(3)]);

        Assert.Multiple(() =>
        {
            Assert.That(pages, Has.Count.EqualTo(2));
            Assert.That(placed.Select(b => (b.X, b.Y, b.W, b.H, b.Page)), Is.EqualTo(new[] { (0, 0, 5, 4, 0), (0, 4, 5, 2, 0), (11, 0, 5, 1, 1) }));
            Assert.That(WallRules.Validate(new WallSaveRequest("w", "W", null, false, placed, pages), false), Is.Null);
        });
    }

    [Test]
    public void Validate_WhenTheLayoutOrABlockSettingIsOutOfBounds_ShouldRefuse()
    {
        static string? Check(WallBlockDto block, int columns = 3) => WallRules.Validate(new WallSaveRequest("w", "W", null, false, [block], [new WallPageDto(columns)]), false);

        Assert.Multiple(() =>
        {
            Assert.That(Check(Col(WallBlockKind.Problems, 3)), Is.EqualTo(Messages.Wall_Error_Placement), "colonne hors de la page");
            Assert.That(Check(Col(WallBlockKind.Problems, 0), 5), Is.EqualTo(Messages.Wall_Error_Placement), "5 colonnes");
            Assert.That(Check(Col(WallBlockKind.Problems, 0, page: 1)), Is.EqualTo(Messages.Wall_Error_Placement), "page sans entrée");
            Assert.That(Check(Col(WallBlockKind.Problems, 0) with { Title = new string('x', 61) }), Is.EqualTo(Messages.Wall_Error_Options));
            Assert.That(Check(Col(WallBlockKind.Problems, 0) with { RefreshSeconds = 10 }), Is.EqualTo(Messages.Wall_Error_Options), "plus rapide que les choix");
            Assert.That(Check(Col(WallBlockKind.Problems, 0) with { Tags = [] }), Is.EqualTo(Messages.Wall_Error_Options), "liste vide : null veut dire tout");
            Assert.That(Check(Col(WallBlockKind.FailedTasks, 0) with { Hours = 169 }), Is.EqualTo(Messages.Wall_Error_Options));
            Assert.That(Check(Col(WallBlockKind.VmList, 0) with { Measure = (WallMetric)9 }), Is.EqualTo(Messages.Wall_Error_Options));
            Assert.That(Check(Col(WallBlockKind.Chart, 2) with { Window = WallWindow.Week, Tags = ["prod"], RefreshSeconds = 300 }), Is.Null);
        });
    }

    // The settings live in the JSON of the blocks (blocks_json column): they must come back as is.
    [Test]
    public void Json_WhenABlockIsSavedAndRead_ShouldKeepItsColumnSettingsAndScope()
    {
        var block = Col(WallBlockKind.VmList, 2, page: 1) with
        {
            Title = "Top 5 CPU", Size = WallBlockSize.L, Collapsed = true, RefreshSeconds = 60, Tags = ["prod"], Pools = ["compta"], Clients = ["acme"], Nodes = ["pve1"],
            Measure = WallMetric.Ram, Ascending = true, VmColumns = [WallVmColumn.Node, WallVmColumn.Cpu], Families = [WallTaskFamily.Backup], Sources = [EndpointKind.Pbs]
        };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var read = JsonSerializer.Deserialize<WallBlockDto>(JsonSerializer.Serialize(block, options), options)!;

        Assert.Multiple(() =>
        {
            Assert.That(read with { Tags = block.Tags, Pools = block.Pools, Clients = block.Clients, Nodes = block.Nodes, VmColumns = block.VmColumns, Families = block.Families, Sources = block.Sources },
                Is.EqualTo(block));
            Assert.That(read.Tags, Is.EqualTo(block.Tags));
            Assert.That(read.VmColumns, Is.EqualTo(block.VmColumns));
            Assert.That(read.Sources, Is.EqualTo(block.Sources));
        });
    }

    [Test]
    public void TaskFamily_WhenATaskTypeIsRead_ShouldGiveItsFamily()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WallColumns.TaskFamily("vzdump"), Is.EqualTo(WallTaskFamily.Backup));
            Assert.That(WallColumns.TaskFamily("qmigrate"), Is.EqualTo(WallTaskFamily.Migration));
            Assert.That(WallColumns.TaskFamily("qmstart"), Is.EqualTo(WallTaskFamily.Start));
            Assert.That(WallColumns.TaskFamily("qmshutdown"), Is.EqualTo(WallTaskFamily.Stop));
            Assert.That(WallColumns.TaskFamily("aptupdate"), Is.EqualTo(WallTaskFamily.Other));
            Assert.That(WallColumns.LongTimeframes([Col(WallBlockKind.Chart, 0) with { Window = WallWindow.SixHours }, Col(WallBlockKind.Chart, 1) with { Window = WallWindow.Week },
                Col(WallBlockKind.Chart, 2)]), Is.EqualTo(new[] { "day", "week" }));
        });
    }

    [Test]
    public void Hold_WhenABlockIsSlowerThanTheWall_ShouldKeepItsLastViewUntilItsRefreshIsDue()
    {
        var slow = Col(WallBlockKind.RunningVms, 0) with { RefreshSeconds = 300 };
        var wall = Wall([slow, Col(WallBlockKind.RunningVms, 1)], 3) with { RefreshSeconds = 30 };
        var cache = new Dictionary<int, (DateTimeOffset At, string Block, WallBlockView View)>();
        // Reread on each pass as on the TV: same settings, new lists.
        WallViewDto Read(int vms, DateTimeOffset at)
        {
            var read = wall with { Blocks = [wall.Blocks[0] with { Nodes = ["pve1"] }, wall.Blocks[1]] };
            return WallColumns.Hold(WallViews.Build(read, Inputs() with { Guests = [.. Enumerable.Range(1, vms).Select(i => Guest($"vm{i}", i, 0.1, 0.1))] }), read, cache, at);
        }

        Read(2, _Now);
        var soon = Read(5, _Now.AddSeconds(60));
        var later = Read(7, _Now.AddSeconds(301));

        Assert.Multiple(() =>
        {
            Assert.That(soon.Blocks.Select(b => b.RunningVms), Is.EqualTo(new[] { 2, 5 }), "le bloc lent garde sa lecture, l'autre suit le mur");
            Assert.That(later.Blocks.Select(b => b.RunningVms), Is.EqualTo(new[] { 7, 7 }));
        });
    }

    [Test]
    public void Build_WhenTheWallIsInColumns_ShouldKeepTheListOrderAndGiveTheColumnsOfEachPage()
    {
        var wall = Wall([Col(WallBlockKind.RunningVms, 1) with { Title = "VM" }, Col(WallBlockKind.Probes, 0, page: 2), Col(WallBlockKind.HealthAlerts, 0)], 3, 2, 4);

        var view = WallViews.Build(wall, Inputs());
        var tv = WallViews.Build(wall, Inputs() with { Kinds = WallLinkRules.PublicKinds });

        Assert.Multiple(() =>
        {
            Assert.That(view.Blocks.Select(b => (b.Kind, b.Index, b.Page)), Is.EqualTo(new[] { (WallBlockKind.RunningVms, 0, 0), (WallBlockKind.Probes, 1, 1), (WallBlockKind.HealthAlerts, 2, 0) }));
            Assert.That(view.PageColumns, Is.EqualTo(new[] { 3, 4 }), "la page 2 vide disparaît, la 3 devient la 2");
            Assert.That(view.Blocks[0].Title, Is.EqualTo("VM"));
            Assert.That(tv.PageColumns, Is.EqualTo(new[] { 3 }), "lien d'affichage : la page des sondes (jamais servies) disparaît");
            Assert.That(WallViews.Build(wall with { Pages = null }, Inputs()).PageColumns, Is.Null, "grille d'avant");
        });
    }

    [Test]
    public void Scope_WhenABlockIsLimitedToTagsPoolsClientsOrNodes_ShouldOnlyCountThoseVms()
    {
        var inputs = Inputs() with
        {
            Guests = [Guest("web", 1, 0.95, 0.2, pool: "acme", tags: ["prod"]), Guest("db", 2, 0.95, 0.2, pool: "other", node: "pve2"), Guest("ci", 3, 0.95, 0.2, dc: "dc-b", pool: "acme")],
            Clients = [new WallClient("acme", "Acme SA", "dc-a", "acme")]
        };

        Assert.Multiple(() =>
        {
            Assert.That(One(Col(WallBlockKind.RunningVms, 0) with { Tags = ["PROD"] }, inputs).RunningVms, Is.EqualTo(1), "étiquette, sans casse");
            Assert.That(One(Col(WallBlockKind.RunningVms, 0) with { Pools = ["acme"] }, inputs).RunningVms, Is.EqualTo(2));
            Assert.That(One(Col(WallBlockKind.RunningVms, 0) with { Clients = ["acme"] }, inputs).RunningVms, Is.EqualTo(1), "le pool du client dans son datacenter");
            Assert.That(One(Col(WallBlockKind.ProblemCount, 0) with { Nodes = ["pve2"] }, inputs).MachineCount, Is.EqualTo(1));
            Assert.That(One(Col(WallBlockKind.Problems, 0) with { Measures = [WallMeasure.Ram] }, inputs).MachineCount, Is.Zero, "le CPU n'est pas surveillé");
        });
    }

    [Test]
    public void VmList_WhenRankedByAMeasure_ShouldGiveTheTopNMostLoadedOrLeastLoaded()
    {
        var inputs = Inputs() with { Guests = [Guest("a", 1, 0.2, 0.9), Guest("b", 2, 0.9, 0.1), Guest("c", 3, 0.5, 0.5), Guest("d", 4, 0.1, 0.3)] };

        var cpu = One(Col(WallBlockKind.VmList, 0) with { MaxRows = 2 }, inputs);
        var ram = One(Col(WallBlockKind.VmList, 0) with { Measure = WallMetric.Ram, Ascending = true, MaxRows = 3 }, inputs);
        var disk = One(Col(WallBlockKind.VmList, 0) with { Measure = WallMetric.Disk }, inputs with { Extras = new WallExtras { Disks = new Dictionary<string, double> { ["dc-a|3"] = 0.7 } } });

        Assert.Multiple(() =>
        {
            Assert.That(cpu.VmRows.Select(r => r.Name), Is.EqualTo(new[] { "b", "c" }));
            Assert.That(cpu.HiddenVms, Is.EqualTo(2));
            Assert.That(cpu.VmColumns, Is.EqualTo(new[] { WallVmColumn.Node }));
            Assert.That(ram.VmRows.Select(r => r.Name), Is.EqualTo(new[] { "b", "d", "c" }));
            Assert.That(disk.VmRows.Select(r => r.Name).First(), Is.EqualTo("c"), "disque illisible : en dernier");
            Assert.That(disk.VmRows[0].Value, Is.EqualTo(0.7));
        });
    }

    [Test]
    public void Chart_WhenCurvesAreRead_ShouldDrawTheAverageOrOneCurvePerNodeOverTheWindow()
    {
        IReadOnlyList<WallCurvePoint> Points(double cpu, TimeSpan span, int count) =>
            [.. Enumerable.Range(0, count).Select(i => new WallCurvePoint(_Now - span + span / count * (i + 1), cpu, 0.01, 0.5))];
        var inputs = Inputs() with
        {
            Nodes = [Node("pve1"), Node("pve2")],
            Extras = new WallExtras
            {
                Curves = new Dictionary<string, IReadOnlyList<WallCurvePoint>> { ["dc-a|pve1"] = Points(0.2, TimeSpan.FromHours(1), 60), ["dc-a|pve2"] = Points(0.6, TimeSpan.FromHours(1), 60) },
                LongCurves = new Dictionary<string, IReadOnlyList<WallCurvePoint>> { ["dc-a|pve1|week"] = Points(0.3, TimeSpan.FromDays(7), 50) }
            }
        };

        var average = One(Col(WallBlockKind.Chart, 0), inputs);
        var peak = One(Col(WallBlockKind.Chart, 0) with { Peak = true, HideThresholds = true }, inputs);
        var perNode = One(Col(WallBlockKind.Chart, 0) with { PerNode = true, MaxRows = 1 }, inputs);
        var week = One(Col(WallBlockKind.Chart, 0) with { Window = WallWindow.Week, Measure = WallMetric.Ram }, inputs);

        Assert.Multiple(() =>
        {
            Assert.That(average.Curves.Single().Values[^1], Is.EqualTo(0.4).Within(1e-9));
            Assert.That(average.WarningLine, Is.EqualTo(0.8));
            Assert.That(peak.Curves.Single().Values[^1], Is.EqualTo(0.6).Within(1e-9));
            Assert.That(peak.WarningLine, Is.Null);
            Assert.That(perNode.Curves.Single().Name, Is.EqualTo("pve2"));
            Assert.That(week.Curves.Single().Values[^1], Is.EqualTo(0.5).Within(1e-9), "RAM sur 7 jours, lue dans les courbes longues");
            Assert.That(week.CurveTo - week.CurveFrom, Is.EqualTo(TimeSpan.FromDays(7)));
            Assert.That(One(Col(WallBlockKind.Chart, 0), Inputs() with { Nodes = [Node("pve1")] }).CurveWaiting, Is.True, "sans lecture");
        });
    }

    [Test]
    public void Options_WhenSetOnExistingBlocks_ShouldNarrowWhatTheyShow()
    {
        var failed = new[]
        {
            new TaskDto { Upid = "1", DatacenterId = "dc-a", DatacenterName = "dc-a", Node = "pve1", Type = "vzdump", State = TaskState.Error, StartedAt = _Now.AddHours(-2) },
            new TaskDto { Upid = "2", DatacenterId = "dc-a", DatacenterName = "dc-a", Node = "pve1", Type = "qmstart", State = TaskState.Error, StartedAt = _Now.AddHours(-30) },
            new TaskDto { Upid = "3", DatacenterId = "dc-a", DatacenterName = "dc-a", Node = "pbs", Type = "verify", State = TaskState.Error, StartedAt = _Now.AddHours(-1), EndpointKind = EndpointKind.Pbs }
        };
        var inputs = Inputs() with
        {
            Tasks = failed,
            Findings =
            [
                new HealthFindingDto { Category = "c", Check = "a", Title = "A", Severity = HealthSeverity.Critical, DatacenterName = "Metz" },
                new HealthFindingDto { Category = "c", Check = "b", Title = "B", Severity = HealthSeverity.Warning, DatacenterName = "Datacenter B" }
            ],
            Nodes = [Node("pve1") with { MemTotal = 200, MemUsed = 50 }, Node("pve2") with { MemTotal = 100, MemUsed = 50 }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(One(Col(WallBlockKind.FailedTasks, 0), inputs).StatusCount, Is.EqualTo(2), "24 h par défaut");
            Assert.That(One(Col(WallBlockKind.FailedTasks, 0) with { Hours = 48 }, inputs).StatusCount, Is.EqualTo(3));
            Assert.That(One(Col(WallBlockKind.FailedTasks, 0) with { Sources = [EndpointKind.Pve] }, inputs).StatusCount, Is.EqualTo(1));
            Assert.That(One(Col(WallBlockKind.FailedTasks, 0) with { Hours = 48, Families = [WallTaskFamily.Start] }, inputs).StatusCount, Is.EqualTo(1));
            Assert.That(One(Col(WallBlockKind.HealthAlerts, 0) with { CriticalOnly = true }, inputs).Warnings, Is.Zero);
            Assert.That(One(Col(WallBlockKind.HealthAlerts, 0) with { DatacenterIds = [2] }, inputs).Criticals, Is.Zero);
            Assert.That(One(Col(WallBlockKind.ProblemCount, 0) with { Count = WallCount.Alerts }, inputs).MachineCount, Is.EqualTo(2));
            Assert.That(One(Col(WallBlockKind.ProblemCount, 0) with { Count = WallCount.FailedTasks }, inputs).Level, Is.EqualTo(WallLevel.Critical));
            Assert.That(One(Col(WallBlockKind.NodeLoss, 0), inputs).Loss.Single().Node, Is.EqualTo("pve1"), "le plus gros par défaut");
            Assert.That(One(Col(WallBlockKind.NodeLoss, 0) with { LossNode = "PVE2" }, inputs).Loss.Single().Node, Is.EqualTo("pve2"));
            Assert.That(One(Col(WallBlockKind.NodeRam, 0) with { Sort = WallSort.Name }, inputs).NodeBars.Select(b => b.Name), Is.EqualTo(new[] { "pve1", "pve2" }));
        });
    }

    // The "Health alerts" figure said 15 where the Health page counted 16: the item of a PBS server (server name, not
    // a datacenter name) or without a datacenter was excluded from an "all datacenters" wall.
    [Test]
    public void HealthAlerts_WhenAllDatacentersAndAFindingBelongsToAPbsServer_ShouldCountItLikeTheHealthPage()
    {
        var inputs = Inputs() with
        {
            Findings =
            [
                new HealthFindingDto { Category = "c", Check = "a", Title = "A", Severity = HealthSeverity.Warning, DatacenterName = "Metz" },
                new HealthFindingDto { Category = "PBS", Check = "b", Title = "B", Severity = HealthSeverity.Warning, DatacenterName = "pbs1" },
                new HealthFindingDto { Category = "c", Check = "c", Title = "C", Severity = HealthSeverity.Critical, DatacenterName = null },
                new HealthFindingDto { Category = "c", Check = "d", Title = "D", Severity = HealthSeverity.Info, DatacenterName = "Metz" }
            ]
        };

        Assert.Multiple(() =>
        {
            Assert.That(One(Col(WallBlockKind.ProblemCount, 0) with { Count = WallCount.Alerts }, inputs).MachineCount, Is.EqualTo(3), "critiques et avertissements, tous les blocs");
            var block = One(Col(WallBlockKind.HealthAlerts, 0), inputs);
            Assert.That((block.Criticals, block.Warnings), Is.EqualTo((1, 2)));
            Assert.That(One(Col(WallBlockKind.ProblemCount, 0) with { Count = WallCount.Alerts, DatacenterIds = [1] }, inputs).MachineCount, Is.EqualTo(1), "un seul datacenter : ses points seulement");
        });
    }
}
