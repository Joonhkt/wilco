using Entities.Models;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Load report in capacity: fill, verdicts, projection, N-1, groups, builds, saturation, limiting items.</summary>
[TestFixture]
public sealed class LoadCapacityRulesTests
{
    private const long Hour = 3600;
    private const double Gib = 1024d * 1024 * 1024;
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");
    private static readonly LoadCapacityThresholds _T = new();

    // Lundi 5 octobre 2026, 00:00 UTC.
    private static readonly long _Monday = new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static RrdRow Row(long time, params (string Key, double Value)[] values) => new(time, values.ToDictionary(v => v.Key, v => v.Value));

    private static PeakNode Node(string name, double threads, double memTotal, double memUsed = 0, double cpu = 0.1) =>
        new(name, [Row(_Monday, ("cpu", cpu), ("maxcpu", threads), ("memtotal", memTotal), ("memused", memUsed))]);

    private static PeakGuest Guest(int id, string name, string node, int vcpus, long mem, params RrdRow[] rows) =>
        new(id, name, node, vcpus, mem, rows, "running");

    /// <summary>Points of a guest: one per hour, <paramref name="used" /> vCPUs used each (cpu = share of the vCPUs).</summary>
    private static RrdRow[] Hours(int vcpus, params double[] used) =>
        [.. used.Select((u, i) => Row(_Monday + i * Hour, ("cpu", u / vcpus), ("maxcpu", (double)vcpus)))];

