using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class QemuRefreshRulesTests
{
    private const long Gb = 1L << 30;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Outdated_WhenInstalledUpstreamIsNewer_ShouldListOnlyReadableAndNewer", Outdated_WhenInstalledUpstreamIsNewer_ShouldListOnlyReadableAndNewer),
            ("DoneSince_WhenProcessStartedAfterTheReference_ShouldBeDone", DoneSince_WhenProcessStartedAfterTheReference_ShouldBeDone),
            ("Targets_WhenANodeHasAnOlderOrUnknownQemu_ShouldNeverOfferIt", Targets_WhenANodeHasAnOlderOrUnknownQemu_ShouldNeverOfferIt),
            ("Plan_WhenSeveralSources_ShouldTakeOneVmOfEachNodeInTurn", Plan_WhenSeveralSources_ShouldTakeOneVmOfEachNodeInTurn),
            ("Plan_WhenTargetsFill_ShouldNeverGoAboveTheReserve", Plan_WhenTargetsFill_ShouldNeverGoAboveTheReserve),
            ("Plan_WhenAVmLeavesItsTarget_ShouldRetryTheVmWithoutRoomAfterIt", Plan_WhenAVmLeavesItsTarget_ShouldRetryTheVmWithoutRoomAfterIt),
            ("LocalBlockers_WhenLocalDiskOrIso_ShouldNotBeLiveMigrated", LocalBlockers_WhenLocalDiskOrIso_ShouldNotBeLiveMigrated),
            ("SmallCephDisks_WhenTpmCdromOrUnused_ShouldKeepThemOut", SmallCephDisks_WhenTpmCdromOrUnused_ShouldKeepThemOut),
            ("TemporaryStorages_WhenNotOnEveryNodeOrRbdOrFull_ShouldKeepThemOut", TemporaryStorages_WhenNotOnEveryNodeOrRbdOrFull_ShouldKeepThemOut),
            ("CephReady_WhenErrorOrInactivePg_ShouldWait", CephReady_WhenErrorOrInactivePg_ShouldWait),
            ("CephReference_WhenTheLastCephJobWasCut_ShouldKeepItsReference", CephReference_WhenTheLastCephJobWasCut_ShouldKeepItsReference));

        void Outdated_WhenInstalledUpstreamIsNewer_ShouldListOnlyReadableAndNewer() =>
            Assert.Multiple(() =>
            {
                Assert.That(QemuRefreshRules.Outdated("9.0.2", "9.2.0-1"), Is.True);
                Assert.That(QemuRefreshRules.Outdated("9.2.0", "9.2.0-1"), Is.False);
                Assert.That(QemuRefreshRules.Outdated("9.0.2-3", "9.0.2-4"), Is.False, "paquet seul : pas vu");
                Assert.That(QemuRefreshRules.Outdated("garbage", "9.2.0-1"), Is.False);
                Assert.That(QemuRefreshRules.Outdated("9.0.2", null), Is.False);
                Assert.That(QemuRefreshRules.Outdated("8.1", "8.1.5-6"), Is.True);
            });

        void DoneSince_WhenProcessStartedAfterTheReference_ShouldBeDone()
        {
            var now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
            var reference = now.AddHours(-1);
            Assert.Multiple(() =>
            {
                Assert.That(QemuRefreshRules.DoneSince(600, now, reference), Is.True);
                Assert.That(QemuRefreshRules.DoneSince(7200, now, reference), Is.False);
                Assert.That(QemuRefreshRules.DoneSince(null, now, reference), Is.False);
                Assert.That(QemuRefreshRules.DoneSince(0, now, now.AddMilliseconds(-400)), Is.False, "uptime tronquée : relancée peut-être avant la référence");
                Assert.That(QemuRefreshRules.DoneSince(3600, now, reference), Is.False, "départ dans la seconde avant la référence : pas sûr");
            });
        }

        void Targets_WhenANodeHasAnOlderOrUnknownQemu_ShouldNeverOfferIt() =>
            Assert.That(QemuRefreshRules.Targets("a", new Dictionary<string, string?>
            {
                ["a"] = "9.2.0-1", ["b"] = "9.2.0-1", ["c"] = "9.0.2-4", ["d"] = null, ["e"] = "?", ["f"] = "9.2.0-3"
            }), Is.EqualTo(new[] { "b", "f" }));

        void Plan_WhenSeveralSources_ShouldTakeOneVmOfEachNodeInTurn()
        {
            QemuRefreshNode[] nodes = [new("a", true, 0, 100 * Gb), new("b", true, 0, 100 * Gb), new("c", true, 0, 100 * Gb)];
            var all = new HashSet<string> { "a", "b", "c" };
            QemuRefreshGuest[] guests = [new(101, "a", Gb, all), new(102, "a", Gb, all), new(201, "b", Gb, all), new(301, "c", Gb, all)];
            var plan = QemuRefreshRules.Plan(nodes, guests, ["a", "b", "c"], 20);
            Assert.That(plan.Select(m => m.VmId), Is.EqualTo(new[] { 101, 201, 301, 102 }));
        }

        void Plan_WhenTargetsFill_ShouldNeverGoAboveTheReserve()
        {
            // b can receive 10 GB under the 20% reserve: the 1st VM fits, the 2nd has no more room; c is not allowed for 102.
            QemuRefreshNode[] nodes = [new("a", true, 70 * Gb, 100 * Gb), new("b", true, 70 * Gb, 100 * Gb), new("c", true, 0, 100 * Gb)];
            QemuRefreshGuest[] guests = [new(101, "a", 8 * Gb, new HashSet<string> { "b" }), new(102, "a", 8 * Gb, new HashSet<string> { "b" })];
            var plan = QemuRefreshRules.Plan(nodes, guests, ["b", "c"], 20);
            Assert.Multiple(() =>
            {
                Assert.That(plan[0].To, Is.EqualTo("b"));
                Assert.That(plan[1].To, Is.Null);
                Assert.That(plan[1].Block, Is.EqualTo(QemuRefreshBlock.NoRoom));
                Assert.That(QemuRefreshRules.Plan(nodes, [new QemuRefreshGuest(103, "a", Gb, new HashSet<string>())], ["b"], 20)[0].Block,
                    Is.EqualTo(QemuRefreshBlock.NoTarget));
            });
        }

        void Plan_WhenAVmLeavesItsTarget_ShouldRetryTheVmWithoutRoomAfterIt()
        {
            // 101 can only go to b, full (76 + 8 > 80); 201 leaves b for c: 101 goes back to the end of the queue and leaves for b (script: rounds).
            QemuRefreshNode[] nodes = [new("a", true, 50 * Gb, 100 * Gb), new("b", true, 76 * Gb, 100 * Gb), new("c", true, 0, 100 * Gb)];
            QemuRefreshGuest[] guests = [new(101, "a", 8 * Gb, new HashSet<string> { "b" }), new(201, "b", 8 * Gb, new HashSet<string> { "c" })];
            var plan = QemuRefreshRules.Plan(nodes, guests, ["b", "c"], 20);
            Assert.That(plan.Select(m => (m.VmId, m.To)), Is.EqualTo(new[] { (201, (string?)"c"), (101, (string?)"b") }));
        }

        void LocalBlockers_WhenLocalDiskOrIso_ShouldNotBeLiveMigrated() =>
            Assert.Multiple(() =>
            {
                Assert.That(QemuRefreshRules.LocalBlockers([], null, null), Is.Empty);
                Assert.That(QemuRefreshRules.LocalBlockers(["hostpci0"], ["local-lvm"], ["local:iso/debian.iso"]),
                    Is.EqualTo(new[] { "hostpci0", "local-lvm", "local:iso/debian.iso" }));
            });

        void SmallCephDisks_WhenTpmCdromOrUnused_ShouldKeepThemOut()
        {
            GuestDisk Disk(string key, long size, bool cdrom = false, bool unused = false) =>
                new() { Key = key, Storage = "ceph-vm", Volume = $"vm-100-{key}", SizeBytes = size, IsCdrom = cdrom, IsUnused = unused };
            var rbd = new HashSet<string> { "ceph-vm" };
            var result = QemuRefreshRules.SmallCephDisks(
                [Disk("efidisk0", 1 << 20), Disk("scsi0", 4 * Gb), Disk("tpmstate0", 4 << 20), Disk("ide2", Gb, cdrom: true), Disk("unused0", 50 * Gb)], rbd, 10 * Gb);
            Assert.Multiple(() =>
            {
                Assert.That(result.Disks.Select(d => d.Key), Is.EqualTo(new[] { "efidisk0", "scsi0" }));
                Assert.That(result.NeedsRestart.Select(d => d.Key), Is.EqualTo(new[] { "tpmstate0" }));
                Assert.That(QemuRefreshRules.SmallCephDisks([Disk("scsi0", 40 * Gb)], rbd, 10 * Gb).Disks, Is.Empty);
                Assert.That(QemuRefreshRules.SmallCephDisks([Disk("scsi0", Gb)], rbd, 0).Disks, Is.Empty);
            });
        }

        void TemporaryStorages_WhenNotOnEveryNodeOrRbdOrFull_ShouldKeepThemOut()
        {
            StorageSummary S(string id, string node, string type = "nfs", long free = 100 * Gb, bool active = true) =>
                new() { DatacenterId = "dc", Storage = id, Node = node, Type = type, Shared = true, Active = active, Total = 200 * Gb, Used = 200 * Gb - free, Content = "images,iso" };
            StorageSummary[] storages =
            [
                S("nfs-big", "a"), S("nfs-big", "b"), S("nfs-small", "a", free: 50 * Gb), S("nfs-small", "b", free: 50 * Gb),
                S("nfs-one", "a"), S("ceph-vm", "a", "rbd"), S("ceph-vm", "b", "rbd"), S("nfs-off", "a"), S("nfs-off", "b", active: false),
                S("nfs-tiny", "a", free: Gb), S("nfs-tiny", "b", free: Gb)
            ];
            Assert.That(QemuRefreshRules.TemporaryStorages(storages, new HashSet<string> { "ceph-vm" }, ["a", "b"], 10 * Gb),
                Is.EqualTo(new[] { "nfs-big", "nfs-small" }));
        }

        void CephReady_WhenErrorOrInactivePg_ShouldWait() =>
            Assert.Multiple(() =>
            {
                Assert.That(QemuRefreshRules.CephReady("HEALTH_WARN", [new CephPgStateDto { State = "active+clean", Count = 10 }]), Is.True);
                Assert.That(QemuRefreshRules.CephReady("HEALTH_ERR", []), Is.False);
                Assert.That(QemuRefreshRules.CephReady("HEALTH_WARN", [new CephPgStateDto { State = "undersized+degraded+peered", Count = 1 }]), Is.False);
                Assert.That(QemuRefreshRules.CephReady(null, []), Is.False);
            });

        void CephReference_WhenTheLastCephJobWasCut_ShouldKeepItsReference()
        {
            var now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
            var first = now.AddHours(-3);
            JobDto Job(DateTimeOffset started, JobState state, string? origin, string dc = "dc", JobState step = JobState.Ok) => new()
            {
                Id = $"{started:HHmm}", Tool = ToolIds.QemuRefresh, Title = "t", DatacenterId = dc, DatacenterName = dc, RequestedBy = "a", StartedAt = started,
                State = state, Origin = origin, Steps = [new JobStepDto { Label = "s", State = step }]
            };
            var origin = QemuRefreshRules.CephOrigin("/tools?dc=dc&tool=qemu-refresh", first);
            var day = TimeSpan.FromHours(24);
            Assert.Multiple(() =>
            {
                Assert.That(QemuRefreshRules.CephSince(origin), Is.EqualTo(first));
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-1), JobState.Interrupted, origin, step: JobState.Running)], "dc", now, day),
                    Is.EqualTo(first), "coupé par un redémarrage : repère hérité");
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-1), JobState.Warning, origin, step: JobState.Error)], "dc", now, day),
                    Is.EqualTo(first), "étape en échec");
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-1), JobState.Ok, origin)], "dc", now, day), Is.Null, "tout mené");
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-1), JobState.Error, "/tools?dc=dc&tool=qemu-refresh", step: JobState.Error)],
                    "dc", now, day), Is.Null, "mode QEMU périmé");
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-1), JobState.Cancelled, origin, "dc2")], "dc", now, day), Is.Null);
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-30), JobState.Cancelled, origin)], "dc", now, day), Is.Null, "trop ancien");
                Assert.That(QemuRefreshRules.CephReference([Job(now.AddHours(-2), JobState.Cancelled, origin), Job(now.AddHours(-1), JobState.Ok, origin)],
                    "dc", now, day), Is.Null, "le dernier a tout mené");
                Assert.That(QemuRefreshRules.CephSince("/tools?dc=dc&tool=qemu-refresh&ceph=x"), Is.Null);
            });
        }
    }

    [Test]
    public void CephOrigin_WhenTheReferenceFallsInsideASecond_ShouldNeverGiveAnEarlierReference()
    {
        // Marker kept to the second: rounded up, otherwise a VM restarted within the same second, just before the launch, would pass as done.
        var launched = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000_800);
        var relaunchedBefore = launched.AddMilliseconds(-300);

        var since = QemuRefreshRules.CephSince(QemuRefreshRules.CephOrigin("/tools?dc=dc&tool=qemu-refresh", launched))!.Value;

        Assert.Multiple(() =>
        {
            Assert.That(since, Is.GreaterThanOrEqualTo(launched));
            Assert.That(since - launched, Is.LessThan(TimeSpan.FromSeconds(1)));
            // Uptime read 2.9 s after this restart (2 s returned by Proxmox): never "already restarted".
            Assert.That(QemuRefreshRules.DoneSince(2, relaunchedBefore.AddSeconds(2.9), since), Is.False);
        });
    }
}
