using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reading of non-Ceph storage during live view: one read at a time per node, never awaited by the reading, spaced retry.</summary>
[TestFixture]
public sealed class LiveStorageMemoryTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 23, 20, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _MaxAge = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan _Retry = TimeSpan.FromSeconds(60);

    private static StorageIoReading Reading(string name) =>
        new([new LiveStorageMeasures { Name = name, Kind = LiveStorageKind.Pool, ReadOps = 5 }], false);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Collect_WhenTheNodeCannotBeReadOrFails_ShouldRetryOnlyAfterTheDelay", Collect_WhenTheNodeCannotBeReadOrFails_ShouldRetryOnlyAfterTheDelay),
            ("Collect_WhenTheReadingIsStillRunning_ShouldNotWaitForItNorStartASecond", Collect_WhenTheReadingIsStillRunning_ShouldNotWaitForItNorStartASecond),
            ("Collect_WhenAReadingEnds_ShouldJoinItToTheNextSampleThenStartAnotherAndKeepItBriefly", Collect_WhenAReadingEnds_ShouldJoinItToTheNextSampleThenStartAnotherAndKeepItBriefly),
            ("Collect_WhenNoNewReadingComesInTime_ShouldDropTheOldOne", Collect_WhenNoNewReadingComesInTime_ShouldDropTheOldOne),
            ("Collect_WhenANodeIsNoLongerWatched_ShouldForgetItAndNeverReadIt", Collect_WhenANodeIsNoLongerWatched_ShouldForgetItAndNeverReadIt));

        void Collect_WhenTheNodeCannotBeReadOrFails_ShouldRetryOnlyAfterTheDelay()
        {
            var memory = new LiveStorageMemory();
            var calls = 0;
            Task<StorageIoReading?> Read(string node)
            {
                calls++;
                return calls == 1 ? Task.FromResult<StorageIoReading?>(null) : Task.FromException<StorageIoReading?>(new InvalidOperationException("ssh"));
            }

            memory.Collect(["n1"], _T0, Read, _MaxAge, _Retry);
            var noticed = memory.Collect(["n1"], _T0.AddSeconds(3), Read, _MaxAge, _Retry);
            memory.Collect(["n1"], _T0.AddSeconds(30), Read, _MaxAge, _Retry);
            memory.Collect(["n1"], _T0.AddSeconds(64), Read, _MaxAge, _Retry);
            var afterFailure = memory.Collect(["n1"], _T0.AddSeconds(67), Read, _MaxAge, _Retry);
            memory.Collect(["n1"], _T0.AddSeconds(100), Read, _MaxAge, _Retry);

            Assert.Multiple(() =>
            {
                Assert.That(noticed, Is.Empty);
                Assert.That(afterFailure, Is.Empty, "une exception est un échec, pas une erreur du relevé");
                Assert.That(calls, Is.EqualTo(2), "pas de nouvelle tentative avant le délai (journal et nœud ménagés)");
            });
        }

        void Collect_WhenTheReadingIsStillRunning_ShouldNotWaitForItNorStartASecond()
        {
            var memory = new LiveStorageMemory();
            var started = 0;
            var pending = new TaskCompletionSource<StorageIoReading?>();
            Task<StorageIoReading?> Read(string node)
            {
                started++;
                return pending.Task;
            }

            var first = memory.Collect(["n1"], _T0, Read, _MaxAge, _Retry);
            var second = memory.Collect(["n1"], _T0.AddSeconds(3), Read, _MaxAge, _Retry);

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.Empty, "le relevé de Proxmox n'attend pas SSH");
                Assert.That(second, Is.Empty);
                Assert.That(started, Is.EqualTo(1), "une seule lecture à la fois par nœud");
            });
        }

        void Collect_WhenAReadingEnds_ShouldJoinItToTheNextSampleThenStartAnotherAndKeepItBriefly()
        {
            var memory = new LiveStorageMemory();
            var started = new List<string>();
            Task<StorageIoReading?> Read(string node)
            {
                started.Add(node);
                return Task.FromResult<StorageIoReading?>(Reading("rpool" + started.Count));
            }

            memory.Collect(["n1"], _T0, Read, _MaxAge, _Retry);
            var second = memory.Collect(["n1"], _T0.AddSeconds(3), Read, _MaxAge, _Retry);
            var third = memory.Collect(["n1"], _T0.AddSeconds(6), Read, _MaxAge, _Retry);

            Assert.Multiple(() =>
            {
                Assert.That(second["n1"].Items.Single().Name, Is.EqualTo("rpool1"));
                Assert.That(third["n1"].Items.Single().Name, Is.EqualTo("rpool2"), "la lecture suivante");
                Assert.That(started, Has.Count.EqualTo(3));
            });
        }

        void Collect_WhenNoNewReadingComesInTime_ShouldDropTheOldOne()
        {
            var memory = new LiveStorageMemory();
            var blocked = new TaskCompletionSource<StorageIoReading?>();
            var calls = 0;
            Task<StorageIoReading?> Read(string node) => ++calls == 1 ? Task.FromResult<StorageIoReading?>(Reading("rpool")) : blocked.Task;

            memory.Collect(["n1"], _T0, Read, _MaxAge, _Retry);
            var fresh = memory.Collect(["n1"], _T0.AddSeconds(3), Read, _MaxAge, _Retry);
            var kept = memory.Collect(["n1"], _T0.AddSeconds(8), Read, _MaxAge, _Retry);
            var stale = memory.Collect(["n1"], _T0.AddSeconds(10), Read, _MaxAge, _Retry);

            Assert.Multiple(() =>
            {
                Assert.That(fresh, Contains.Key("n1"));
                Assert.That(kept, Contains.Key("n1"), "dans le délai : pas de trou pour une lecture un peu lente");
                Assert.That(stale, Is.Empty, "trop vieille : plus montrée");
            });
        }

        void Collect_WhenANodeIsNoLongerWatched_ShouldForgetItAndNeverReadIt()
        {
            var memory = new LiveStorageMemory();
            var read = new List<string>();
            Task<StorageIoReading?> Read(string node)
            {
                read.Add(node);
                return Task.FromResult<StorageIoReading?>(Reading("rpool"));
            }

            memory.Collect(["n1", "n2"], _T0, Read, _MaxAge, _Retry);
            var onlyN2 = memory.Collect(["n2"], _T0.AddSeconds(3), Read, _MaxAge, _Retry);

            Assert.Multiple(() =>
            {
                Assert.That(onlyN2.Keys, Is.EqualTo(new[] { "n2" }));
                Assert.That(read.Count(n => n == "n1"), Is.EqualTo(1));
            });
        }
    }
}
