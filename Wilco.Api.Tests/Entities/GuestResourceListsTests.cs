using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Short lists of a VM's Summary: order of each card and the rest behind "See all".</summary>
[TestFixture]
public sealed class GuestResourceListsTests
{
    private static GuestDisk Disk(string key, bool cdrom = false) => new() { Key = key, Storage = "ceph", IsCdrom = cdrom };

    private static GuestNetwork Net(string key, bool down = false, string? ip = null) => new() { Key = key, LinkDown = down, Ip = ip };

    [Test]
    public void Split_WhenMoreThanFour_ShouldKeepFourAndCountTheRest()
    {
        var (shown, hidden) = GuestResourceLists.Split(Enumerable.Range(1, 6).ToList());

        Assert.That(shown, Is.EqualTo(new[] { 1, 2, 3, 4 }));
        Assert.That(hidden, Is.EqualTo(2));
    }

    [Test]
    public void Split_WhenFourOrFewer_ShouldHideNothing()
    {
        var (shown, hidden) = GuestResourceLists.Split(new[] { "a", "b", "c", "d" });

        Assert.That(shown, Has.Count.EqualTo(4));
        Assert.That(hidden, Is.Zero);
    }

    [Test]
    public void FileSystems_ShouldPutTheFullestFirst()
    {
        var volumes = new GuestFileSystemDto[] { new("/", "ext4", 100, 40), new("/var", "ext4", 100, 90), new("/boot", "ext4", 100, 90), new("/data", "xfs", 100, 10) };

        Assert.That(GuestResourceLists.FileSystems(volumes).Select(v => v.Mount), Is.EqualTo(new[] { "/boot", "/var", "/", "/data" }));
    }

    [Test]
    public void Disks_ShouldFollowTheBusOrderAndSkipTechnicalVolumes()
    {
        var disks = new[] { Disk("scsi10"), Disk("scsi2"), Disk("ide2", cdrom: true), Disk("scsi0"), Disk("virtio0") };

        Assert.That(GuestResourceLists.Disks(disks).Select(d => d.Key), Is.EqualTo(new[] { "scsi0", "scsi2", "scsi10", "virtio0" }));
    }

    [Test]
    public void Networks_ShouldPutUnpluggedThenAddresslessCardsFirst()
    {
        var nets = new[] { Net("net0", ip: "10.0.0.5"), Net("net1"), Net("net2", down: true, ip: "10.0.1.5"), Net("net10") };

        Assert.That(GuestResourceLists.Networks(nets).Select(n => n.Key), Is.EqualTo(new[] { "net2", "net1", "net10", "net0" }));
    }

    [Test]
    public void Disks_WhenContainerHasRootfsAndTenMountpoints_ShouldListRootfsFirst()
    {
        var disks = Enumerable.Range(0, 10).Select(i => Disk($"mp{i}")).Append(Disk("rootfs"));

        var ordered = GuestResourceLists.Disks(disks);

        Assert.That(ordered[0].Key, Is.EqualTo("rootfs"));
        Assert.That(ordered.Skip(1).Select(d => d.Key), Is.EqualTo(Enumerable.Range(0, 10).Select(i => $"mp{i}")));
    }
}
