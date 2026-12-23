using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Curves of non-Ceph storage: pools and disks seen in the readings, node totals, nodes without iostat.</summary>
[TestFixture]
public sealed class LiveStoragePlotTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 23, 20, 0, 0, TimeSpan.Zero);

    private static LiveStorageMeasures Pool(string name, double read, double write) => new() { Name = name, Kind = LiveStorageKind.Pool, ReadOps = read, WriteOps = write };

    private static LiveStorageMeasures Disk(string name, double read, double write) => new() { Name = name, Kind = LiveStorageKind.Disk, ReadOps = read, WriteOps = write };

    private static LiveSampleDto Sample(int seconds, params LiveNodePoint[] nodes) =>
        new() { DatacenterId = "dc", At = _T0.AddSeconds(seconds), Nodes = nodes };

    private static LiveNodePoint Node(string name, bool missing = false, params LiveStorageMeasures[] storage) =>
        new(name, new LiveMeasures(), Storage: storage.Length == 0 ? null : storage, IostatMissing: missing);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Total_ShouldSumTheDisksAndOnlyFallBackToPoolsWithoutThem", Total_ShouldSumTheDisksAndOnlyFallBackToPoolsWithoutThem),
            ("Keys_ShouldListPoolsBeforeDisksPerNodeAndCoverASingleNodeOnRequest", Keys_ShouldListPoolsBeforeDisksPerNodeAndCoverASingleNodeOnRequest),
            ("MissingIostat_ShouldNameTheNodesOfTheLastReachableSampleOnly", MissingIostat_ShouldNameTheNodesOfTheLastReachableSampleOnly),
            ("Series_WhenTheElementIsAbsentFromASample_ShouldLeaveAGap", Series_WhenTheElementIsAbsentFromASample_ShouldLeaveAGap));

        void Total_ShouldSumTheDisksAndOnlyFallBackToPoolsWithoutThem()
        {
            var samples = new[]
            {
                Sample(0, Node("n1", false, Pool("rpool", 100, 50), Disk("sda", 60, 30), Disk("sdb", 40, 20)), Node("n2", true, Pool("tank", 7, 3))),
                Sample(3, Node("n3"))
            };

            var reads = LiveStoragePlot.Total(samples, m => m.ReadOps);
            var onlyN2 = LiveStoragePlot.Total(samples, m => m.WriteOps, "n2");

            Assert.Multiple(() =>
            {
                Assert.That(reads[0].Value, Is.EqualTo(107), "disques de n1 (60 + 40), pas aussi son pool ; le pool de n2 faute de disques");
                Assert.That(reads[1].Value, Is.Null, "aucune lecture : un trou");
                Assert.That(onlyN2[0].Value, Is.EqualTo(3));
            });
        }

        void Keys_ShouldListPoolsBeforeDisksPerNodeAndCoverASingleNodeOnRequest()
        {
            var samples = new[]
            {
                Sample(0, Node("n2", false, Disk("sda", 1, 1)), Node("n1", false, Disk("sda", 1, 1), Pool("rpool", 1, 1))),
                Sample(3, Node("n1", false, Pool("tank", 1, 1)))
            };

            Assert.Multiple(() =>
            {
                Assert.That(LiveStoragePlot.Keys(samples).Select(k => k.Title(true)), Is.EqualTo(new[] { "n1 · rpool", "n1 · tank", "n1 · sda", "n2 · sda" }));
                Assert.That(LiveStoragePlot.Keys(samples, "n2").Select(k => k.Title(false)), Is.EqualTo(new[] { "sda" }));
            });
        }

        void MissingIostat_ShouldNameTheNodesOfTheLastReachableSampleOnly()
        {
            var samples = new[] { Sample(0, Node("n2", true), Node("n1", true), Node("n3", false, Disk("sda", 1, 1))) };
            var down = new[] { samples[0], new LiveSampleDto { DatacenterId = "dc", At = _T0.AddSeconds(3), Reachable = false } };

            Assert.Multiple(() =>
            {
                Assert.That(LiveStoragePlot.MissingIostat(samples), Is.EqualTo(new[] { "n1", "n2" }));
                Assert.That(LiveStoragePlot.MissingIostat(samples, "n3"), Is.Empty);
                Assert.That(LiveStoragePlot.MissingIostat(down), Is.Empty, "datacenter injoignable : rien d'actuel à dire");
                Assert.That(LiveStoragePlot.MissingIostat([]), Is.Empty);
            });
        }

        void Series_WhenTheElementIsAbsentFromASample_ShouldLeaveAGap()
        {
            var key = new LiveStorageKey("n1", "rpool", LiveStorageKind.Pool);
            var samples = new[] { Sample(0, Node("n1", false, Pool("rpool", 10, 4))), Sample(3, Node("n1")), Sample(6, Node("n1", false, Pool("rpool", 12, 5))) };

            var series = LiveStoragePlot.Series(samples, key, m => m.ReadOps);

            Assert.That(series.Select(p => p.Value), Is.EqualTo(new double?[] { 10, null, 12 }));
        }
    }
}
