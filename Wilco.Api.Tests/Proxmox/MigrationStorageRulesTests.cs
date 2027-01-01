using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class MigrationStorageRulesTests
{
    private const long Gib = 1L << 30;

    private static readonly StorageSummary[] _Storages =
    [
        Storage("local-zfs", "pve1", "images,rootdir", 100, 40),
        Storage("ceph-vm", "pve1", "images", 1000, 900, shared: true),
        Storage("ceph-vm", "pve2", "images", 1000, 900, shared: true),
        Storage("local-lvm", "pve2", "images,rootdir", 500, 100),
        Storage("local", "pve2", "iso,vztmpl,backup", 2000, 0),
        Storage("old-lvm", "pve2", "images", 5000, 0, active: false),
        Storage("local-zfs", "pve3", "images,rootdir", 300, 50)
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Snapshots_WhenLocalDisksAreReferencedInSnapshots_ShouldListThemOnceSkippingCdromAndRamState", Snapshots_WhenLocalDisksAreReferencedInSnapshots_ShouldListThemOnceSkippingCdromAndRamState),
            ("SnapshotsStuck_WhenNoDiskIsInASnapshotOrItIsTheRamState_ShouldNotBeStuck", SnapshotsStuck_WhenNoDiskIsInASnapshotOrItIsTheRamState_ShouldNotBeStuck),
            ("CoversSnapshots_WhenSomeAreBlocking_ShouldNeedEachAccepted", CoversSnapshots_WhenSomeAreBlocking_ShouldNeedEachAccepted),
            ("DefaultTarget_WhenStoppedZfsAndNodeHasNoZfs_ShouldBeNullAndNodeCannotReceive", DefaultTarget_WhenStoppedZfsAndNodeHasNoZfs_ShouldBeNullAndNodeCannotReceive),
            ("CanReceive_WhenNodeHasNoStorageForDisks_ShouldBeFalse", CanReceive_WhenNodeHasNoStorageForDisks_ShouldBeFalse),
            ("DefaultTarget_WhenStoppedZfsAndNodeHasAnotherZfs_ShouldPickThatZfs", DefaultTarget_WhenStoppedZfsAndNodeHasAnotherZfs_ShouldPickThatZfs),
            ("TargetStorageValue_WhenASourceIsMissingFromTheMap_ShouldUseTheChoiceMadeForTheNode", TargetStorageValue_WhenASourceIsMissingFromTheMap_ShouldUseTheChoiceMadeForTheNode),
            ("LocalStorageIds_WhenDisksIncludeUnusedAndCdrom_ShouldKeepOnlyCopiedDisks", LocalStorageIds_WhenDisksIncludeUnusedAndCdrom_ShouldKeepOnlyCopiedDisks),
            ("DefaultTarget_WhenStoppedWithTwoSourceTypes_ShouldSendOneTargetPerStorage", DefaultTarget_WhenStoppedWithTwoSourceTypes_ShouldSendOneTargetPerStorage),
            ("SnapshotsBlock_WhenATemplateHasNoSnapshots_ShouldNeverBlockItsOfflineMigration", SnapshotsBlock_WhenATemplateHasNoSnapshots_ShouldNeverBlockItsOfflineMigration),
            ("SnapshotsBlock_WhenTheStorageCannotMoveItsSnapshots_ShouldBlockAStoppedVmToo", SnapshotsBlock_WhenTheStorageCannotMoveItsSnapshots_ShouldBlockAStoppedVmToo),
            ("DefaultTarget_WhenRunningWithoutSharedStorage_ShouldPreferLocalOfTheSourceType", DefaultTarget_WhenRunningWithoutSharedStorage_ShouldPreferLocalOfTheSourceType),
            ("SnapshotsStuck_WhenLvmThin_ShouldBeStuck", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("lvmthin", "local-lvm:vm-9190-disk-0", true)),
            ("SnapshotsStuck_WhenLvm_ShouldBeStuck", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("lvm", "local-lvm:vm-9190-disk-0", true)),
            ("SnapshotsStuck_WhenDirectoryRaw_ShouldBeStuck", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("dir", "local-lvm:9190/vm-9190-disk-0.raw", true)),
            ("SnapshotsStuck_WhenDirectoryQcow2_ShouldLeaveItToProxmox", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("dir", "local-lvm:9190/vm-9190-disk-0.qcow2", false)),
            ("SnapshotsStuck_WhenZfs_ShouldNotBeStuck", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("zfspool", "local-lvm:vm-9190-disk-0", false)),
            ("SnapshotsStuck_WhenBtrfs_ShouldNotBeStuck", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("btrfs", "local-lvm:9190/vm-9190-disk-0.raw", false)),
            ("SnapshotsStuck_WhenTheTypeIsUnknown_ShouldLeaveItToProxmox", () => SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk("", "local-lvm:vm-9190-disk-0", false)),
            ("SharedMovesRefusal_WhenTargetLacksRoomForSharedAndCopiedLocalDisks_ShouldRefuse", SharedMovesRefusal_WhenTargetLacksRoomForSharedAndCopiedLocalDisks_ShouldRefuse),
            ("DefaultTarget_WhenRunningWithoutCeph_ShouldPreferSharedNfsOverLocalOfAnotherType", DefaultTarget_WhenRunningWithoutCeph_ShouldPreferSharedNfsOverLocalOfAnotherType),
            ("Choices_WhenNodeHasSharedAndLocalStorages_ShouldKeepTheirFreeSpaceAndSharing", Choices_WhenNodeHasSharedAndLocalStorages_ShouldKeepTheirFreeSpaceAndSharing),
            ("SharedMovesRefusal_WhenSharedDiskGoesToALocalStorageOfTheTarget_ShouldAccept", SharedMovesRefusal_WhenSharedDiskGoesToALocalStorageOfTheTarget_ShouldAccept),
            ("""SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy ("scsi1", "ceph-vm", "local")""", () => SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy("scsi1", "ceph-vm", "local")),
            ("""SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy ("ide2", "local-zfs", "ne peut pas")""", () => SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy("ide2", "local-zfs", "ne peut pas")),
            ("""SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy ("scsi0", "ceph-vm", "déjà")""", () => SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy("scsi0", "ceph-vm", "déjà")),
            ("""SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy ("scsi0", "zfs-fast", "pve3")""", () => SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy("scsi0", "zfs-fast", "pve3")),
            ("""SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy ("scsi9", "local-zfs", "introuvable")""", () => SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy("scsi9", "local-zfs", "introuvable")),
            ("TargetStorageValue_WhenEveryLocalStorageGoesToTheSameOne_ShouldSendOneId", TargetStorageValue_WhenEveryLocalStorageGoesToTheSameOne_ShouldSendOneId),
            ("TargetStorageValue_WhenEachLocalStorageHasItsOwnTarget_ShouldSendTheProxmoxMap", TargetStorageValue_WhenEachLocalStorageHasItsOwnTarget_ShouldSendTheProxmoxMap),
            ("Targets_WhenNodeHasSharedAndLocalStorages_ShouldListActiveOnesWithImagesMostFreeFirst", Targets_WhenNodeHasSharedAndLocalStorages_ShouldListActiveOnesWithImagesMostFreeFirst),
            ("DefaultTarget_WhenSourceStorageIsMissingOnTheNode_ShouldPreferTheSharedStorage", DefaultTarget_WhenSourceStorageIsMissingOnTheNode_ShouldPreferTheSharedStorage),
            ("DefaultTarget_WhenSourceStorageExistsOnTheNode_ShouldKeepTheSameStorage", DefaultTarget_WhenSourceStorageExistsOnTheNode_ShouldKeepTheSameStorage),
            ("SharedMovesRefusal_WhenNothingToMove_ShouldRefuse", SharedMovesRefusal_WhenNothingToMove_ShouldRefuse),
            ("SharedMovesRefusal_WhenTheVmRuns_ShouldRefuseItsTpmState", SharedMovesRefusal_WhenTheVmRuns_ShouldRefuseItsTpmState),
            ("DefaultTarget_WhenRunningZfsAndNodeHasFreerNfsAndCeph_ShouldPickCeph", DefaultTarget_WhenRunningZfsAndNodeHasFreerNfsAndCeph_ShouldPickCeph),
            ("DefaultTarget_WhenSameNameExistsOnTheNode_ShouldBeNull", DefaultTarget_WhenSameNameExistsOnTheNode_ShouldBeNull),
            ("Snapshots_WhenNoDiskIsReferencedInASnapshot_ShouldBeEmpty", Snapshots_WhenNoDiskIsReferencedInASnapshot_ShouldBeEmpty),
            ("SnapshotsBlock_WhenALocalDiskHasASnapshot_ShouldOnlyBlockTheRunningVm (true, true)", () => SnapshotsBlock_WhenALocalDiskHasASnapshot_ShouldOnlyBlockTheRunningVm(true, true)),
            ("SnapshotsBlock_WhenALocalDiskHasASnapshot_ShouldOnlyBlockTheRunningVm (false, false)", () => SnapshotsBlock_WhenALocalDiskHasASnapshot_ShouldOnlyBlockTheRunningVm(false, false)),
            ("SnapshotsBlock_WhenNoSnapshot_ShouldNotBlock", SnapshotsBlock_WhenNoSnapshot_ShouldNotBlock));

        void Snapshots_WhenLocalDisksAreReferencedInSnapshots_ShouldListThemOnceSkippingCdromAndRamState()
        {
            // Answer of GET …/migrate (local_disks), as Proxmox gives it.
            var disks = JsonSerializer.Deserialize<List<PveLocalDisk>>("""
                [
                  { "volid": "local-zfs:vm-100-disk-0", "drivename": "scsi0", "referenced_in_snapshot": { "avant-maj": 1, "base": 1 } },
                  { "volid": "local-zfs:vm-100-disk-1", "drivename": "scsi1", "referenced_in_snapshot": { "avant-maj": 1 } },
                  { "volid": "local-zfs:vm-100-state-ram", "is_vmstate": 1, "referenced_in_snapshot": { "ram": 1 } },
                  { "volid": "local:iso/debian.iso", "cdrom": 1, "referenced_in_snapshot": { "iso": 1 } }
                ]
                """, PveJson.Options);

            Assert.That(MigrationStorageRules.Snapshots(disks), Is.EqualTo(new[] { "avant-maj", "base" }));
        }

        void SnapshotsStuck_WhenNoDiskIsInASnapshotOrItIsTheRamState_ShouldNotBeStuck()
        {
            var storages = new[] { Storage("local-lvm", "pve1", "images", 100, 10) with { Type = "lvmthin" } };
            PveLocalDisk[] disks =
            [
                new() { VolId = "local-lvm:vm-9190-disk-0" },
                new() { VolId = "local-lvm:vm-9190-state-s1", IsVmState = 1, ReferencedInSnapshot = InSnapshot("s1") }
            ];

            Assert.That(MigrationStorageRules.SnapshotsStuck(disks, "pve1", storages), Is.False);
        }

        void CoversSnapshots_WhenSomeAreBlocking_ShouldNeedEachAccepted() =>
            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.CoversSnapshots(["avant-maj", "test"], ["test", "avant-maj"]), Is.True);
                Assert.That(MigrationStorageRules.CoversSnapshots(["avant-maj", "test"], ["avant-maj"]), Is.False, "un snapshot oublié");
                Assert.That(MigrationStorageRules.CoversSnapshots([], ["avant-maj"]), Is.False, "rien ne bloque");
                Assert.That(MigrationStorageRules.CoversSnapshots(["avant-maj"], []), Is.False);
            });

        void DefaultTarget_WhenStoppedZfsAndNodeHasNoZfs_ShouldBeNullAndNodeCannotReceive()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], _ZfsToNfs, "images", running: false), Is.Null);
                Assert.That(MigrationStorageRules.CanReceive("dst", ["zfs_local"], _ZfsToNfs, "images", running: false), Is.False);
                Assert.That(MigrationStorageRules.Targets("dst", _ZfsToNfs, "images", ["zfspool"]), Is.Empty);
            });
        }

        void CanReceive_WhenNodeHasNoStorageForDisks_ShouldBeFalse()
        {
            StorageSummary[] storages = [Storage("local-zfs", "pve1", "images", 100, 0), Storage("local", "pve4", "iso,backup", 100, 0)];

            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.CanReceive("pve4", ["local-zfs"], storages, "images"), Is.False);
                Assert.That(MigrationStorageRules.CanReceive("pve1", ["local-zfs"], storages, "images"), Is.True);
            });
        }

        void DefaultTarget_WhenStoppedZfsAndNodeHasAnotherZfs_ShouldPickThatZfs()
        {
            StorageSummary[] storages = [.. _ZfsToNfs, Storage("zfs_other", "dst", "images", 500, 100, type: "zfspool")];

            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], storages, "images", running: false), Is.EqualTo("zfs_other"));
                Assert.That(MigrationStorageRules.CanReceive("dst", ["zfs_local"], storages, "images", running: false), Is.True);
            });
        }

        void TargetStorageValue_WhenASourceIsMissingFromTheMap_ShouldUseTheChoiceMadeForTheNode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.TargetStorageValue(new Dictionary<string, string> { ["local-zfs"] = "ceph-vm" }, ["local-zfs", "zfs-2"], "local-lvm"),
                    Is.EqualTo("local-zfs:ceph-vm,zfs-2:local-lvm"));
                Assert.That(MigrationStorageRules.TargetStorageValue(null, ["local-zfs"], "local-lvm"), Is.EqualTo("local-lvm"), "sans carte : le choix d'office");
            });
        }

        void LocalStorageIds_WhenDisksIncludeUnusedAndCdrom_ShouldKeepOnlyCopiedDisks()
        {
            PveLocalDisk[] disks =
            [
                new() { VolId = "local-zfs:vm-100-disk-0" }, new() { VolId = "local-zfs:vm-100-disk-1" },
                new() { VolId = "local:iso/debian.iso", Cdrom = 1 }, new() { VolId = "spare:vm-100-disk-2", IsUnused = 1 }
            ];

            Assert.That(MigrationStorageRules.LocalStorageIds(disks), Is.EqualTo(new[] { "local-zfs" }));
        }

        void DefaultTarget_WhenStoppedWithTwoSourceTypes_ShouldSendOneTargetPerStorage()
        {
            StorageSummary[] storages =
            [
                Storage("zfs-a", "src", "images", 100, 0, type: "zfspool"), Storage("lvm-a", "src", "images", 100, 0, type: "lvmthin"),
                Storage("zfs-b", "dst", "images", 100, 0, type: "zfspool"), Storage("lvm-b", "dst", "images", 100, 0, type: "lvmthin")
            ];

            Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs-a", "lvm-a"], storages, "images", running: false), Is.EqualTo("zfs-a:zfs-b,lvm-a:lvm-b"));
        }

        void SnapshotsBlock_WhenTheStorageCannotMoveItsSnapshots_ShouldBlockAStoppedVmToo() =>
            Assert.Multiple(() =>
            {
                Assert.That(MigrationStorageRules.SnapshotsBlock(["s1"], running: false, stuck: true), Is.True);
                Assert.That(MigrationStorageRules.SnapshotsBlock([], running: false, stuck: true), Is.False, "rien à supprimer");
            });

        void DefaultTarget_WhenRunningWithoutSharedStorage_ShouldPreferLocalOfTheSourceType()
        {
            StorageSummary[] storages = [.. _ZfsToNfs.Where(s => !s.Shared), Storage("big-dir", "dst", "images", 9000, 0, type: "dir"),
                Storage("zfs-b", "dst", "images", 100, 0, type: "zfspool")];

            Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], storages, "images"), Is.EqualTo("zfs-b"));
        }

        // Proxmox 9.2: stopped VM with a snapshot on local-lvm, "qm migrate --with-local-disks", to local-lvm as to ceph-test2:
        // "can't migrate local disk 'local-lvm:vm-9190-disk-0': non-migratable snapshot exists". ZFS, btrfs and qcow2 pass (QemuMigrate.pm).
        void SnapshotsStuck_ShouldFollowTheStorageTypeOfTheLocalDisk(string type, string volId, bool stuck)
        {
            var storages = new[] { Storage("local-lvm", "pve1", "images", 100, 10) with { Type = type } };
            var disks = new[] { new PveLocalDisk { VolId = volId, ReferencedInSnapshot = InSnapshot("s1") } };

            Assert.That(MigrationStorageRules.SnapshotsStuck(disks, "pve1", storages), Is.EqualTo(stuck));
        }

        void SharedMovesRefusal_WhenTargetLacksRoomForSharedAndCopiedLocalDisks_ShouldRefuse() =>
            Assert.That(MigrationStorageRules.SharedMovesRefusal(_Disks, ["local-zfs"], "pve1", ["local-zfs", "ceph-vm"],
                [new DiskMoveItem { Disk = "scsi0", TargetStorage = "local-zfs" }], [Storage("local-zfs", "pve1", "images", 100, 30)],
                new Dictionary<string, string> { ["local-zfs"] = "local-zfs" }, true), Does.StartWith("Pas assez de place"));

        void DefaultTarget_WhenRunningWithoutCeph_ShouldPreferSharedNfsOverLocalOfAnotherType()
        {
            StorageSummary[] storages = [.. _ZfsToNfs.Where(s => s.Storage != "ceph-vm")];

            Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], storages, "images"), Is.EqualTo("nas-iso"));
        }

        void Choices_WhenNodeHasSharedAndLocalStorages_ShouldKeepTheirFreeSpaceAndSharing()
        {
            var choices = MigrationStorageRules.Choices("pve2", _Storages, "images");
            Assert.That(choices.Select(c => $"{c.Storage}:{c.Shared}"), Is.EqualTo(new[] { "local-lvm:False", "ceph-vm:True" }));
        }

        void SharedMovesRefusal_WhenSharedDiskGoesToALocalStorageOfTheTarget_ShouldAccept() =>
            Assert.That(MigrationStorageRules.SharedMovesRefusal(_Disks, ["local-zfs"], "pve3", ["local-zfs", "ceph-vm"],
                [new DiskMoveItem { Disk = "scsi0", TargetStorage = "local-zfs" }], _Storages, null, true), Is.Null);

        void SharedMovesRefusal_WhenMoveIsNotPossible_ShouldSayWhy(string disk, string storage, string expected) =>
            Assert.That(MigrationStorageRules.SharedMovesRefusal(_Disks, ["local-zfs"], "pve3", ["local-zfs", "ceph-vm"],
                [new DiskMoveItem { Disk = disk, TargetStorage = storage }], _Storages, null, true), Does.Contain(expected));

        void TargetStorageValue_WhenEveryLocalStorageGoesToTheSameOne_ShouldSendOneId() =>
            Assert.That(MigrationStorageRules.TargetStorageValue(new Dictionary<string, string> { ["local-zfs"] = "local-lvm", ["zfs-2"] = "local-lvm" },
                ["local-zfs", "zfs-2"], null), Is.EqualTo("local-lvm"));

        void TargetStorageValue_WhenEachLocalStorageHasItsOwnTarget_ShouldSendTheProxmoxMap() =>
            Assert.That(MigrationStorageRules.TargetStorageValue(new Dictionary<string, string> { ["local-zfs"] = "local-lvm", ["zfs-2"] = "ceph-vm" },
                ["local-zfs", "zfs-2"], null), Is.EqualTo("local-zfs:local-lvm,zfs-2:ceph-vm"));

        void Targets_WhenNodeHasSharedAndLocalStorages_ShouldListActiveOnesWithImagesMostFreeFirst() =>
            Assert.That(MigrationStorageRules.Targets("pve2", _Storages, "images"), Is.EqualTo(new[] { "local-lvm", "ceph-vm" }));

        void DefaultTarget_WhenSourceStorageIsMissingOnTheNode_ShouldPreferTheSharedStorage() =>
            Assert.That(MigrationStorageRules.DefaultTarget("pve2", ["local-zfs"], _Storages, "images"), Is.EqualTo("ceph-vm"));

        void DefaultTarget_WhenSourceStorageExistsOnTheNode_ShouldKeepTheSameStorage() =>
            Assert.That(MigrationStorageRules.DefaultTarget("pve3", ["local-zfs"], _Storages, "images"), Is.Null);

        void SharedMovesRefusal_WhenTheVmRuns_ShouldRefuseItsTpmState()
        {
            var tpm = new GuestDisk { Key = "tpmstate0", Storage = "ceph-vm", Movable = true, SizeBytes = 4 << 20 };
            string? Refusal(bool running) => MigrationStorageRules.SharedMovesRefusal([.. _Disks, tpm], ["local-zfs"], "pve3", ["local-zfs", "ceph-vm"],
                [new DiskMoveItem { Disk = "tpmstate0", TargetStorage = "local-zfs" }], _Storages, null, running);

            Assert.That(Refusal(true), Does.Contain("tpmstate0").And.Contain("VM arrêtée"));
            Assert.That(Refusal(false), Is.Null);
        }

        void SharedMovesRefusal_WhenNothingToMove_ShouldRefuse() =>
            Assert.That(MigrationStorageRules.SharedMovesRefusal(_Disks, [], "pve3", ["local-zfs"], [], _Storages, null, true), Is.EqualTo("Aucun disque à déplacer."));

        void DefaultTarget_WhenRunningZfsAndNodeHasFreerNfsAndCeph_ShouldPickCeph() =>
            Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], _ZfsToNfs, "images"), Is.EqualTo("ceph-vm"));

        void DefaultTarget_WhenSameNameExistsOnTheNode_ShouldBeNull() =>
            Assert.That(MigrationStorageRules.DefaultTarget("dst", ["zfs_local"], [.. _ZfsToNfs, Storage("zfs_local", "dst", "images", 900, 0, type: "zfspool")], "images"), Is.Null);

        void Snapshots_WhenNoDiskIsReferencedInASnapshot_ShouldBeEmpty() =>
            Assert.That(MigrationStorageRules.Snapshots([new PveLocalDisk { VolId = "local-zfs:vm-100-disk-0" }]), Is.Empty);

        void SnapshotsBlock_WhenALocalDiskHasASnapshot_ShouldOnlyBlockTheRunningVm(bool running, bool blocked) =>
            Assert.That(MigrationStorageRules.SnapshotsBlock(["avant-maj"], running), Is.EqualTo(blocked));

        void SnapshotsBlock_WhenNoSnapshot_ShouldNotBlock() =>
            Assert.That(MigrationStorageRules.SnapshotsBlock([], running: true), Is.False);

        void SnapshotsBlock_WhenATemplateHasNoSnapshots_ShouldNeverBlockItsOfflineMigration() =>
            Assert.That(MigrationStorageRules.SnapshotsBlock([], running: false), Is.False, "un modèle n'a pas de snapshot (Proxmox le refuse) : rien à supprimer ni à proposer");
    }

    private static readonly GuestDisk[] _Disks =
    [
        new() { Key = "scsi0", Storage = "ceph-vm", Movable = true, SizeBytes = 60 * Gib }, new() { Key = "scsi1", Storage = "local-zfs", Movable = true, SizeBytes = 20 * Gib },
        new() { Key = "ide2", Storage = "local", Movable = false }
    ];

    private static StorageSummary Storage(string id, string node, string content, long totalGib, long usedGib, bool shared = false, bool active = true,
        string type = "") => new()
    {
        DatacenterId = "dc", Storage = id, Node = node, Content = content, Shared = shared, Active = active, Total = totalGib * Gib, Used = usedGib * Gib,
        Type = type
    };

    // The source has a zfspool absent from the target, which has an NFS (freer) and a Ceph.
    private static readonly StorageSummary[] _ZfsToNfs =
    [
        Storage("zfs_local", "src", "images,rootdir", 900, 100, type: "zfspool"),
        Storage("nas-iso", "dst", "iso,images", 9000, 100, shared: true, type: "nfs"),
        Storage("ceph-vm", "dst", "images", 1000, 900, shared: true, type: "rbd"),
        Storage("local-lvm", "dst", "images,rootdir", 800, 100, type: "lvmthin")
    ];

    private static Dictionary<string, JsonElement> InSnapshot(string name) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>($$"""{ "{{name}}": 1 }""")!;
}