    private static List<(long, double)> Flat(double value, int days) => [.. Enumerable.Range(0, days + 1).Select(d => (_Monday + d * 86400L, value))];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenSharedStorageSeenByEachNode_ShouldCountItOncePerCluster", Build_WhenSharedStorageSeenByEachNode_ShouldCountItOncePerCluster),
            ("Build_WhenZfsStorageIsFull_ShouldMeasureVmStoragesNotRootDisk", Build_WhenZfsStorageIsFull_ShouldMeasureVmStoragesNotRootDisk),
            ("Build_WhenTheNodeFilterHidesNodesOfTheCluster_ShouldNotComputeN1OnTheSubset", Build_WhenTheNodeFilterHidesNodesOfTheCluster_ShouldNotComputeN1OnTheSubset),
            ("Limits_WhenSaturatedVms_ShouldGroupThemByCategory", Limits_WhenSaturatedVms_ShouldGroupThemByCategory),
            ("Build_WhenCephInstalledWithoutRawUsed_ShouldLeaveStorageUnknown", Build_WhenCephInstalledWithoutRawUsed_ShouldLeaveStorageUnknown),
            ("Ram_WhenArcSizeKnown_ShouldSubtractArcFromUsedMemory", Ram_WhenArcSizeKnown_ShouldSubtractArcFromUsedMemory),
            ("Fill_WhenLastTenthIsFullAndTrendIsFlat_ShouldSayAlreadyFull", Fill_WhenLastTenthIsFullAndTrendIsFlat_ShouldSayAlreadyFull),
            ("Builds_WhenDevVmsAboveThreshold_ShouldCountThemPerStep", Builds_WhenDevVmsAboveThreshold_ShouldCountThemPerStep),
            ("Limits_WhenSeveralRules_ShouldSortBySeverity", Limits_WhenSeveralRules_ShouldSortBySeverity),
            ("Build_WhenTwoNodes_ShouldFillClusterAxesHostsAndHealth", Build_WhenTwoNodes_ShouldFillClusterAxesHostsAndHealth),
            ("N1_WhenOthersHoldAllocatedRam_ShouldFitAndDropBiggestNode", N1_WhenOthersHoldAllocatedRam_ShouldFitAndDropBiggestNode),
            ("Saturation_WhenBusyMoreThanTenHoursAMonth_ShouldBeUndersized", Saturation_WhenBusyMoreThanTenHoursAMonth_ShouldBeUndersized),
            ("N1_WhenGuestsUseLessThanAllocated_ShouldCompareUsedRam", N1_WhenGuestsUseLessThanAllocated_ShouldCompareUsedRam),
            ("Concurrency_WhenPointsOutsideWorkHours_ShouldKeepThemOutOfWorkFigures", Concurrency_WhenPointsOutsideWorkHours_ShouldKeepThemOutOfWorkFigures),
            ("N1_WhenAllocatedExceedsRemaining_ShouldNotFitAndGiveMissing", N1_WhenAllocatedExceedsRemaining_ShouldNotFitAndGiveMissing),
            ("Fill_WhenNoPoint_ShouldBeUnknownWithTrendUnknown", Fill_WhenNoPoint_ShouldBeUnknownWithTrendUnknown),
            ("Builds_WhenNoStep_ShouldGiveUnknownDurations", Builds_WhenNoStep_ShouldGiveUnknownDurations),
            ("Fill_WhenRamP95AroundThreshold_ShouldGiveVerdict (75.5, LoadVerdict.Short)", () => Fill_WhenRamP95AroundThreshold_ShouldGiveVerdict(75.5, LoadVerdict.Short)),
            ("Fill_WhenRamP95AroundThreshold_ShouldGiveVerdict (74.5, LoadVerdict.Enough)", () => Fill_WhenRamP95AroundThreshold_ShouldGiveVerdict(74.5, LoadVerdict.Enough)),
            ("Saturation_WhenFullForSevenHoursInARow_ShouldBeAnomaly", Saturation_WhenFullForSevenHoursInARow_ShouldBeAnomaly),
            ("Fill_WhenAboveTarget_ShouldGiveMissingQuantity", Fill_WhenAboveTarget_ShouldGiveMissingQuantity),
            ("MonthsToFull_WhenRisingOnePointADay_ShouldProjectOneMonth", MonthsToFull_WhenRisingOnePointADay_ShouldProjectOneMonth),
            ("Build_WhenStoragesNotRead_ShouldFallBackToRootDisk", Build_WhenStoragesNotRead_ShouldFallBackToRootDisk),
            ("Build_WhenNoVmStorage_ShouldLeaveStorageUnknown", Build_WhenNoVmStorage_ShouldLeaveStorageUnknown),
            ("Projection_WhenAlreadyFull_ShouldSayFull", Projection_WhenAlreadyFull_ShouldSayFull),
            ("MonthsToFull_WhenHistoryShorterThanMinimum_ShouldBeNull", MonthsToFull_WhenHistoryShorterThanMinimum_ShouldBeNull),
            ("MonthsToFull_WhenFalling_ShouldBeNull", MonthsToFull_WhenFalling_ShouldBeNull),
            ("Saturation_WhenTouchingCeilingWithLowAverage_ShouldBeBurst", Saturation_WhenTouchingCeilingWithLowAverage_ShouldBeBurst),
            ("Limits_WhenHostThreadsAroundThreshold_ShouldFlagOnlyAbove (80.5, true)", () => Limits_WhenHostThreadsAroundThreshold_ShouldFlagOnlyAbove(80.5, true)),
            ("Limits_WhenHostThreadsAroundThreshold_ShouldFlagOnlyAbove (80, false)", () => Limits_WhenHostThreadsAroundThreshold_ShouldFlagOnlyAbove(80, false)),
            ("AlreadyFull_WhenOnlyLastPointIsFull_ShouldBeFalse", AlreadyFull_WhenOnlyLastPointIsFull_ShouldBeFalse),
            ("AlreadyFull_WhenUnderThreePoints_ShouldBeFalse", AlreadyFull_WhenUnderThreePoints_ShouldBeFalse),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("test-x-app-03", LoadVmGroup.Dev)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("test-x-app-03", LoadVmGroup.Dev)),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("TEST-APP", LoadVmGroup.Dev)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("TEST-APP", LoadVmGroup.Dev)),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("build-01", LoadVmGroup.Ci)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("build-01", LoadVmGroup.Ci)),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("cicd-runner", LoadVmGroup.Ci)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("cicd-runner", LoadVmGroup.Ci)),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("test-feature", LoadVmGroup.Other)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("test-feature", LoadVmGroup.Other)),
            ("""Groups_WhenNameMatchesPattern_ShouldClassify ("shop-db", LoadVmGroup.Other)""", () => Groups_WhenNameMatchesPattern_ShouldClassify("shop-db", LoadVmGroup.Other)),
            ("Saturation_WhenNeverHigh_ShouldBeNull", Saturation_WhenNeverHigh_ShouldBeNull),
            ("Missing_WhenBelowTarget_ShouldBeNull", Missing_WhenBelowTarget_ShouldBeNull),
            ("N1_WhenSingleNode_ShouldBeNull", N1_WhenSingleNode_ShouldBeNull),
            ("Groups_WhenNoPattern_ShouldPutEverythingInOther", Groups_WhenNoPattern_ShouldPutEverythingInOther));

        void Build_WhenSharedStorageSeenByEachNode_ShouldCountItOncePerCluster()
        {
            var nodes = new[] { new PeakNode("a", [Row(_Monday, ("maxcpu", 8d))]), new PeakNode("b", [Row(_Monday, ("maxcpu", 8d))]) };
            var storages = new[]
            {
                Store("nfs", "a", "nfs", true, 400, 1000), Store("nfs", "b", "nfs", true, 400, 1000),
                Store("lvm", "a", "lvmthin", false, 100, 200), Store("lvm", "b", "lvmthin", false, 100, 200)
            };

            var cluster = LoadCapacityRules.Build(WithStorages(nodes, storages)).Axes.Single(a => a.Axis == LoadAxis.Storage);

            // (400 + 100 + 100) / (1000 + 200 + 200)
            Assert.Multiple(() =>
            {
                Assert.That(cluster.Total, Is.EqualTo(1400));
                Assert.That(cluster.P95, Is.EqualTo(600d / 1400 * 100).Within(0.001));
            });
        }

        void Build_WhenZfsStorageIsFull_ShouldMeasureVmStoragesNotRootDisk()
        {
            // System disk empty (10%), but the ZFS holding the VMs is 95% full.
            var nodes = new[] { new PeakNode("a", [Row(_Monday, ("maxcpu", 8d), ("rootused", 10d), ("roottotal", 100d))]) };
            var storages = new[] { Store("local-zfs", "a", "zfspool", false, 95, 100), Store("isos", "a", "dir", false, 5, 100, "iso,backup") };

            var storage = LoadCapacityRules.Build(WithStorages(nodes, storages)).Hosts.Single().Axes.Single(a => a.Axis == LoadAxis.Storage);

            Assert.Multiple(() =>
            {
                Assert.That(storage.P95, Is.EqualTo(95).Within(0.001));
                Assert.That(storage.Verdict, Is.EqualTo(LoadVerdict.Short));
                Assert.That(storage.Total, Is.EqualTo(100));
                Assert.That(storage.MonthsToFull, Is.Null);
                Assert.That(storage.Trace.Sources, Is.EqualTo(new[] { LoadSource.Inventory }));
            });
        }

        void Build_WhenTheNodeFilterHidesNodesOfTheCluster_ShouldNotComputeN1OnTheSubset()
        {
            var nodes = new[] { Node("a", 32, 100 * Gib, 90 * Gib, 0.5), Node("b", 32, 100 * Gib, 40 * Gib, 0.2) };
            LoadCapacityInput Input(bool filtered) => new(nodes, [], [], new Dictionary<string, NodeHardwareSpecs?>(), new LoadCephDto(), new LoadTraceDto { Cf = "MAX" }, _Paris, _T,
                NodeFiltered: filtered);

            var filtered = LoadCapacityRules.Build(Input(true));
            var whole = LoadCapacityRules.Build(Input(false));

            Assert.Multiple(() =>
            {
                Assert.That(filtered.N1, Is.Null, "pas de N-1 sur une partie du cluster");
                Assert.That(filtered.N1NodeFiltered, Is.True);
                Assert.That(whole.N1, Is.Not.Null);
                Assert.That(whole.N1NodeFiltered, Is.False);
            });
        }

        void Limits_WhenSaturatedVms_ShouldGroupThemByCategory()
        {
            var vms = new[]
            {
                new LoadSaturatedVmDto { Name = "x", Node = "a", Category = LoadSaturation.Undersized, BusyHoursPerMonth = 20 },
                new LoadSaturatedVmDto { Name = "y", Node = "b", Category = LoadSaturation.Undersized, BusyHoursPerMonth = 12 }
            };

            var line = LoadLimitRules.Limits([], vms, null, _T, new LoadTraceDto()).Single();

            Assert.That(line.Kind, Is.EqualTo(LoadLimitKind.VmUndersized));
            Assert.That(line.Concerned, Is.EqualTo(new[] { "x", "y" }));
            Assert.That(line.Measure, Is.EqualTo(20));
            Assert.That(line.When, Is.EqualTo(LoadWhen.VmRestart));
        }

        void Build_WhenCephInstalledWithoutRawUsed_ShouldLeaveStorageUnknown()
        {
            var nodes = new[] { Node("a", 32, 100 * Gib, 90 * Gib, 0.5), Node("b", 32, 100 * Gib, 40 * Gib, 0.2) };
            var ceph = new LoadCephDto { Installed = true, RawTotal = 1000, RawUsed = null };
            var input = new LoadCapacityInput(nodes, [], [], new Dictionary<string, NodeHardwareSpecs?>(), ceph, new LoadTraceDto { Cf = "MAX" }, _Paris, _T);

            var storage = LoadCapacityRules.Build(input).Axes.Single(a => a.Axis == LoadAxis.Storage);

            Assert.Multiple(() =>
            {
                Assert.That(storage.Verdict, Is.EqualTo(LoadVerdict.Unknown));
                Assert.That(storage.P95, Is.Null);
                Assert.That(storage.Trace.Sources, Is.EqualTo(new[] { LoadSource.Ceph }));
            });
        }

        void Ram_WhenArcSizeKnown_ShouldSubtractArcFromUsedMemory()
        {
            var withArc = Row(_Monday, ("memused", 80d), ("memtotal", 100d), ("arcsize", 50d));
            var withoutArc = Row(_Monday, ("memused", 80d), ("memtotal", 100d));
            var arcOverUsed = Row(_Monday, ("memused", 40d), ("memtotal", 100d), ("arcsize", 50d));

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityRules.Ram(withArc), Is.EqualTo((30d, 100d)));
                Assert.That(LoadCapacityRules.Ram(withoutArc), Is.EqualTo((80d, 100d)));
                Assert.That(LoadCapacityRules.Ram(arcOverUsed), Is.EqualTo((0d, 100d)));
            });
        }

        void Fill_WhenLastTenthIsFullAndTrendIsFlat_ShouldSayAlreadyFull()
        {
            var points = Enumerable.Range(0, 20).Select(i => (Time: _Monday + i * Hour, Value: i >= 17 ? 100d : 40d)).ToList();

            var fill = LoadCapacityRules.Fill(LoadAxis.Cpu, points, 8, _T, new LoadTraceDto());

            Assert.Multiple(() =>
            {
                Assert.That(LoadCapacityRules.AlreadyFull(points), Is.True);
                Assert.That(fill.MonthsToFull, Is.Null);
                Assert.That(fill.ProjectionText, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Load_Capacity_AlreadyFull,
                    global::Entities.Resources.Messages.Load_Axis_Cpu)));
            });
        }

        void Builds_WhenDevVmsAboveThreshold_ShouldCountThemPerStep()
        {
            var t = _T with { DevPatterns = "dev-*" };
            var guests = new[]
            {
                Guest(1, "dev-1", "a", 8, 0, Hours(8, 4, 1, 4)), Guest(2, "dev-2", "a", 8, 0, Hours(8, 5, 1, 2)), Guest(3, "web", "a", 8, 0, Hours(8, 8, 8, 8))
            };

            var builds = LoadCapacityVmRules.Builds(guests, new LoadVmGroups(t.DevPatterns, t.CiPatterns), t, Hour, _Paris, new LoadTraceDto());

            Assert.That(builds.HasDevGroup, Is.True);
            Assert.That(builds.Peak, Is.EqualTo(2));
            Assert.That(builds.Histogram.Select(b => (b.Builds, b.Seconds)), Is.EqualTo(new[] { (0, Hour), (1, Hour), (2, Hour) }));
        }

        void Limits_WhenSeveralRules_ShouldSortBySeverity()
        {
            var facts = new[] { new LoadNodeFacts("a", 90, 2, 120, 80, 0, 7), new LoadNodeFacts("b", 10, 15, 50, 40, 512d * 1024 * 1024, 1) };
            var n1 = new LoadN1Dto { Node = "a", Fits = false, RamPercent = 130 };

            var limits = LoadLimitRules.Limits(facts, [], n1, _T, new LoadTraceDto());

            Assert.That(limits.Select(l => l.Kind), Is.EqualTo(new[]
            {
                LoadLimitKind.N1, LoadLimitKind.RamOvercommit, LoadLimitKind.Swap, LoadLimitKind.Contention, LoadLimitKind.HostCpu, LoadLimitKind.LocalDisk
            }));
            Assert.That(limits[0].When, Is.EqualTo(LoadWhen.Purchase));
            Assert.That(limits.All(l => l.Finding.Length > 0 && l.Action.Length > 0), Is.True);
        }

        void Build_WhenTwoNodes_ShouldFillClusterAxesHostsAndHealth()
        {
            var nodes = new[] { Node("a", 32, 100 * Gib, 90 * Gib, 0.5), Node("b", 32, 100 * Gib, 40 * Gib, 0.2) };
            var input = new LoadCapacityInput(nodes, [], [], new Dictionary<string, NodeHardwareSpecs?>(), new LoadCephDto(), new LoadTraceDto { Cf = "MAX" }, _Paris, _T);

            var capacity = LoadCapacityRules.Build(input);

            Assert.That(capacity.Axes.Select(a => a.Axis), Is.EqualTo(new[] { LoadAxis.Cpu, LoadAxis.Ram, LoadAxis.Storage, LoadAxis.Iowait }));
            Assert.That(capacity.Axes[1].P95, Is.EqualTo(65).Within(0.001));
            Assert.That(capacity.Hosts.Single(h => h.Node == "a").Verdict, Is.EqualTo(LoadVerdict.Short));
            Assert.That(capacity.Health.Select(h => h.Node), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(capacity.Caveats, Has.Count.EqualTo(4));
        }

        void N1_WhenOthersHoldAllocatedRam_ShouldFitAndDropBiggestNode()
        {
            var nodes = new[] { Node("a", 32, 256 * Gib), Node("b", 32, 128 * Gib), Node("c", 32, 128 * Gib) };
            var guests = new[] { Guest(1, "vm", "a", 4, (long)(200 * Gib), Hours(4, 1)) };

            var n1 = LoadCapacityRules.N1(nodes, guests, new LoadTraceDto())!;

            Assert.That(n1.Node, Is.EqualTo("a"));
            Assert.That(n1.Fits, Is.True);
            Assert.That(n1.RamLeft / Gib, Is.EqualTo(256));
            Assert.That(n1.RamMissing, Is.Null);
        }

        void Saturation_WhenBusyMoreThanTenHoursAMonth_ShouldBeUndersized()
        {
            // 30 days of hourly points, 11 hours at 85% (never 6 h in a row): 11 h per month.
            var used = Enumerable.Repeat(1d, 720).ToArray();
            foreach (var i in Enumerable.Range(0, 11))
                used[i * 24] = 3.4;

            var vm = LoadCapacityVmRules.Saturation(Guest(1, "vm", "a", 4, 0, Hours(4, used)), new LoadVmGroups("", ""), _T, Hour);

            Assert.That(vm!.Category, Is.EqualTo(LoadSaturation.Undersized));
            Assert.That(vm.BusyHoursPerMonth, Is.EqualTo(11).Within(0.01));
        }

        void N1_WhenGuestsUseLessThanAllocated_ShouldCompareUsedRam()
        {
            var nodes = new[] { Node("a", 32, 256 * Gib), Node("b", 32, 128 * Gib) };
            RrdRow[] rows = [Row(_Monday, ("mem", 60 * Gib)), Row(_Monday + Hour, ("mem", 80 * Gib))];
            var guests = new[] { Guest(1, "vm", "a", 4, (long)(200 * Gib), rows) };

            var n1 = LoadCapacityRules.N1(nodes, guests, new LoadTraceDto())!;

            Assert.That(n1.RamAllocatedRunning / Gib, Is.EqualTo(80).Within(0.001));
            Assert.That(n1.Fits, Is.True);
        }

        void Concurrency_WhenPointsOutsideWorkHours_ShouldKeepThemOutOfWorkFigures()
        {
            // Monday 00:00 UTC = 02:00 in Paris (outside working hours), then 10:00 and 11:00 in Paris.
            var guest = Guest(1, "vm", "a", 8, 0, Row(_Monday, ("cpu", 1d), ("maxcpu", 8d)), Row(_Monday + 8 * Hour, ("cpu", 0.25), ("maxcpu", 8d)),
                Row(_Monday + 9 * Hour, ("cpu", 0.5), ("maxcpu", 8d)));

            var c = LoadCapacityRules.Concurrency("a", [guest], [Node("a", 16, Gib)], 8, _T, _Paris, new LoadTraceDto());

            Assert.That(c.Peak, Is.EqualTo(8));
            Assert.That(c.WorkPeak, Is.EqualTo(4));
        }

        void N1_WhenAllocatedExceedsRemaining_ShouldNotFitAndGiveMissing()
        {
            var nodes = new[] { Node("a", 32, 256 * Gib), Node("b", 32, 128 * Gib) };
            var guests = new[] { Guest(1, "vm", "a", 4, (long)(200 * Gib), Hours(4, 1)) };

            var n1 = LoadCapacityRules.N1(nodes, guests, new LoadTraceDto())!;

            Assert.That(n1.Fits, Is.False);
            Assert.That(n1.RamMissing! / Gib, Is.EqualTo(72).Within(0.001));
        }

        void Fill_WhenNoPoint_ShouldBeUnknownWithTrendUnknown()
        {
            var fill = LoadCapacityRules.Fill(LoadAxis.Cpu, [], 32, _T, new LoadTraceDto());

            Assert.That(fill.Verdict, Is.EqualTo(LoadVerdict.Unknown));
            Assert.That(fill.MonthsToFull, Is.Null);
            Assert.That(fill.ProjectionText, Is.Not.Empty);
        }

        void Builds_WhenNoStep_ShouldGiveUnknownDurations()
        {
            var t = _T with { DevPatterns = "dev-*" };
            var guests = new[] { Guest(1, "dev-1", "a", 8, 0, Hours(8, 4, 1)) };

            var builds = LoadCapacityVmRules.Builds(guests, new LoadVmGroups(t.DevPatterns, t.CiPatterns), t, null, _Paris, new LoadTraceDto());

            Assert.That(builds.Histogram.Select(b => b.Seconds).ToArray(), Has.Length.EqualTo(2).And.All.Null);
        }

        void Fill_WhenRamP95AroundThreshold_ShouldGiveVerdict(double percent, LoadVerdict expected)
        {
            var fill = LoadCapacityRules.Fill(LoadAxis.Ram, Flat(percent, 2), 100, _T, new LoadTraceDto());

            Assert.That(fill.Verdict, Is.EqualTo(expected));
            Assert.That(fill.VerdictText, Does.Contain("RAM"));
        }

        void Saturation_WhenFullForSevenHoursInARow_ShouldBeAnomaly()
        {
            var vm = LoadCapacityVmRules.Saturation(Guest(1, "vm", "a", 4, 0, Hours(4, [.. Enumerable.Repeat(4d, 7), 1])), new LoadVmGroups("", ""), _T, Hour);

            Assert.That(vm!.Category, Is.EqualTo(LoadSaturation.Anomaly));
            Assert.That(vm.LongestFullSeconds, Is.EqualTo(7 * Hour));
        }

        void Fill_WhenAboveTarget_ShouldGiveMissingQuantity()
        {
            var fill = LoadCapacityRules.Fill(LoadAxis.Ram, Flat(85, 2), 100 * Gib, _T, new LoadTraceDto());

            // 85 GiB used, 70% targeted: 85 / 0.7 − 100 ≈ 21.4 GiB.
            Assert.That(fill.Missing! / Gib, Is.EqualTo(85 / 0.7 - 100).Within(0.01));
        }

        void MonthsToFull_WhenRisingOnePointADay_ShouldProjectOneMonth()
        {
            // 40% → 70% in 30 days: 1 point per day, 30 points left, that is 30 days.
            var points = Enumerable.Range(0, 31).Select(d => (_Monday + d * 86400L, 40d + d)).ToList();

            Assert.That(LoadCapacityRules.MonthsToFull(points, 14), Is.EqualTo(1).Within(0.001));
        }

        void Build_WhenStoragesNotRead_ShouldFallBackToRootDisk()
        {
            var nodes = new[] { new PeakNode("a", [Row(_Monday, ("maxcpu", 8d), ("rootused", 30d), ("roottotal", 100d))]) };

            var storage = LoadCapacityRules.Build(WithStorages(nodes, null)).Hosts.Single().Axes.Single(a => a.Axis == LoadAxis.Storage);

            Assert.That(storage.P95, Is.EqualTo(30).Within(0.001));
        }

        void Build_WhenNoVmStorage_ShouldLeaveStorageUnknown()
        {
            var nodes = new[] { new PeakNode("a", [Row(_Monday, ("maxcpu", 8d), ("rootused", 99d), ("roottotal", 100d))]) };

            var storage = LoadCapacityRules.Build(WithStorages(nodes, [Store("isos", "a", "dir", false, 5, 100, "iso")])).Hosts.Single().Axes.Single(a => a.Axis == LoadAxis.Storage);

            Assert.That(storage.Verdict, Is.EqualTo(LoadVerdict.Unknown));
        }

        void Projection_WhenAlreadyFull_ShouldSayFull()
        {
            var fill = LoadCapacityRules.Fill(LoadAxis.Ram, Flat(105, 20), 100 * Gib, _T, new LoadTraceDto());

            Assert.That(fill.ProjectionText, Does.Contain("déjà plein").And.Not.Contain("mois"));
        }

        void MonthsToFull_WhenHistoryShorterThanMinimum_ShouldBeNull()
        {
            var points = Enumerable.Range(0, 10).Select(d => (_Monday + d * 86400L, 40d + d)).ToList();

            Assert.That(LoadCapacityRules.MonthsToFull(points, 14), Is.Null);
        }

        void MonthsToFull_WhenFalling_ShouldBeNull()
        {
            var points = Enumerable.Range(0, 31).Select(d => (_Monday + d * 86400L, 70d - d)).ToList();

            Assert.That(LoadCapacityRules.MonthsToFull(points, 14), Is.Null);
        }

        void Saturation_WhenTouchingCeilingWithLowAverage_ShouldBeBurst()
        {
            var vm = LoadCapacityVmRules.Saturation(Guest(1, "vm", "a", 4, 0, Hours(4, 4, 1, 1, 1)), new LoadVmGroups("", ""), _T, Hour);

            Assert.That(vm!.Category, Is.EqualTo(LoadSaturation.Burst));
        }

        void Limits_WhenHostThreadsAroundThreshold_ShouldFlagOnlyAbove(double percent, bool expected)
        {
            var limits = LoadLimitRules.Limits([new LoadNodeFacts("a", percent, null, null, null, null, null)], [], null, _T, new LoadTraceDto());

            Assert.That(limits.Any(l => l.Kind == LoadLimitKind.HostCpu), Is.EqualTo(expected));
        }

        void AlreadyFull_WhenOnlyLastPointIsFull_ShouldBeFalse()
        {
            var points = Enumerable.Range(0, 300).Select(i => (Time: _Monday + i * Hour, Value: i == 299 ? 100d : 40d)).ToList();

            Assert.That(LoadCapacityRules.AlreadyFull(points), Is.False);
        }

        void AlreadyFull_WhenUnderThreePoints_ShouldBeFalse()
        {
            Assert.That(LoadCapacityRules.AlreadyFull([(_Monday, 100d), (_Monday + Hour, 100d)]), Is.False);
        }

        void Groups_WhenNameMatchesPattern_ShouldClassify(string name, LoadVmGroup expected) =>
            Assert.That(new LoadVmGroups("test-*app*", "build-*, cicd-*").Of(name), Is.EqualTo(expected));

        void Saturation_WhenNeverHigh_ShouldBeNull() =>
            Assert.That(LoadCapacityVmRules.Saturation(Guest(1, "vm", "a", 4, 0, Hours(4, 1, 2, 1)), new LoadVmGroups("", ""), _T, Hour), Is.Null);

        void Missing_WhenBelowTarget_ShouldBeNull() => Assert.That(LoadCapacityRules.Missing(60, 100, 70), Is.Null);

        void N1_WhenSingleNode_ShouldBeNull() => Assert.That(LoadCapacityRules.N1([Node("a", 32, 256 * Gib)], [], new LoadTraceDto()), Is.Null);

        void Groups_WhenNoPattern_ShouldPutEverythingInOther() => Assert.That(new LoadVmGroups("", "").Of("test-app-01"), Is.EqualTo(LoadVmGroup.Other));
    }

    private static StorageSummary Store(string name, string node, string type, bool shared, long used, long total, string content = "images,rootdir") =>
        new() { DatacenterId = "dc", Storage = name, Node = node, Type = type, Shared = shared, Active = true, Used = used, Total = total, Content = content };

    private static LoadCapacityInput WithStorages(IReadOnlyList<PeakNode> nodes, IReadOnlyList<StorageSummary>? storages) =>
        new(nodes, [], [], new Dictionary<string, NodeHardwareSpecs?>(), new LoadCephDto(), new LoadTraceDto { Cf = "MAX" }, _Paris, _T, DateTimeOffset.FromUnixTimeSeconds(_Monday), storages);
}
