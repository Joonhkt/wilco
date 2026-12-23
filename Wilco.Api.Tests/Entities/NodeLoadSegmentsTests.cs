using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeLoadSegmentsTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static NodeSummary Node(string name, int cores, double cpu, long usedGb, long totalGb, double? cpuPeak = null, string status = "online") => new()
    {
        DatacenterId = "dc", DatacenterName = "DC", Name = name, Status = status, CpuCores = cores, CpuUsage = cpu, CpuPeak = cpuPeak,
        MemUsed = usedGb * Gb, MemTotal = totalGb * Gb
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Cpu_ShouldWeightHostsByCoresNowAndExtendToTheClusterPeak", Cpu_ShouldWeightHostsByCoresNowAndExtendToTheClusterPeak),
            ("Ram_ShouldSplitUsedBytesPerHostAndIgnoreOfflineHosts", Ram_ShouldSplitUsedBytesPerHostAndIgnoreOfflineHosts),
            ("Ram_WhenMoreHostsThanSlots_ShouldAddASingleOthersSegment", Ram_WhenMoreHostsThanSlots_ShouldAddASingleOthersSegment),
            ("Apportion_ShouldUseLargestRemaindersAndSumExactly", Apportion_ShouldUseLargestRemaindersAndSumExactly),
            ("Cpu_WhenEveryHostIsOffline_ShouldGiveAnEmptyBar", Cpu_WhenEveryHostIsOffline_ShouldGiveAnEmptyBar),
            ("Colors_WhenMoreHostsThanPaletteSlots_ShouldGroupTheRestAsOthers", Colors_WhenMoreHostsThanPaletteSlots_ShouldGroupTheRestAsOthers),
            ("Ram_WhenWidthsDoNotDivideEvenly_ShouldStillSumExactlyToTheTotal", Ram_WhenWidthsDoNotDivideEvenly_ShouldStillSumExactlyToTheTotal),
            ("Colors_ShouldFollowNameOrderAndKeepOfflineNodesSoNoOneIsRepainted", Colors_ShouldFollowNameOrderAndKeepOfflineNodesSoNoOneIsRepainted),
            ("Cpu_WhenNoClusterPeak_ShouldShowTheCurrentLoadWeightedByCores", Cpu_WhenNoClusterPeak_ShouldShowTheCurrentLoadWeightedByCores),
            ("Cpu_WhenClusterPeakIsBelowTheCurrentLoad_ShouldNeverDrawItUnderTheBar", Cpu_WhenClusterPeakIsBelowTheCurrentLoad_ShouldNeverDrawItUnderTheBar));

        void Cpu_ShouldWeightHostsByCoresNowAndExtendToTheClusterPeak()
        {
            // pve1: 32 cores at 25%; pve2: 8 cores at 50%. Shares: 8 and 4 cores busy (12 / 40 = 30%), that is 2/3 and 1/3.
            var nodes = new[] { Node("pve1", 32, 0.25, 0, 64, cpuPeak: 0.5), Node("pve2", 8, 0.5, 0, 64, cpuPeak: 1.0) };

            var bar = NodeLoadSegments.Cpu(nodes, clusterPeak: 0.45);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Value, Is.EqualTo(0.3).Within(1e-9));
                Assert.That(bar.Width, Is.EqualTo(300));
                Assert.That(bar.Segments.Select(s => s.Width), Is.EqualTo(new[] { 200, 100 }));
                Assert.That(bar.Segments.Select(s => s.Share), Is.EqualTo(new[] { 2 / 3.0, 1 / 3.0 }).Within(1e-9));
                Assert.That(bar.Segments.Select(s => s.Value), Is.EqualTo(new[] { 0.25, 0.5 }));
                Assert.That(bar.Peak, Is.EqualTo(0.45), "maximum du datacenter (série agrégée), pas la somme des maxima des nœuds");
            });
        }

        void Ram_ShouldSplitUsedBytesPerHostAndIgnoreOfflineHosts()
        {
            var nodes = new[] { Node("pve1", 8, 0, 96, 192), Node("pve2", 8, 0, 32, 64), Node("pve3", 8, 0, 50, 64, status: "offline") };

            var bar = NodeLoadSegments.Ram(nodes, clusterPeak: 0.75);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Value, Is.EqualTo(128.0 / 256));
                Assert.That(bar.Segments.Select(s => s.Node), Is.EqualTo(new[] { "pve1", "pve2" }), "un hôte hors ligne ne compte pas");
                Assert.That(bar.Segments.Sum(s => s.Width), Is.EqualTo(bar.Width));
                Assert.That(bar.Segments.Select(s => s.Width), Is.EqualTo(new[] { 375, 125 }));
                Assert.That(bar.Segments.Select(s => s.Slot), Is.EqualTo(new[] { 0, 1 }));
                Assert.That(bar.Peak, Is.EqualTo(0.75));
            });
        }

        void Ram_WhenMoreHostsThanSlots_ShouldAddASingleOthersSegment()
        {
            var nodes = Enumerable.Range(1, 10).Select(i => Node($"pve{i:00}", 8, 0, 10, 100)).ToList();

            var bar = NodeLoadSegments.Ram(nodes, null);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Segments, Has.Count.EqualTo(NodeLoadSegments.Slots + 1));
                Assert.That(bar.Segments[^1].Node, Is.Null);
                Assert.That(bar.Segments[^1].Slot, Is.EqualTo(-1));
                Assert.That(bar.Segments[^1].Share, Is.EqualTo(0.2).Within(1e-9));
                Assert.That(bar.Segments.Sum(s => s.Width), Is.EqualTo(bar.Width));
            });
        }

        void Apportion_ShouldUseLargestRemaindersAndSumExactly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeLoadSegments.Apportion([1, 1, 1], 1000), Is.EqualTo(new[] { 334, 333, 333 }));
                Assert.That(NodeLoadSegments.Apportion([0.5, 0.3, 0.2], 7), Is.EqualTo(new[] { 4, 2, 1 }));
                Assert.That(NodeLoadSegments.Apportion([2, 0, 1], 0), Is.EqualTo(new[] { 0, 0, 0 }));
                Assert.That(NodeLoadSegments.Apportion([0, 0], 500), Is.EqualTo(new[] { 0, 0 }));
                Assert.That(NodeLoadSegments.Apportion([1, -3, 1], 10), Is.EqualTo(new[] { 5, 0, 5 }), "un poids négatif compte pour zéro");
            });
        }

        void Cpu_WhenEveryHostIsOffline_ShouldGiveAnEmptyBar()
        {
            var bar = NodeLoadSegments.Cpu([Node("pve1", 8, 0.5, 0, 64, status: "offline")], null);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Value, Is.Zero);
                Assert.That(bar.Width, Is.Zero);
                Assert.That(bar.Segments, Is.Empty);
            });
        }

        void Colors_WhenMoreHostsThanPaletteSlots_ShouldGroupTheRestAsOthers()
        {
            var nodes = Enumerable.Range(1, 10).Select(i => Node($"pve{i:00}", 8, 0, 0, 64)).ToList();

            var colors = NodeLoadSegments.Colors(nodes);

            Assert.Multiple(() =>
            {
                Assert.That(colors.Take(NodeLoadSegments.Slots).Select(c => c.Slot), Is.EqualTo(Enumerable.Range(0, NodeLoadSegments.Slots)));
                Assert.That(colors.Skip(NodeLoadSegments.Slots).Select(c => c.Slot), Has.All.EqualTo(-1));
            });
        }

        void Ram_WhenWidthsDoNotDivideEvenly_ShouldStillSumExactlyToTheTotal()
        {
            var nodes = new[] { Node("a", 8, 0, 10, 100), Node("b", 8, 0, 10, 100), Node("c", 8, 0, 10, 100) };

            var bar = NodeLoadSegments.Ram(nodes, null);

            Assert.Multiple(() =>
            {
                Assert.That(bar.Width, Is.EqualTo(100));
                Assert.That(bar.Segments.Select(s => s.Width), Is.EqualTo(new[] { 34, 33, 33 }));
            });
        }

        void Colors_ShouldFollowNameOrderAndKeepOfflineNodesSoNoOneIsRepainted()
        {
            var colors = NodeLoadSegments.Colors([Node("pve3", 8, 0, 0, 64), Node("pve1", 8, 0, 0, 64), Node("pve2", 8, 0, 0, 64, status: "offline")]);

            Assert.That(colors, Is.EqualTo(new[] { new HostColor("pve1", 0), new HostColor("pve2", 1), new HostColor("pve3", 2) }));
        }

        void Cpu_WhenNoClusterPeak_ShouldShowTheCurrentLoadWeightedByCores()
        {
            var bar = NodeLoadSegments.Cpu([Node("pve1", 30, 0.5, 0, 64), Node("pve2", 10, 0.1, 0, 64)], clusterPeak: null);

            Assert.That(bar.Value, Is.EqualTo((30 * 0.5 + 10 * 0.1) / 40).Within(1e-9));
        }

        void Cpu_WhenClusterPeakIsBelowTheCurrentLoad_ShouldNeverDrawItUnderTheBar() =>
            Assert.That(NodeLoadSegments.Cpu([Node("pve1", 8, 0.6, 0, 64)], clusterPeak: 0.4).Peak, Is.EqualTo(0.6));
    }
}
