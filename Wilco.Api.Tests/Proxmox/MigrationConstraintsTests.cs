using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class MigrationConstraintsTests
{
    private static readonly StorageSummary[] _Storages =
    [
        Storage("ceph-vm", "n1"), Storage("ceph-vm", "n2"), Storage("ceph-vm", "n3"),
        Storage("zfs-fast", "n1"), Storage("zfs-fast", "n2")
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Constraints_WhenRunningAndProxmox9RefusesOnlyTheLocalStorage_ShouldLiftTheRefusalIfATargetExists", Constraints_WhenRunningAndProxmox9RefusesOnlyTheLocalStorage_ShouldLiftTheRefusalIfATargetExists),
            ("Constraints_WhenRunningWithLocalDisk_ShouldRefuseNodesWithoutThatStorage", Constraints_WhenRunningWithLocalDisk_ShouldRefuseNodesWithoutThatStorage),
            ("Constraints_WhenStoppedAndOnlyLocalStorageIsMissing_ShouldLiftTheRefusalIfATargetExists", Constraints_WhenStoppedAndOnlyLocalStorageIsMissing_ShouldLiftTheRefusalIfATargetExists),
            ("Constraints_WhenStoppedAndAnotherReasonBlocks_ShouldKeepTheRefusal", Constraints_WhenStoppedAndAnotherReasonBlocks_ShouldKeepTheRefusal),
            ("Constraints_WhenStoppedZfsAndTargetHasOnlyNfs_ShouldKeepTheNodeRefusedWithAReadableReason", Constraints_WhenStoppedZfsAndTargetHasOnlyNfs_ShouldKeepTheNodeRefusedWithAReadableReason),
            ("Constraints_WhenStopped_ShouldTrustProxmoxLists", Constraints_WhenStopped_ShouldTrustProxmoxLists),
            ("Constraints_WhenRunningAndProxmoxListsAreEmpty_ShouldNotRefuseEveryNode", Constraints_WhenRunningAndProxmoxListsAreEmpty_ShouldNotRefuseEveryNode),
            ("Constraints_WhenProxmox9ListsEveryNodeWithEmptyObject_ShouldNotRefuse", Constraints_WhenProxmox9ListsEveryNodeWithEmptyObject_ShouldNotRefuse),
            ("Constraints_WhenRunningWithLocalDiskAndTargetNodeHasItsOwnStorage_ShouldNotRefuseIt", Constraints_WhenRunningWithLocalDiskAndTargetNodeHasItsOwnStorage_ShouldNotRefuseIt),
            ("Constraints_WhenRunningWithLocalDiskAndTargetStorageLacksImages_ShouldStillRefuse", Constraints_WhenRunningWithLocalDiskAndTargetStorageLacksImages_ShouldStillRefuse));

        void Constraints_WhenRunningAndProxmox9RefusesOnlyTheLocalStorage_ShouldLiftTheRefusalIfATargetExists()
        {
            // Proxmox 9 answer: each host has its own local storage, Proxmox refuses all nodes for that of the source.
            StorageSummary[] storages = [Storage("data-n2", "n2", "images"), Storage("data-n3", "n3", "images"), Storage("local-zfs", "n1", "images")];
            var precondition = Precondition("""
                {"mapped-resource-info":{},"mapped-resources":[],"local_resources":[],"not_allowed_nodes":{"n1":{"unavailable_storages":["data-n2"]},
                 "n3":{"unavailable_storages":["data-n2"]}},"running":1,"allowed_nodes":[],
                 "local_disks":[{"size":21474836480,"drivename":"scsi0","cdrom":0,"shared":0,"volid":"data-n2:vm-5011-disk-0","is_unused":0}]}
                """);

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.Null, "VM en marche : la liste allowed_nodes vide ne veut rien dire");
                Assert.That(refusals, Is.Empty);
            });
        }

        void Constraints_WhenRunningWithLocalDisk_ShouldRefuseNodesWithoutThatStorage()
        {
            var precondition = Precondition("""
                {"running":1,"allowed_nodes":[],"not_allowed_nodes":{},"local_resources":[],
                 "local_disks":[{"volid":"zfs-fast:vm-100-disk-0","drivename":"scsi0","is_unused":0},
                                {"volid":"local:iso/debian.iso","drivename":"ide2","cdrom":1}]}
                """);

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, _Storages, ["n1", "n2", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.Null);
                Assert.That(refusals.Keys, Is.EquivalentTo(new[] { "n3" }), "le CD-ROM ne compte pas, zfs-fast existe sur n1 et n2");
                Assert.That(refusals["n3"].Single(), Does.Contain("zfs-fast"));
            });
        }

        void Constraints_WhenStoppedAndOnlyLocalStorageIsMissing_ShouldLiftTheRefusalIfATargetExists()
        {
            StorageSummary[] storages = [.. _Storages, Storage("local-lvm", "n3", "images")];
            var precondition = Precondition("""
                {"running":0,"allowed_nodes":["n2"],"not_allowed_nodes":{"n3":{"unavailable_storages":["zfs-fast"]}},"local_resources":[],
                 "local_disks":[{"volid":"zfs-fast:vm-100-disk-0","drivename":"scsi0","is_unused":0}]}
                """);

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n2", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.EquivalentTo(new[] { "n2", "n3" }));
                Assert.That(refusals, Is.Empty);
            });
        }

        void Constraints_WhenStoppedAndAnotherReasonBlocks_ShouldKeepTheRefusal()
        {
            StorageSummary[] storages = [.. _Storages, Storage("local-lvm", "n3", "images")];
            var precondition = Precondition("""
                {"running":0,"allowed_nodes":["n2"],"not_allowed_nodes":{"n3":{"unavailable_storages":["zfs-fast"],"unavailable-resources":["usb0"]}},
                 "local_resources":[],"local_disks":[{"volid":"zfs-fast:vm-100-disk-0","drivename":"scsi0","is_unused":0}]}
                """);

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n2", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.EquivalentTo(new[] { "n2" }));
                Assert.That(refusals.Keys, Is.EquivalentTo(new[] { "n3" }));
            });
        }

        void Constraints_WhenStoppedZfsAndTargetHasOnlyNfs_ShouldKeepTheNodeRefusedWithAReadableReason()
        {
            StorageSummary[] storages =
            [
                Storage("zfs_local", "n1", "images") with { Type = "zfspool" }, Storage("nas", "n3", "images") with { Type = "nfs", Shared = true }
            ];
            var precondition = Precondition("""
                {"running":0,"allowed_nodes":["n1"],"not_allowed_nodes":{"n3":{"unavailable_storages":["zfs_local"]}},"local_resources":[],
                 "local_disks":[{"volid":"zfs_local:vm-100-disk-0","drivename":"scsi0","is_unused":0}]}
                """);

            var (_, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n3"]);

            Assert.That(refusals["n3"].Single(), Does.Contain("zfs_local").And.Contain("même type"));
        }

        void Constraints_WhenStopped_ShouldTrustProxmoxLists()
        {
            var precondition = Precondition("""
                {"running":0,"allowed_nodes":["n2"],"not_allowed_nodes":{"n3":{"unavailable_storages":["zfs-fast"]}},"local_disks":[],"local_resources":[]}
                """);

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, _Storages, ["n1", "n2", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.EquivalentTo(new[] { "n2" }));
                Assert.That(refusals["n3"].Single(), Does.Contain("zfs-fast"));
            });
        }

        void Constraints_WhenRunningAndProxmoxListsAreEmpty_ShouldNotRefuseEveryNode()
        {
            // What Proxmox returns for a running VM: empty allowed_nodes, empty not_allowed_nodes.
            var precondition = Precondition("""{"running":1,"allowed_nodes":[],"not_allowed_nodes":{},"local_disks":[],"local_resources":[]}""");

            var (allowed, refusals) = GuestOperationsService.Constraints(precondition, _Storages, ["n1", "n2", "n3"]);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.Null, "liste vide = non calculee, pas « aucun noeud »");
                Assert.That(refusals, Is.Empty);
            });
        }

        void Constraints_WhenProxmox9ListsEveryNodeWithEmptyObject_ShouldNotRefuse()
        {
            // Answer of a Proxmox 9 cluster for a running VM.
            var precondition = Precondition("""
                {"local_resources":[],"mapped-resources":[],"not_allowed_nodes":{"n2":{},"n3":{},"n1":{}},"running":1,"has-dbus-vmstate":1,
                 "allowed_nodes":["n2","n3","n1"],"local_disks":[],"mapped-resource-info":{}}
                """);

            var (_, refusals) = GuestOperationsService.Constraints(precondition, _Storages, ["n1", "n2", "n3"]);

            Assert.That(refusals, Is.Empty);
        }

        void Constraints_WhenRunningWithLocalDiskAndTargetNodeHasItsOwnStorage_ShouldNotRefuseIt()
        {
            StorageSummary[] storages = [.. _Storages, Storage("local-lvm", "n3", "images,rootdir")];
            var precondition = Precondition("""
                {"running":1,"allowed_nodes":[],"not_allowed_nodes":{},"local_resources":[],
                 "local_disks":[{"volid":"zfs-fast:vm-100-disk-0","drivename":"scsi0","is_unused":0}]}
                """);

            var (_, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n2", "n3"]);

            Assert.That(refusals, Is.Empty, "local-lvm de n3 peut recevoir le disque (targetstorage)");
        }

        void Constraints_WhenRunningWithLocalDiskAndTargetStorageLacksImages_ShouldStillRefuse()
        {
            StorageSummary[] storages = [.. _Storages, Storage("local", "n3", "iso,vztmpl,backup")];
            var precondition = Precondition("""
                {"running":1,"allowed_nodes":[],"not_allowed_nodes":{},"local_resources":[],
                 "local_disks":[{"volid":"zfs-fast:vm-100-disk-0","drivename":"scsi0","is_unused":0}]}
                """);

            var (_, refusals) = GuestOperationsService.Constraints(precondition, storages, ["n1", "n2", "n3"]);

            Assert.That(refusals.Keys, Is.EquivalentTo(new[] { "n3" }));
        }
    }

    private static PveMigratePrecondition Precondition(string json) => JsonSerializer.Deserialize<PveMigratePrecondition>(json, PveJson.Options)!;

    private static StorageSummary Storage(string id, string node, string content = "") => new()
    {
        DatacenterId = "dc", Storage = id, Node = node, Type = "rbd", Active = true, Total = 1, Used = 0, Content = content
    };
}
