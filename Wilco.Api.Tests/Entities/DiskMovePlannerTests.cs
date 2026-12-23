using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Move of several disks (DiskMovePlanner): refusals (disk, storage, room, running container) and job steps (stop, moves, restart).</summary>
[TestFixture]
public sealed class DiskMovePlannerTests
{
    private const long Gb = 1024L * 1024 * 1024;

    private static readonly IReadOnlyList<GuestDisk> _Disks =
    [
        new() { Key = "scsi0", Storage = "ceph-vm", SizeBytes = 120 * Gb, Movable = true },
        new() { Key = "scsi1", Storage = "zfs_local", SizeBytes = 120 * Gb, Movable = true },
        new() { Key = "ide2", Storage = "local", IsCdrom = true }
    ];

    private static readonly IReadOnlyList<StorageSummary> _Storages =
    [
        Storage("ceph-ssd", 2800, true), Storage("ceph-vm", 2100, true), Storage("zfs_local", 240, false), Storage("local-lvm", 110, false)
    ];

    private static StorageSummary Storage(string name, long freeGb, bool shared) => new()
    {
        DatacenterId = "dc", Storage = name, Node = "pve-node-11", Shared = shared, Active = true, Total = 4000 * Gb, Used = (4000 - freeGb) * Gb
    };

    private static MoveDisksRequest Request(string target, params string[] disks) =>
        new() { Moves = [.. disks.Select(d => new DiskMoveItem { Disk = d, TargetStorage = target })] };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Refusal_WhenNothingIsChosenOrADiskIsTwiceOrNotMovable_ShouldRefuse", Refusal_WhenNothingIsChosenOrADiskIsTwiceOrNotMovable_ShouldRefuse),
            ("Refusal_WhenARunningContainerMayNotBeStopped_ShouldAskForTheBox", Refusal_WhenARunningContainerMayNotBeStopped_ShouldAskForTheBox),
            ("Steps_WhenARunningContainerIsStopped_ShouldStopMoveEachDiskThenRestart", Steps_WhenARunningContainerIsStopped_ShouldStopMoveEachDiskThenRestart),
            ("Steps_WhenTheVmMovesHot_ShouldOnlyMoveTheDisksInOrder", Steps_WhenTheVmMovesHot_ShouldOnlyMoveTheDisksInOrder),
            ("Refusal_WhenTheStorageIsTooSmall_ShouldSaySoWithTheFreeSpace", Refusal_WhenTheStorageIsTooSmall_ShouldSaySoWithTheFreeSpace),
            ("Refusal_WhenBothDisksGoToAStorageWithRoom_ShouldAllowIt", Refusal_WhenBothDisksGoToAStorageWithRoom_ShouldAllowIt),
            ("Refusal_WhenADiskIsAlreadyThere_ShouldRefuse", Refusal_WhenADiskIsAlreadyThere_ShouldRefuse),
            ("Incoming_WhenOneDiskIsAlreadyOnTheTarget_ShouldCountOnlyTheOthers", Incoming_WhenOneDiskIsAlreadyOnTheTarget_ShouldCountOnlyTheOthers));

        void Refusal_WhenNothingIsChosenOrADiskIsTwiceOrNotMovable_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, false, "vm", _Disks, _Storages, new MoveDisksRequest()), Does.Contain("Aucun disque"));
                Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, false, "vm", _Disks, _Storages, Request("ceph-ssd", "scsi1", "scsi1")), Does.Contain("deux fois"));
                Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, false, "vm", _Disks, _Storages, Request("ceph-ssd", "ide2")), Does.Contain("ne peut pas être déplacé"));
                Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, false, "vm", _Disks, _Storages, Request("nfs-old", "scsi1")), Does.Contain("n'accepte pas"));
            });
        }

        void Refusal_WhenARunningContainerMayNotBeStopped_ShouldAskForTheBox()
        {
            var request = Request("ceph-ssd", "scsi0");
            Assert.Multiple(() =>
            {
                Assert.That(DiskMovePlanner.Refusal(GuestType.Lxc, true, "ct-proxy-01", _Disks, _Storages, request), Does.Contain("L'arrêter, déplacer, puis le redémarrer"));
                Assert.That(DiskMovePlanner.Refusal(GuestType.Lxc, true, "ct-proxy-01", _Disks, _Storages, request with { StopAndRestart = true }), Is.Null);
                Assert.That(DiskMovePlanner.Refusal(GuestType.Lxc, false, "ct-proxy-01", _Disks, _Storages, request), Is.Null, "conteneur arrêté");
            });
        }

        void Steps_WhenARunningContainerIsStopped_ShouldStopMoveEachDiskThenRestart()
        {
            var steps = DiskMovePlanner.Steps(GuestType.Lxc, true, Request("ceph-ssd", "rootfs", "mp0") with { StopAndRestart = true });
            Assert.That(steps.Select(s => $"{s.Kind}:{s.Disk}"), Is.EqualTo(new[] { "Stop:", "Move:rootfs", "Move:mp0", "Start:" }));
        }

        void Steps_WhenTheVmMovesHot_ShouldOnlyMoveTheDisksInOrder()
        {
            var steps = DiskMovePlanner.Steps(GuestType.Qemu, true, Request("ceph-ssd", "scsi1", "scsi0") with { StopAndRestart = true });
            Assert.That(steps.Select(s => $"{s.Kind}:{s.Disk}→{s.TargetStorage}"), Is.EqualTo(new[] { "Move:scsi1→ceph-ssd", "Move:scsi0→ceph-ssd" }));
        }

        void Refusal_WhenTheStorageIsTooSmall_ShouldSaySoWithTheFreeSpace() =>
            Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, true, "vm", _Disks, _Storages, Request("local-lvm", "scsi0", "scsi1")),
                Does.Contain("local-lvm").And.Contain("110").And.Contain("240"));

        void Refusal_WhenBothDisksGoToAStorageWithRoom_ShouldAllowIt() =>
            Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, true, "vm-test-1", _Disks, _Storages, Request("ceph-ssd", "scsi0", "scsi1")), Is.Null);

        void Refusal_WhenADiskIsAlreadyThere_ShouldRefuse() =>
            Assert.That(DiskMovePlanner.Refusal(GuestType.Qemu, false, "vm", _Disks, _Storages, Request("ceph-vm", "scsi0")), Does.Contain("déjà sur"));

        void Incoming_WhenOneDiskIsAlreadyOnTheTarget_ShouldCountOnlyTheOthers() =>
            Assert.That(DiskMovePlanner.Incoming("ceph-vm", _Disks, Request("ceph-vm", "scsi0", "scsi1").Moves), Is.EqualTo(120 * Gb));
    }
}
