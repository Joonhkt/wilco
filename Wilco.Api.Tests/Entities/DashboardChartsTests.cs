using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DashboardChartsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void Project_WhenTheFitIsAboveTheThresholdButTheLastMeasureIsBelow_ShouldNotSayZeroDays()
    {
        // Old peak at 95% then 79% measured: the least squares line is above 80% now.
        double[] values = [0.95, 0.95, 0.95, 0.95, 0.95, 0.79];
        var points = values.Select((v, i) => new TrendPoint(_Now.AddDays(i - 5), v)).ToList();
        var projection = DashboardCharts.Project(points, 0.8, _Now)!;
        Assert.That(projection.DaysLeft, Is.Null.Or.GreaterThan(0));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("TasksByDay_ShouldCountFinishedTasksPerLocalDayAndFillEmptyDays", TasksByDay_ShouldCountFinishedTasksPerLocalDayAndFillEmptyDays),
            ("HourlyRam_ShouldKeepTheMaximumOfEachHourAndLeaveEmptyHoursNull", HourlyRam_ShouldKeepTheMaximumOfEachHourAndLeaveEmptyHoursNull),
            ("RamShares_ShouldReserveTheShareOfTheBiggestOtherNodeWithinFreeRam", RamShares_ShouldReserveTheShareOfTheBiggestOtherNodeWithinFreeRam),
            ("OnlineRam_WhenNoNodeIsSeen_ShouldBeUnknownRatherThanZero", OnlineRam_WhenNoNodeIsSeen_ShouldBeUnknownRatherThanZero),
            ("Treemap_ShouldTileTheWholeAreaInProportion", Treemap_ShouldTileTheWholeAreaInProportion),
            ("Project_WhenRamGrowsOnePointADay_ShouldGiveTheDaysBeforeTheThreshold", Project_WhenRamGrowsOnePointADay_ShouldGiveTheDaysBeforeTheThreshold),
            ("Project_WhenFlatThenSteepRise_ShouldUseTheRecentSlope", Project_WhenFlatThenSteepRise_ShouldUseTheRecentSlope),
            ("Project_WhenTheShortWindowIsSteeper_ShouldUseIt", Project_WhenTheShortWindowIsSteeper_ShouldUseIt),
            ("Project_WhenADayHasAPeak_ShouldFitTheDailyMaximum", Project_WhenADayHasAPeak_ShouldFitTheDailyMaximum),
            ("Project_WhenTheHistoryIsShorterThanTheMinimum_ShouldProjectNothing", Project_WhenTheHistoryIsShorterThanTheMinimum_ShouldProjectNothing),
            ("IdleVcpu_ShouldFlagRunningVmsOfTwoVcpuOrMoreUnderTheThreshold", IdleVcpu_ShouldFlagRunningVmsOfTwoVcpuOrMoreUnderTheThreshold),
            ("RamSeries_WhenTwoNodes_ShouldSumUsedOverTotalPointByPoint", RamSeries_WhenTwoNodes_ShouldSumUsedOverTotalPointByPoint),
            ("RamHolders_ShouldNameTheBiggestRunningVmsAndGroupTheRest", RamHolders_ShouldNameTheBiggestRunningVmsAndGroupTheRest),
            ("CpuSeries_ShouldKeepTheLast24HoursInOrder", CpuSeries_ShouldKeepTheLast24HoursInOrder),
            ("Project_WhenRamFalls_ShouldGiveNoDate", Project_WhenRamFalls_ShouldGiveNoDate),
            ("Project_WhenAlreadyAboveTheThreshold_ShouldSayZeroDays", Project_WhenAlreadyAboveTheThreshold_ShouldSayZeroDays),
            ("Project_WhenFewerThanThreePoints_ShouldReturnNull", Project_WhenFewerThanThreePoints_ShouldReturnNull));

        void TasksByDay_ShouldCountFinishedTasksPerLocalDayAndFillEmptyDays()
        {
            var tasks = new[]
            {
                Task(_Now.AddHours(-1), TaskState.Ok), Task(_Now.AddHours(-2), TaskState.Error), Task(_Now.AddHours(-3), TaskState.Warning),
                Task(_Now.AddDays(-2), TaskState.Ok), Task(_Now.AddMinutes(-5), TaskState.Running), Task(_Now.AddDays(-9), TaskState.Ok)
            };

            var days = DashboardCharts.TasksByDay(tasks, _Now, TimeZoneInfo.Utc, 7);

            Assert.Multiple(() =>
            {
                Assert.That(days, Has.Count.EqualTo(7));
                Assert.That(days[^1], Is.EqualTo(new DayActivity(new DateOnly(2026, 10, 13), 2, 1)));
                Assert.That(days[^3], Is.EqualTo(new DayActivity(new DateOnly(2026, 10, 11), 1, 0)));
                Assert.That(days[0].Day, Is.EqualTo(new DateOnly(2026, 10, 7)));
                Assert.That(days.Sum(d => d.Succeeded + d.Failed), Is.EqualTo(4), "la tâche en cours et celle d'il y a 9 jours ne comptent pas");
            });
        }

        void HourlyRam_ShouldKeepTheMaximumOfEachHourAndLeaveEmptyHoursNull()
        {
            var cells = DashboardCharts.HourlyRam(
            [
                new NodeRrdPointDto { Time = _Now.AddMinutes(-90), MemUsed = 30, MemTotal = 100 },
                new NodeRrdPointDto { Time = _Now.AddMinutes(-70), MemUsed = 50, MemTotal = 100 },
                new NodeRrdPointDto { Time = _Now, MemUsed = 20, MemTotal = 100 },
                new NodeRrdPointDto { Time = _Now.AddHours(-30), MemUsed = 90, MemTotal = 100 }
            ], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(cells, Has.Count.EqualTo(24));
                Assert.That(cells[22], Is.EqualTo(0.5), "entre -2 h et -1 h : le plus haut des deux");
                Assert.That(cells[23], Is.EqualTo(0.2));
                Assert.That(cells.Take(22), Is.All.Null, "plus de 24 h : écarté");
            });
        }

        void RamShares_ShouldReserveTheShareOfTheBiggestOtherNodeWithinFreeRam()
        {
            var nodes = new[]
            {
                Node("a", total: 100, used: 40, loss: 30), Node("b", total: 100, used: 90, loss: 60), Node("c", total: 100, used: 20, loss: 10),
                new NodeCapacityDto { Node = "d", Online = false, MemTotal = 100 }
            };

            var shares = DashboardCharts.RamShares(nodes);

            Assert.Multiple(() =>
            {
                // a and c would each take back half of b's 60; b would take back half of a's 30, but only has 10 free.
                Assert.That(shares.Select(s => (s.Node, s.Reserved)), Is.EqualTo(new[] { ("a", 30L), ("b", 10L), ("c", 30L) }));
                Assert.That(shares.Single(s => s.Node == "a").Free, Is.EqualTo(30));
                Assert.That(DashboardCharts.Waterfall(shares), Is.EqualTo(new RamWaterfall(300, 70, 150, 80)));
            });
        }

        void OnlineRam_WhenNoNodeIsSeen_ShouldBeUnknownRatherThanZero()
        {
            // Operator of a pool: no node seen, "Labo · RAM 0,0 %" was shown.
            NodeSummary Node(string dc, bool online, long used, long total) =>
                new() { DatacenterId = dc, DatacenterName = dc, Name = $"{dc}-{used}", Status = online ? "online" : "offline", MemUsed = used, MemTotal = total };
            NodeSummary[] nodes = [Node("a", true, 30, 100), Node("a", true, 10, 100), Node("a", false, 0, 100), Node("b", false, 0, 0)];

            Assert.Multiple(() =>
            {
                Assert.That(DashboardCharts.OnlineRam(nodes, "a"), Is.EqualTo(0.2));
                Assert.That(DashboardCharts.OnlineRam(nodes, "b"), Is.Null);
                Assert.That(DashboardCharts.OnlineRam([], "a"), Is.Null);
            });
        }

        void Treemap_ShouldTileTheWholeAreaInProportion()
        {
            var tiles = DashboardCharts.Treemap([60, 20, 10, 10, 0], 2);

            Assert.Multiple(() =>
            {
                Assert.That(tiles.Select(t => t.Index), Is.EqualTo(new[] { 0, 1, 2, 3 }), "valeur nulle : pas de rectangle");
                Assert.That(tiles.Sum(t => t.Width * t.Height), Is.EqualTo(1).Within(1e-9));
                Assert.That(tiles[0].Width * tiles[0].Height, Is.EqualTo(0.6).Within(1e-9));
                Assert.That(tiles.All(t => t.X >= -1e-9 && t.Y >= -1e-9 && t.X + t.Width <= 1 + 1e-9 && t.Y + t.Height <= 1 + 1e-9), Is.True);
                Assert.That(DashboardCharts.Treemap([], 2), Is.Empty);
            });
        }

        void Project_WhenRamGrowsOnePointADay_ShouldGiveTheDaysBeforeTheThreshold()
        {
            // 40% 10 days ago, +1 point per day: 50% today, 80% in 30 days.
            var points = Enumerable.Range(0, 11).Select(i => new TrendPoint(_Now.AddDays(i - 10), 0.40 + 0.01 * i)).ToList();

            var projection = DashboardCharts.Project(points, 0.8, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(projection!.PerDay, Is.EqualTo(0.01).Within(1e-9));
                Assert.That(projection.Now, Is.EqualTo(0.5).Within(1e-9));
                Assert.That(projection.DaysLeft, Is.EqualTo(30));
            });
        }

        void Project_WhenFlatThenSteepRise_ShouldUseTheRecentSlope()
        {
            // 9 months at 40%, then +20 points in 3 months (90 days): the line of the whole series would give hundreds of days.
            var points = Enumerable.Range(0, 360).Select(i => new TrendPoint(_Now.AddDays(i - 359), i < 270 ? 0.40 : 0.40 + 0.20 * (i - 270) / 90.0)).ToList();
            var whole = Enumerable.Range(0, 360).Select(i => i < 270 ? 0.40 : 0.40 + 0.20 * (i - 270) / 90.0).ToList();
            var wholeSlope = LeastSquaresSlope(whole);

            var projection = DashboardCharts.Project(points, 0.8, _Now)!;

            Assert.Multiple(() =>
            {
                Assert.That(projection.PerDay, Is.EqualTo(0.20 / 90).Within(1e-4));
                Assert.That(projection.DaysLeft, Is.EqualTo(90).Within(2), "0,60 -> 0,80 à 0,22 point par jour");
                Assert.That(projection.DaysLeft, Is.LessThan((0.8 - 0.6) / wholeSlope / 2), "bien plus court que la droite de toute la série");
            });
        }

        void Project_WhenTheShortWindowIsSteeper_ShouldUseIt()
        {
            // 100 days: 50% then +0.1 point per day up to day 70, then +1 point per day over the last 30.
            var points = Enumerable.Range(0, 101).Select(i => new TrendPoint(_Now.AddDays(i - 100), i <= 70 ? 0.50 + 0.001 * i : 0.57 + 0.01 * (i - 70))).ToList();

            var projection = DashboardCharts.Project(points, 0.9, _Now)!;

            Assert.Multiple(() =>
            {
                Assert.That(projection.WindowDays, Is.EqualTo(30));
                Assert.That(projection.PerDay, Is.EqualTo(projection.ShortPerDay!.Value));
                Assert.That(projection.ShortPerDay, Is.GreaterThan(projection.LongPerDay!.Value));
                Assert.That(projection.DaysLeft, Is.InRange(2, 4), "0,87 -> 0,90 à 1 point par jour");
            });
        }

        void Project_WhenADayHasAPeak_ShouldFitTheDailyMaximum()
        {
            // Each day: a trough at 50% and a peak at 50% + 1 point per day; the average would rise half as fast.
            var points = Enumerable.Range(0, 20).SelectMany(i => new[]
            {
                new TrendPoint(_Now.AddDays(i - 19).AddHours(-6), 0.50), new TrendPoint(_Now.AddDays(i - 19).AddHours(-2), 0.51 + 0.01 * i)
            }).ToList();

            var projection = DashboardCharts.Project(points, 0.9, _Now)!;

            Assert.That(projection.PerDay, Is.EqualTo(0.01).Within(1e-9));
        }

        static double LeastSquaresSlope(IReadOnlyList<double> ys)
        {
            var mx = (ys.Count - 1) / 2.0;
            var my = ys.Average();
            return ys.Select((y, i) => (i - mx) * (y - my)).Sum() / ys.Select((_, i) => (i - mx) * (i - mx)).Sum();
        }

        void Project_WhenTheHistoryIsShorterThanTheMinimum_ShouldProjectNothing()
        {
            // New cluster: four days of RAM that rises all at once.
            var points = Enumerable.Range(0, 5).Select(i => new TrendPoint(_Now.AddDays(i - 4), i < 3 ? 0.1 : 0.45)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(DashboardCharts.Project(points, 0.8, _Now, minDays: 14), Is.Null);
                Assert.That(DashboardCharts.Project(points, 0.8, _Now), Is.Not.Null, "sans minimum, la droite est tracée");
                Assert.That(DashboardCharts.HistoryDays(points), Is.EqualTo(4));
            });
        }

        void IdleVcpu_ShouldFlagRunningVmsOfTwoVcpuOrMoreUnderTheThreshold()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DashboardCharts.IdleVcpu(Guest(cores: 4, peak: 0.05), 0.1), Is.True);
                Assert.That(DashboardCharts.IdleVcpu(Guest(cores: 4, peak: 0.3), 0.1), Is.False);
                Assert.That(DashboardCharts.IdleVcpu(Guest(cores: 1, peak: 0.01), 0.1), Is.False, "un seul vCPU : rien à retirer");
                Assert.That(DashboardCharts.IdleVcpu(Guest(cores: 4, peak: 0.01) with { Status = "stopped" }, 0.1), Is.False);
            });
        }

        void RamSeries_WhenTwoNodes_ShouldSumUsedOverTotalPointByPoint()
        {
            var t = _Now.AddDays(-1);
            var series = DashboardCharts.RamSeries(
            [
                [new NodeRrdPointDto { Time = t, MemUsed = 20, MemTotal = 100 }, new NodeRrdPointDto { Time = _Now, MemUsed = null, MemTotal = 100 }],
                [new NodeRrdPointDto { Time = t, MemUsed = 40, MemTotal = 100 }, new NodeRrdPointDto { Time = _Now, MemUsed = 50, MemTotal = 100 }]
            ]);

            Assert.That(series, Is.EqualTo(new[] { new TrendPoint(t, 0.3), new TrendPoint(_Now, 0.5) }));
        }

        void RamHolders_ShouldNameTheBiggestRunningVmsAndGroupTheRest()
        {
            var holders = DashboardCharts.RamHolders(
            [
                Vm(1, "sql", 64), Vm(2, "erp", 32), Vm(3, "web", 8), Vm(4, "dns", 2), Vm(5, "off", 128) with { Status = "stopped" },
                Vm(6, "tpl", 256) with { IsTemplate = true }
            ], 2);

            Assert.That(holders.Select(h => (h.Name, h.VmId, h.Bytes, h.Count)),
                Is.EqualTo(new[] { ("sql", (int?)1, 64L, 1), ("erp", 2, 32L, 1), ("", null, 10L, 2) }));
        }

        void CpuSeries_ShouldKeepTheLast24HoursInOrder()
        {
            var series = DashboardCharts.CpuSeries(
            [
                new NodeRrdPointDto { Time = _Now, Cpu = 0.4 }, new NodeRrdPointDto { Time = _Now.AddHours(-25), Cpu = 0.9 },
                new NodeRrdPointDto { Time = _Now.AddHours(-2), Cpu = 1.2 }, new NodeRrdPointDto { Time = _Now.AddHours(-1), Cpu = null }
            ], _Now);

            Assert.That(series, Is.EqualTo(new[] { new TrendPoint(_Now.AddHours(-2), 1), new TrendPoint(_Now, 0.4) }));
        }

        void Project_WhenRamFalls_ShouldGiveNoDate()
        {
            var points = Enumerable.Range(0, 5).Select(i => new TrendPoint(_Now.AddDays(i - 4), 0.6 - 0.01 * i)).ToList();

            var projection = DashboardCharts.Project(points, 0.8, _Now);

            Assert.That((projection!.ReachesAt, projection.DaysLeft), Is.EqualTo(((DateTimeOffset?)null, (int?)null)));
        }

        void Project_WhenAlreadyAboveTheThreshold_ShouldSayZeroDays()
        {
            var points = Enumerable.Range(0, 5).Select(i => new TrendPoint(_Now.AddDays(i - 4), 0.85)).ToList();

            Assert.That(DashboardCharts.Project(points, 0.8, _Now)!.DaysLeft, Is.EqualTo(0));
        }

        void Project_WhenFewerThanThreePoints_ShouldReturnNull() =>
            Assert.That(DashboardCharts.Project([new TrendPoint(_Now, 0.5), new TrendPoint(_Now.AddDays(1), 0.6)], 0.8, _Now), Is.Null);
    }

    private static GuestSummary Vm(int id, string name, long gb) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", VmId = id, Name = name, Status = "running", MemTotal = gb
    };

    private static TaskDto Task(DateTimeOffset started, TaskState state) => new()
    {
        Upid = Guid.NewGuid().ToString(), DatacenterId = "dc", DatacenterName = "DC", Node = "n", StartedAt = started, State = state
    };

    private static NodeCapacityDto Node(string name, long total, long used, long loss) =>
        new() { Node = name, Online = true, MemTotal = total, MemUsed = used, LossUsedMem = loss };

    private static GuestSummary Guest(int cores, double peak) => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", VmId = 100, Status = "running", CpuCores = cores, CpuUsage = 0.5, CpuPeak = peak
    };
}
