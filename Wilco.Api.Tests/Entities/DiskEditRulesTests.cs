using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Edit, detach and reattach a disk, boot order, cloud-init drive: rebuilt lines, refusals, slots.</summary>
[TestFixture]
public sealed class DiskEditRulesTests
{
    private static UpdateDiskRequest Req(string disk = "scsi1", string? cache = null, string? aio = null, bool discard = false, bool ssd = false, bool iothread = false, bool backup = true) =>
        new() { Disk = disk, Cache = cache, Aio = aio, Discard = discard, Ssd = ssd, IoThread = iothread, Backup = backup };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Value_WhenOptionsChange_ShouldReplaceInPlaceAndKeepUnknownOnes", Value_WhenOptionsChange_ShouldReplaceInPlaceAndKeepUnknownOnes),
            ("Value_WhenOptionsAreCleared_ShouldDropThem", Value_WhenOptionsAreCleared_ShouldDropThem),
            ("Value_WhenBackupIsOff_ShouldWriteBackupZero", () =>
                Assert.That(DiskEditRules.Value("ceph-vm:vm-101-disk-1,size=100G", Req(backup: false)), Is.EqualTo("ceph-vm:vm-101-disk-1,size=100G,backup=0"))),
            ("Refusal_WhenSsdOnVirtioOrIoThreadOnPlainScsi_ShouldRefuse", Refusal_WhenSsdOnVirtioOrIoThreadOnPlainScsi_ShouldRefuse),
            ("Refusal_WhenCacheOrAioIsUnknown_ShouldRefuse", Refusal_WhenCacheOrAioIsUnknown_ShouldRefuse),
            ("AtRestart_WhenRunning_ShouldNameCacheIoThreadAndAio", AtRestart_WhenRunning_ShouldNameCacheIoThreadAndAio),
            ("Unchanged_ShouldCompareEveryOption", Unchanged_ShouldCompareEveryOption),
            ("IsEditable_ShouldRefuseCdromCloudInitUnusedEfiAndTemplates", IsEditable_ShouldRefuseCdromCloudInitUnusedEfiAndTemplates),
            ("FirstFreeSlot_ShouldTakeTheFirstFreeNumberOfTheBusAndNullWhenFull", FirstFreeSlot_ShouldTakeTheFirstFreeNumberOfTheBusAndNullWhenFull),
            ("IsSlot_ShouldKeepNumbersWithinTheBus", IsSlot_ShouldKeepNumbersWithinTheBus),
            ("CloudInitKey_ShouldTakeTheFirstFreeIdeThenSata", CloudInitKey_ShouldTakeTheFirstFreeIdeThenSata),
            ("BootItems_WhenAnOrderExists_ShouldListOrderedThenTheOthersUnchecked", BootItems_WhenAnOrderExists_ShouldListOrderedThenTheOthersUnchecked),
            ("BootItems_WhenNoOrder_ShouldListDisksCdromsThenNetworks", BootItems_WhenNoOrder_ShouldListDisksCdromsThenNetworks),
            ("Boot_WithOrderAndWithoutDevice_ShouldKeepOtherOptionsAndNeverEmptyTheOrder", Boot_WithOrderAndWithoutDevice_ShouldKeepOtherOptionsAndNeverEmptyTheOrder),
            ("BootRefusal_ShouldRefuseEmptyUnknownAndDuplicate", BootRefusal_ShouldRefuseEmptyUnknownAndDuplicate),
            ("ParseDisk_ShouldReadCacheDiscardSsdIoThreadAioAndBackup", ParseDisk_ShouldReadCacheDiscardSsdIoThreadAioAndBackup));

        void Value_WhenOptionsChange_ShouldReplaceInPlaceAndKeepUnknownOnes() =>
            Assert.That(DiskEditRules.Value("local-lvm:vm-101-disk-0,cache=none,mbps_rd=50,size=32G", Req("scsi0", "writeback", "native", true, true, true)),
                Is.EqualTo("local-lvm:vm-101-disk-0,cache=writeback,mbps_rd=50,size=32G,aio=native,discard=on,ssd=1,iothread=1"));

        void Value_WhenOptionsAreCleared_ShouldDropThem() =>
            Assert.That(DiskEditRules.Value("local-lvm:vm-101-disk-0,cache=writeback,discard=on,iothread=1,ssd=1,aio=threads,backup=0,size=32G", Req("scsi0")),
                Is.EqualTo("local-lvm:vm-101-disk-0,size=32G"));

        void Refusal_WhenSsdOnVirtioOrIoThreadOnPlainScsi_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.Refusal(Req("virtio0", ssd: true), null), Is.EqualTo(Messages.Disk_SsdNotVirtio));
                Assert.That(DiskEditRules.Refusal(Req("scsi0", iothread: true), "virtio-scsi-pci"), Is.EqualTo(Messages.Disk_IoThreadNotHere));
                Assert.That(DiskEditRules.Refusal(Req("scsi0", iothread: true), DiskAddRules.SingleScsiController), Is.Null);
                Assert.That(DiskEditRules.Refusal(Req("virtio0", iothread: true), null), Is.Null);
                Assert.That(DiskEditRules.Refusal(Req("sata0", ssd: true), null), Is.Null);
            });
        }

        void Refusal_WhenCacheOrAioIsUnknown_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.Refusal(Req(cache: "fast"), null), Is.EqualTo(Messages.Validation_DiskCache));
                Assert.That(DiskEditRules.Refusal(Req(aio: "turbo"), null), Is.EqualTo(Messages.Validation_DiskAio));
                Assert.That(DiskEditRules.Refusal(Req(cache: "directsync", aio: "io_uring"), null), Is.Null);
            });
        }

        void AtRestart_WhenRunning_ShouldNameCacheIoThreadAndAio()
        {
            var disk = new GuestDisk { Key = "scsi1", Storage = "ceph-vm", Cache = "none", IoThread = true };
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.AtRestart(disk, Req(cache: "writeback", iothread: false, discard: true), true), Is.EqualTo(new[] { "cache", "iothread" }));
                Assert.That(DiskEditRules.AtRestart(disk, Req(cache: "writeback", aio: "native", iothread: true), true), Is.EqualTo(new[] { "cache", "aio" }));
                Assert.That(DiskEditRules.AtRestart(disk, Req(cache: "writeback"), false), Is.Empty, "VM arrêtée : tout de suite");
                Assert.That(DiskEditRules.AtRestart(disk, Req(cache: "none", iothread: true, discard: true), true), Is.Empty, "le rejet agit tout de suite");
                Assert.That(DiskEditRules.AtRestart(disk, Req(cache: "none", iothread: true, ssd: true), true), Is.EqualTo(new[] { "ssd" }), "le SSD attend le redémarrage");
            });
        }

        void Unchanged_ShouldCompareEveryOption()
        {
            var disk = new GuestDisk { Key = "scsi1", Storage = "ceph-vm", Cache = "writeback", Discard = true, BackupOff = true };
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.Unchanged(disk, DiskEditRules.Current(disk)), Is.True);
                Assert.That(DiskEditRules.Unchanged(disk, DiskEditRules.Current(disk) with { Backup = true }), Is.False);
                Assert.That(DiskEditRules.Unchanged(disk, DiskEditRules.Current(disk) with { Ssd = true }), Is.False);
            });
        }

        void IsEditable_ShouldRefuseCdromCloudInitUnusedEfiAndTemplates()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "scsi0", Storage = "local-lvm" }), Is.True);
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "ide2", Storage = "local", IsCdrom = true }), Is.False);
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "ide0", Storage = "local-lvm", IsCloudInit = true }), Is.False);
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "unused0", Storage = "local-lvm", IsUnused = true }), Is.False);
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "efidisk0", Storage = "local-lvm", IsEfiOrTpm = true }), Is.False);
                Assert.That(DiskEditRules.IsEditable(new GuestDisk { Key = "rootfs", Storage = "local-lvm" }), Is.False, "conteneur");
            });
        }

        void FirstFreeSlot_ShouldTakeTheFirstFreeNumberOfTheBusAndNullWhenFull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.FirstFreeSlot("scsi", ["scsi0", "scsi1", "scsi3", "net0"]), Is.EqualTo("scsi2"));
                Assert.That(DiskEditRules.FirstFreeSlot("sata", Enumerable.Range(0, 6).Select(i => $"sata{i}")), Is.Null);
                Assert.That(DiskEditRules.FirstFreeSlot("nvme", []), Is.Null);
            });
        }

        void IsSlot_ShouldKeepNumbersWithinTheBus() =>
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.IsSlot("scsi30"), Is.True);
                Assert.That(DiskEditRules.IsSlot("scsi31"), Is.False);
                Assert.That(DiskEditRules.IsSlot("ide4"), Is.False);
                Assert.That(DiskEditRules.IsSlot("virtio15"), Is.True);
                Assert.That(DiskEditRules.IsSlot("scsi01"), Is.False);
                Assert.That(DiskEditRules.IsSlot("unused0"), Is.False);
            });

        void CloudInitKey_ShouldTakeTheFirstFreeIdeThenSata()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DiskEditRules.CloudInitKey(["ide2", "scsi0"]), Is.EqualTo("ide0"));
                Assert.That(DiskEditRules.CloudInitKey(["ide0", "ide1", "ide2", "ide3"]), Is.EqualTo("sata0"));
                Assert.That(DiskEditRules.CloudInitKey(["ide0"], "sata"), Is.EqualTo("sata0"));
                Assert.That(DiskEditRules.CloudInitKey([], "scsi"), Is.Null);
            });
        }

        void BootItems_WhenAnOrderExists_ShouldListOrderedThenTheOthersUnchecked()
        {
            var items = BootOrderRules.Items("order=scsi1;scsi0,legacy=0", Disks(), Nets());
            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Key), Is.EqualTo(new[] { "scsi1", "scsi0", "ide2", "net0" }));
                Assert.That(items.Select(i => i.Enabled), Is.EqualTo(new[] { true, true, false, false }));
                Assert.That(items.Select(i => i.Key), Does.Not.Contain("efidisk0").And.Not.Contain("ide0").And.Not.Contain("unused0"));
            });
        }

        void BootItems_WhenNoOrder_ShouldListDisksCdromsThenNetworks() =>
            Assert.That(BootOrderRules.Items(null, Disks(), Nets()).Select(i => $"{i.Key}:{i.Enabled}"), Is.EqualTo(new[] { "scsi0:True", "scsi1:True", "ide2:True", "net0:True" }));

        void Boot_WithOrderAndWithoutDevice_ShouldKeepOtherOptionsAndNeverEmptyTheOrder()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BootOrderRules.WithOrder("order=scsi0,legacy=0", ["net0", "scsi0"]), Is.EqualTo("order=net0;scsi0,legacy=0"));
                Assert.That(BootOrderRules.WithoutDevice("order=scsi0;scsi1;net0", "scsi1"), Is.EqualTo("order=scsi0;net0"));
                Assert.That(BootOrderRules.WithoutDevice("order=scsi1", "scsi1"), Is.EqualTo("order=scsi1"), "jamais un ordre vide");
                Assert.That(BootOrderRules.WithoutDevice("order=scsi0", "scsi1"), Is.EqualTo("order=scsi0"));
                Assert.That(BootOrderRules.WithoutDevice(null, "scsi1"), Is.EqualTo(""));
            });
        }

        void BootRefusal_ShouldRefuseEmptyUnknownAndDuplicate()
        {
            var items = BootOrderRules.Items(null, Disks(), Nets());
            Assert.Multiple(() =>
            {
                Assert.That(BootOrderRules.Refusal([], items), Is.EqualTo(Messages.Validation_BootEmpty));
                Assert.That(BootOrderRules.Refusal(["scsi9"], items), Is.EqualTo(Messages.Validation_BootUnknown));
                Assert.That(BootOrderRules.Refusal(["ide0"], items), Is.EqualTo(Messages.Validation_BootUnknown), "cloud-init ne démarre pas");
                Assert.That(BootOrderRules.Refusal(["scsi0", "scsi0"], items), Is.EqualTo(Messages.Validation_BootDuplicate));
                Assert.That(BootOrderRules.Refusal(["net0", "scsi0"], items), Is.Null);
            });
        }

        void ParseDisk_ShouldReadCacheDiscardSsdIoThreadAioAndBackup()
        {
            var disk = GuestConfigParser.ParseDisk("scsi1", "ceph-vm:vm-101-disk-1,aio=native,backup=0,cache=writeback,discard=on,iothread=1,size=100G,ssd=1")!;
            var plain = GuestConfigParser.ParseDisk("scsi0", "local-lvm:vm-101-disk-0,size=32G")!;
            Assert.Multiple(() =>
            {
                Assert.That((disk.Cache, disk.Aio, disk.Discard, disk.Ssd, disk.IoThread, disk.BackupOff), Is.EqualTo(("writeback", "native", true, true, true, true)));
                Assert.That((plain.Cache, plain.Discard, plain.Ssd, plain.IoThread, plain.BackupOff), Is.EqualTo(((string?)null, false, false, false, false)));
            });
        }
    }

    private static List<GuestDisk> Disks() =>
    [
        new() { Key = "scsi0", Storage = "local-lvm" }, new() { Key = "scsi1", Storage = "ceph-vm" }, new() { Key = "ide2", Storage = "local", IsCdrom = true },
        new() { Key = "ide0", Storage = "local-lvm", IsCloudInit = true }, new() { Key = "efidisk0", Storage = "local-lvm", IsEfiOrTpm = true },
        new() { Key = "unused0", Storage = "local-lvm", IsUnused = true }
    ];

    private static List<GuestNetwork> Nets() => [new() { Key = "net0", Model = "virtio", Bridge = "vmbr0" }];
}
