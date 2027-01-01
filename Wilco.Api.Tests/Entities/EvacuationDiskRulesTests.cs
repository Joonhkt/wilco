using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Local disks of an evacuation (EvacuationDiskRules): those noted before leaving, those copied elsewhere, and their return (sent back,
///     already back, left for lack of storage or room).
/// </summary>
[TestFixture]
public sealed class EvacuationDiskRulesTests
{
    private const long Gb = 1024L * 1024 * 1024;
    private const string Node = "pve1";

    private static StorageSummary Storage(string name, long freeGb, bool shared, string node = Node, bool active = true, string content = "images,rootdir") =>
        new()
        {
            DatacenterId = "dc", Storage = name, Node = node, Shared = shared, Active = active, Content = content, Total = 1000 * Gb,
            Used = (1000 - freeGb) * Gb
        };

    private static GuestDisk Disk(string key, string storage, long sizeGb = 32, bool movable = true) =>
        new() { Key = key, Storage = storage, SizeBytes = sizeGb * Gb, Movable = movable };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Plan_WhenTheOriginIsMissingInactiveOrWithoutImages_ShouldLeaveTheDiskSayingWhy", Plan_WhenTheOriginIsMissingInactiveOrWithoutImages_ShouldLeaveTheDiskSayingWhy),
            ("Plan_WhenTheOriginHasNotEnoughRoom_ShouldLeaveTheDiskWithTheFreeSpace", Plan_WhenTheOriginHasNotEnoughRoom_ShouldLeaveTheDiskWithTheFreeSpace),
            ("Local_WhenDisksAreOnSharedAndLocalStorages_ShouldKeepOnlyTheMovableLocalOnes", Local_WhenDisksAreOnSharedAndLocalStorages_ShouldKeepOnlyTheMovableLocalOnes),
            ("Moved_WhenOnlyOneDiskChangedStorage_ShouldKeepThatOne", Moved_WhenOnlyOneDiskChangedStorage_ShouldKeepThatOne),
            ("Plan_WhenTheOriginIsOnTheNodeWithRoom_ShouldMoveItBack", Plan_WhenTheOriginIsOnTheNodeWithRoom_ShouldMoveItBack),
            ("Plan_WhenTheDiskIsAlreadyOnItsOrigin_ShouldSayItIsBack", Plan_WhenTheDiskIsAlreadyOnItsOrigin_ShouldSayItIsBack),
            ("Plan_WhenTheDiskNoLongerExists_ShouldReturnNull", Plan_WhenTheDiskNoLongerExists_ShouldReturnNull),
            ("Same_WhenTheVmIdWasReusedByAnotherVm_ShouldNeverTakeItForTheEvacuatedOne", Same_WhenTheVmIdWasReusedByAnotherVm_ShouldNeverTakeItForTheEvacuatedOne),
            ("IsDestroyTask_WhenAVmOrContainerWasDeleted_ShouldBeTrueOnlyOnSuccess", IsDestroyTask_WhenAVmOrContainerWasDeleted_ShouldBeTrueOnlyOnSuccess),
            ("ReturnRoom_WhenTwoVmsShareTheTargetLocalStorage_ShouldRefuseTheOneThatNoLongerFits", ReturnRoom_WhenTwoVmsShareTheTargetLocalStorage_ShouldRefuseTheOneThatNoLongerFits));

        void Same_WhenTheVmIdWasReusedByAnotherVm_ShouldNeverTakeItForTheEvacuatedOne()
        {
            // 141055 evacuated, deleted, number given again to "vm-test-6".
            var evacuatedAt = new DateTimeOffset(2026, 11, 6, 11, 50, 0, TimeSpan.Zero);
            var born = evacuatedAt.AddDays(-3);
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationIdentityRules.Same("vm-test-7", born, evacuatedAt, "vm-test-7", born), Is.True, "même VM");
                Assert.That(EvacuationIdentityRules.Same("vm-test-7", born, evacuatedAt, "renommée", born), Is.True, "renommée : même création");
                Assert.That(EvacuationIdentityRules.Same("web", born, evacuatedAt, "web", evacuatedAt.AddMinutes(20)), Is.False, "même nom, autre création");
                Assert.That(EvacuationIdentityRules.Same("vm-test-7", born, evacuatedAt, "vm-test-6", null), Is.False, "création illisible : le nom décide");
                Assert.That(EvacuationIdentityRules.Same("ct1", null, evacuatedAt, "ct1", null), Is.True, "conteneur sans création, même nom");
                Assert.That(EvacuationIdentityRules.Same(null, null, evacuatedAt, "vm-test-6", evacuatedAt.AddMinutes(20)), Is.False,
                    "note ancienne : VM née après l'évacuation");
                Assert.That(EvacuationIdentityRules.Same(null, null, evacuatedAt, "vm-test-7", born), Is.True, "note ancienne, VM d'avant");
            });
        }

        void IsDestroyTask_WhenAVmOrContainerWasDeleted_ShouldBeTrueOnlyOnSuccess()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EvacuationIdentityRules.IsDestroyTask("qmdestroy", "OK"), Is.True);
                Assert.That(EvacuationIdentityRules.IsDestroyTask("vzdestroy", "WARNINGS: 1"), Is.True);
                Assert.That(EvacuationIdentityRules.IsDestroyTask("qmdestroy", "VM 141057 is running - destroy failed"), Is.False);
                Assert.That(EvacuationIdentityRules.IsDestroyTask("qmdestroy", null), Is.False, "en cours");
                Assert.That(EvacuationIdentityRules.IsDestroyTask("qmigrate", "OK"), Is.False);
            });
        }

        void ReturnRoom_WhenTwoVmsShareTheTargetLocalStorage_ShouldRefuseTheOneThatNoLongerFits()
        {
            // local-lvm of pve1 has 12 GB free; the 1st VM (8 GB) passes, the 2nd (10 GB) no longer has room. Shared storage: nothing to check.
            IReadOnlyList<StorageSummary> storages = [Storage("local-lvm", 12, false), Storage("ceph", 1, true)];
            var moved = EvacuationDiskRules.LocalBytes([Disk("scsi0", "local-lvm", 8, movable: true), Disk("scsi1", "ceph", 50)], "pve3",
                [Storage("local-lvm", 100, false, node: "pve3"), Storage("ceph", 1, true, node: "pve3")]);
            var room = EvacuationDiskRules.ReturnRoom(
                [(1, moved), (2, new Dictionary<string, long> { ["local-lvm"] = 10 * Gb }), (3, new Dictionary<string, long> { ["ceph"] = 500 * Gb })], Node, storages);

            Assert.Multiple(() =>
            {
                Assert.That(moved, Is.EqualTo(new Dictionary<string, long> { ["local-lvm"] = 8 * Gb }), "seuls les disques locaux");
                Assert.That(room.Keys, Is.EqualTo(new[] { 2 }));
                Assert.That(room[2], Is.EqualTo(new ReturnRoomShortfall("local-lvm", 4 * Gb, 10 * Gb)));
            });
        }

        void Plan_WhenTheOriginIsMissingInactiveOrWithoutImages_ShouldLeaveTheDiskSayingWhy()
        {
            EvacuatedDisk disk = new("scsi1", "local-lvm");
            GuestDisk[] current = [Disk("scsi1", "nfs-lab")];

            var missing = EvacuationDiskRules.Plan(disk, current, Node, [Storage("local-lvm", 100, false, node: "pve2")]);
            var inactive = EvacuationDiskRules.Plan(disk, current, Node, [Storage("local-lvm", 100, false, active: false)]);
            var noImages = EvacuationDiskRules.Plan(disk, current, Node, [Storage("local-lvm", 100, false, content: "backup")]);

            Assert.Multiple(() =>
            {
                foreach (var plan in new[] { missing, inactive, noImages })
                {
                    Assert.That(plan!.Verdict, Is.EqualTo(EvacuatedDiskVerdict.Leave));
                    Assert.That(plan.From, Is.EqualTo("nfs-lab"));
                    Assert.That(plan.Reason, Does.Contain("local-lvm").And.Contain(Node));
                }
            });
        }

        void Plan_WhenTheOriginHasNotEnoughRoom_ShouldLeaveTheDiskWithTheFreeSpace()
        {
            var plan = EvacuationDiskRules.Plan(new("scsi1", "local-lvm"), [Disk("scsi1", "nfs-lab", sizeGb: 64)], Node, [Storage("local-lvm", 10, false)]);

            Assert.Multiple(() =>
            {
                Assert.That(plan!.Verdict, Is.EqualTo(EvacuatedDiskVerdict.Leave));
                Assert.That(plan.Reason, Does.Contain("local-lvm").And.Contain(DisplayFormat.Bytes(10 * Gb)).And.Contain(DisplayFormat.Bytes(64 * Gb)));
            });
        }

        void Local_WhenDisksAreOnSharedAndLocalStorages_ShouldKeepOnlyTheMovableLocalOnes()
        {
            IReadOnlyList<StorageSummary> storages = [Storage("local-lvm", 500, false), Storage("nfs-lab", 900, true), Storage("local", 50, false)];
            GuestDisk[] disks = [Disk("scsi0", "nfs-lab"), Disk("scsi1", "local-lvm"), new() { Key = "ide2", Storage = "local", IsCdrom = true }];

            var local = EvacuationDiskRules.Local(disks, Node, storages);

            Assert.That(local, Is.EqualTo(new[] { new EvacuatedDisk("scsi1", "local-lvm") }));
        }

        void Moved_WhenOnlyOneDiskChangedStorage_ShouldKeepThatOne()
        {
            EvacuatedDisk[] before = [new("scsi0", "local-zfs"), new("scsi1", "local-lvm")];

            var moved = EvacuationDiskRules.Moved(before, [Disk("scsi0", "local-zfs"), Disk("scsi1", "nfs-lab")]);

            Assert.That(moved, Is.EqualTo(new[] { new EvacuatedDisk("scsi1", "local-lvm") }));
        }

        void Plan_WhenTheOriginIsOnTheNodeWithRoom_ShouldMoveItBack()
        {
            var plan = EvacuationDiskRules.Plan(new("scsi1", "local-lvm"), [Disk("scsi1", "nfs-lab")], Node,
                [Storage("local-lvm", 100, false), Storage("nfs-lab", 900, true)]);

            Assert.That(plan, Is.EqualTo(new EvacuatedDiskPlan("scsi1", "nfs-lab", "local-lvm", EvacuatedDiskVerdict.Move)));
        }

        void Plan_WhenTheDiskIsAlreadyOnItsOrigin_ShouldSayItIsBack()
        {
            var plan = EvacuationDiskRules.Plan(new("scsi1", "local-lvm"), [Disk("scsi1", "local-lvm")], Node, [Storage("local-lvm", 100, false)]);

            Assert.That(plan!.Verdict, Is.EqualTo(EvacuatedDiskVerdict.Back));
        }

        void Plan_WhenTheDiskNoLongerExists_ShouldReturnNull()
        {
            Assert.That(EvacuationDiskRules.Plan(new("scsi1", "local-lvm"), [Disk("scsi0", "nfs-lab")], Node, [Storage("local-lvm", 100, false)]), Is.Null);
        }
    }

    [Test]
    public void ProvedOther_WhenOnlyTheNameChanged_ShouldNeverCountAsProof()
    {
        var evacuated = new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);
        var born = evacuated.AddDays(-30);

        Assert.Multiple(() =>
        {
            Assert.That(EvacuationIdentityRules.ProvedOther(null, evacuated, null), Is.False, "conteneur renommé : aucune date, aucune preuve");
            Assert.That(EvacuationIdentityRules.ProvedOther(born, evacuated, null), Is.False, "configuration illisible à l'instant");
            Assert.That(EvacuationIdentityRules.ProvedOther(born, evacuated, born), Is.False);
            Assert.That(EvacuationIdentityRules.ProvedOther(born, evacuated, evacuated.AddHours(2)), Is.True, "autre VM créée depuis");
            Assert.That(EvacuationIdentityRules.ProvedOther(null, evacuated, evacuated.AddHours(2)), Is.True, "née après l'évacuation");
        });
    }

    [Test]
    public void Copied_WhenTheLogOfAFinishedMigrationNamesTheVolumes_ShouldGiveBackTheOriginOfTheDisksStillThere()
    {
        string[] log =
        [
            "2026-12-01 10:00:00 starting migration of VM 101 to node 'pve2' (10.0.0.2)",
            "2026-12-01 10:00:09 volume 'local-lvm:vm-101-disk-0' is 'ceph-vm:vm-101-disk-0' on the target",
            "2026-12-01 10:00:19 volume 'local-lvm:vm-101-disk-1' is 'ceph-vm:vm-101-disk-1' on the target",
            "2026-12-01 10:00:29 volume 'local-zfs:vm-101-disk-2' is 'local-zfs:vm-101-disk-2' on the target"
        ];
        GuestDisk[] now =
        [
            new() { Key = "scsi0", Storage = "ceph-vm", Volume = "vm-101-disk-0" }, new() { Key = "scsi1", Storage = "nfs", Volume = "vm-101-disk-1" },
            new() { Key = "scsi2", Storage = "local-zfs", Volume = "vm-101-disk-2" }, new() { Key = "scsi3", Storage = "ceph-vm", Volume = "vm-101-disk-9" }
        ];

        // scsi1: moved again since; scsi2: same storage on the other node; scsi3: not in the log.
        Assert.That(EvacuationDiskRules.Copied(log, now), Is.EqualTo(new[] { new EvacuatedDisk("scsi0", "local-lvm") }));
    }
}
