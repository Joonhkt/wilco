using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>"Move the disks": a disk is only offered to a storage that accepts its content (rootdir for a container, images for a VM).</summary>
[TestFixture]
public sealed class DiskMoveContentTests
{
    private static readonly StorageSummary[] _Storages =
    [
        Storage("bulk", "n1", "images"), Storage("bulk", "n2", "images"),
        Storage("fast", "n1", "images,rootdir"), Storage("dirs", "n1", "rootdir"), Storage("off", "n1", "images,rootdir", active: false)
    ];

    [Test]
    public void TargetRefusal_WhenTheTargetLacksTheContent_ShouldSayWhyForContainersAndVms()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "bulk", GuestType.Lxc), Does.Contain("bulk").And.Contain("conteneurs"));
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "dirs", GuestType.Qemu), Does.Contain("dirs").And.Contain("VM"));
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "bulk", GuestType.Qemu), Is.Null);
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "fast", GuestType.Lxc), Is.Null);
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "off", GuestType.Qemu), Is.Not.Null, "stockage inactif");
        });
    }

    [Test]
    public void TargetRefusal_WhenTheTargetIsMissingOrInactiveOnTheNode_ShouldNotBlameTheContent()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "absent", GuestType.Qemu), Is.Null, "cible absente du nœud");
            Assert.That(DiskMoveRules.TargetRefusal(_Storages, "n1", "off", GuestType.Qemu), Does.Contain("inactif").And.Not.Contain("n'accepte pas"));
        });
    }

    [Test]
    public void Retained_WhenTheTargetOnlyTakesVmDisks_ShouldDropTheContainerVolumes()
    {
        DiskMoveCandidate[] current =
        [
            new(100, "n1", Disk("scsi0", "old"), GuestType.Qemu),
            new(200, "n1", Disk("rootfs", "old"), GuestType.Lxc),
            new(201, "n2", Disk("mp0", "old"), GuestType.Lxc)
        ];

        var kept = DiskMoveRules.Retained([(100, "scsi0"), (200, "rootfs"), (201, "mp0")], current, _Storages, "bulk");

        Assert.That(kept.Select(d => d.VmId), Is.EqualTo(new[] { 100 }));
    }

    [Test]
    public void Retained_WhenTheTargetOnlyTakesContainers_ShouldDropTheVmDisks()
    {
        DiskMoveCandidate[] current = [new(100, "n1", Disk("scsi0", "old"), GuestType.Qemu), new(200, "n1", Disk("rootfs", "old"), GuestType.Lxc)];

        var kept = DiskMoveRules.Retained([(100, "scsi0"), (200, "rootfs")], current, _Storages, "dirs");

        Assert.That(kept.Select(d => d.VmId), Is.EqualTo(new[] { 200 }));
    }

    private static StorageSummary Storage(string name, string node, string content, bool active = true) =>
        new() { DatacenterId = "dc", Storage = name, Node = node, Content = content, Active = active };

    private static GuestDisk Disk(string key, string storage) => new() { Key = key, Storage = storage, Volume = $"{storage}:vol", Movable = true };
}
