using Entities.Localization;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class GuestLocalityTests
{
    private static readonly Dictionary<string, StorageSummary> _Storages = new(StringComparer.Ordinal)
    {
        ["ceph-vm"] = Storage("ceph-vm", "rbd", shared: true),
        ["local-lvm"] = Storage("local-lvm", "lvmthin", shared: false),
        ["zfs-fast"] = Storage("zfs-fast", "zfspool", shared: false),
        ["local"] = Storage("local", "dir", shared: false)
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Analyze_WhenReadInFrenchAndShownInEnglish_ShouldWriteTheBlockerInEnglish", Analyze_WhenReadInFrenchAndShownInEnglish_ShouldWriteTheBlockerInEnglish),
            ("HaTool_WhenLocalDiskOrDevice_ShouldBeExcludedAndNotSelectable", HaTool_WhenLocalDiskOrDevice_ShouldBeExcludedAndNotSelectable),
            ("Analyze_WhenEveryDiskIsShared_ShouldNotBlock", Analyze_WhenEveryDiskIsShared_ShouldNotBlock),
            ("Analyze_WhenIsoOnLocalStorage_ShouldOnlyNoteIt", Analyze_WhenIsoOnLocalStorage_ShouldOnlyNoteIt),
            ("HaTool_WhenLaboGuest_ShouldBeSelectableButNotPreselected", HaTool_WhenLaboGuest_ShouldBeSelectableButNotPreselected),
            ("Analyze_WhenDiskOnLocalZfs_ShouldBlockWithTheStorageName", Analyze_WhenDiskOnLocalZfs_ShouldBlockWithTheStorageName),
            ("HaTool_WhenReplicatedLocalDisk_ShouldWarnAndNotPreselect", HaTool_WhenReplicatedLocalDisk_ShouldWarnAndNotPreselect),
            ("HaTool_WhenSharedDisks_ShouldBePreselected", HaTool_WhenSharedDisks_ShouldBePreselected),
            ("Analyze_WhenReplicatedButOneDiskIsExcludedOrNotZfs_ShouldBlock", Analyze_WhenReplicatedButOneDiskIsExcludedOrNotZfs_ShouldBlock),
            ("Analyze_WhenLocalZfsIsReplicated_ShouldRestartOnlyOnTheTargets", Analyze_WhenLocalZfsIsReplicated_ShouldRestartOnlyOnTheTargets),
            ("Analyze_WhenContainerMountsHostPathOrDevice_ShouldBlock", Analyze_WhenContainerMountsHostPathOrDevice_ShouldBlock),
            ("HaToolProposedLabel_ShouldBeInFrenchNotTheRawProxmoxState", HaToolProposedLabel_ShouldBeInFrenchNotTheRawProxmoxState),
            ("Analyze_WhenUnusedDiskOrCloudInitOnLocalStorage_ShouldIgnoreThem", Analyze_WhenUnusedDiskOrCloudInitOnLocalStorage_ShouldIgnoreThem),
            ("Analyze_WhenDiskOnLocalLvmPresentOnEveryNode_ShouldStillBeLocal", Analyze_WhenDiskOnLocalLvmPresentOnEveryNode_ShouldStillBeLocal),
            ("Analyze_WhenPciPassthrough_ShouldBlockWithTheKey", Analyze_WhenPciPassthrough_ShouldBlockWithTheKey),
            ("Analyze_WhenPhysicalDiskPassthrough_ShouldBlock", Analyze_WhenPhysicalDiskPassthrough_ShouldBlock),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("usb0", "host=046d:c52b", "USB usb0")""", () => LocalResource_ShouldFollowProxmoxMigrationRules("usb0", "host=046d:c52b", "USB usb0")),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("usb1", "spice", null)""", () => LocalResource_ShouldFollowProxmoxMigrationRules("usb1", "spice", null)),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("usb2", "host=spice,usb3=1", null)""", () => LocalResource_ShouldFollowProxmoxMigrationRules("usb2", "host=spice,usb3=1", null)),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("serial0", "socket", null)""", () => LocalResource_ShouldFollowProxmoxMigrationRules("serial0", "socket", null)),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("serial1", "/dev/ttyS0", "port série serial1")""", () => LocalResource_ShouldFollowProxmoxMigrationRules("serial1", "/dev/ttyS0", "port série serial1")),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("parallel0", "/dev/parport0", "port parallèle parallel0")""", () => LocalResource_ShouldFollowProxmoxMigrationRules("parallel0", "/dev/parport0", "port parallèle parallel0")),
            ("""LocalResource_ShouldFollowProxmoxMigrationRules ("ivshmem", "size=32,name=looking-glass", "mémoire partagée ivshmem")""", () => LocalResource_ShouldFollowProxmoxMigrationRules("ivshmem", "size=32,name=looking-glass", "mémoire partagée ivshmem")),
            ("Analyze_WhenStorageIsUnknown_ShouldBeConsideredLocal", Analyze_WhenStorageIsUnknown_ShouldBeConsideredLocal),
            ("Unreadable_ShouldBlockWithTheReason", Unreadable_ShouldBlockWithTheReason));

        void Analyze_WhenReadInFrenchAndShownInEnglish_ShouldWriteTheBlockerInEnglish()
        {
            // Capacity report computed once (Health in the background, in French), rendered in the reader's language.
            GuestLocality disk, pci;
            using (new LanguageScope(Languages.French))
            {
                disk = Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0,size=32G" });
                pci = Analyze(GuestType.Qemu, new() { ["scsi0"] = "ceph-vm:vm-114-disk-0", ["hostpci0"] = "0000:41:00.0,pcie=1" });
            }

            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.English, () => disk.BlockerText!.ToString()), Is.EqualTo("local disk on zfs-fast"));
                Assert.That(LanguageScope.Render(Languages.French, () => disk.BlockerText!.ToString()), Is.EqualTo("disque local sur zfs-fast"));
                Assert.That(LanguageScope.Render(Languages.English, () => pci.BlockerText!.ToString()), Is.EqualTo("PCI hostpci0"));
            });
        }

        void HaTool_WhenLocalDiskOrDevice_ShouldBeExcludedAndNotSelectable()
        {
            var (applicable, preselected, reason) = HaToolRules.Assess(Guest(100), Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0" }));
            var (pciApplicable, _, pciReason) = HaToolRules.Assess(Guest(114), Analyze(GuestType.Qemu, new() { ["hostpci0"] = "0000:41:00.0" }));

            Assert.Multiple(() =>
            {
                Assert.That(applicable, Is.False);
                Assert.That(preselected, Is.False);
                Assert.That(reason, Does.StartWith("disque local sur zfs-fast").And.Contain("HA"));
                Assert.That(pciApplicable, Is.False);
                Assert.That(pciReason, Does.StartWith("PCI hostpci0"));
            });
        }

        void Analyze_WhenEveryDiskIsShared_ShouldNotBlock()
        {
            var locality = Analyze(GuestType.Qemu, new()
            {
                ["scsi0"] = "ceph-vm:vm-101-disk-0,size=32G", ["efidisk0"] = "ceph-vm:vm-101-disk-1,efitype=4m,size=4M",
                ["ide2"] = "ceph-vm:vm-101-cloudinit,media=cdrom", ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0"
            });

            Assert.Multiple(() =>
            {
                Assert.That(locality.Blocker, Is.Null);
                Assert.That(locality.LocalStorages, Is.Empty);
            });
        }

        void Analyze_WhenIsoOnLocalStorage_ShouldOnlyNoteIt()
        {
            var locality = Analyze(GuestType.Qemu, new()
            {
                ["scsi0"] = "ceph-vm:vm-105-disk-0,size=32G", ["ide2"] = "local:iso/debian-13.0.0-amd64-netinst.iso,media=cdrom,size=754M"
            });

            Assert.Multiple(() =>
            {
                Assert.That(locality.Blocker, Is.Null, "un CD-ROM n'empêche pas une relance");
                Assert.That(locality.LocalIsos, Is.EqualTo(new[] { "local:iso/debian-13.0.0-amd64-netinst.iso" }));
            });
        }

        void HaTool_WhenLaboGuest_ShouldBeSelectableButNotPreselected()
        {
            var (applicable, preselected, reason) = HaToolRules.Assess(Guest(140, "labo", "owner-jdupont"),
                Analyze(GuestType.Qemu, new() { ["scsi0"] = "ceph-vm:vm-140-disk-0" }));

            Assert.Multiple(() =>
            {
                Assert.That(applicable, Is.True);
                Assert.That(preselected, Is.False);
                Assert.That(reason, Does.Contain("labo"));
            });
        }

        void Analyze_WhenDiskOnLocalZfs_ShouldBlockWithTheStorageName()
        {
            var locality = Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0,iothread=1,size=32G" });

            Assert.Multiple(() =>
            {
                Assert.That(locality.LocalStorages, Is.EqualTo(new[] { "zfs-fast" }));
                Assert.That(locality.Blocker, Is.EqualTo("disque local sur zfs-fast"));
                Assert.That(locality.RestartNodes, Is.Null);
            });
        }

        void HaTool_WhenReplicatedLocalDisk_ShouldWarnAndNotPreselect()
        {
            var (applicable, preselected, reason) = HaToolRules.Assess(Guest(100), Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0" }, ["pve2"]));

            Assert.Multiple(() =>
            {
                Assert.That(applicable, Is.True);
                Assert.That(preselected, Is.False);
                Assert.That(reason, Does.Contain("répliqué : la HA ne le relancerait que sur l'un de ces nœuds").And.Contain("réplication : pve2"));
            });
        }

        void HaTool_WhenSharedDisks_ShouldBePreselected()
        {
            var (applicable, preselected, reason) = HaToolRules.Assess(Guest(101), Analyze(GuestType.Qemu, new() { ["scsi0"] = "ceph-vm:vm-101-disk-0" }));

            Assert.Multiple(() =>
            {
                Assert.That(applicable, Is.True);
                Assert.That(preselected, Is.True);
                Assert.That(reason, Is.Null);
            });
        }

        void Analyze_WhenReplicatedButOneDiskIsExcludedOrNotZfs_ShouldBlock()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0", ["scsi1"] = "zfs-fast:vm-100-disk-1,replicate=0" }, ["pve2"]).Blocker,
                    Is.EqualTo("disque local sur zfs-fast"), "disque exclu de la réplication : absent de la cible");
                Assert.That(Analyze(GuestType.Qemu, new() { ["scsi0"] = "local-lvm:vm-107-disk-0" }, ["pve2"]).Blocker, Is.EqualTo("disque local sur local-lvm"),
                    "LVM-thin ne se réplique pas");
            });
        }

        void Analyze_WhenLocalZfsIsReplicated_ShouldRestartOnlyOnTheTargets()
        {
            var locality = Analyze(GuestType.Qemu, new() { ["scsi0"] = "zfs-fast:vm-100-disk-0,size=32G" }, ["pve2"]);

            Assert.Multiple(() =>
            {
                Assert.That(locality.Blocker, Is.Null);
                Assert.That(locality.RestartNodes, Is.EquivalentTo(new[] { "pve2" }));
            });
        }

        void Analyze_WhenContainerMountsHostPathOrDevice_ShouldBlock()
        {
            var locality = Analyze(GuestType.Lxc, new()
            {
                ["rootfs"] = "ceph-vm:vm-200-disk-0,size=8G", ["mp0"] = "/mnt/donnees,mp=/data", ["dev0"] = "/dev/ttyUSB0,mode=0660"
            });

            Assert.That(locality.LocalResources, Is.EqualTo(new[] { "périphérique du nœud dev0", "montage du nœud mp0 (/mnt/donnees)" }));
        }

        void HaToolProposedLabel_ShouldBeInFrenchNotTheRawProxmoxState() =>
            Assert.Multiple(() =>
            {
                Assert.That(HaToolRules.ProposedLabel(running: true), Is.EqualTo("HA : démarrée"));
                Assert.That(HaToolRules.ProposedLabel(running: false), Is.EqualTo("HA : arrêtée"));
            });

        void Analyze_WhenUnusedDiskOrCloudInitOnLocalStorage_ShouldIgnoreThem() =>
            Assert.That(Analyze(GuestType.Qemu, new()
            {
                ["scsi0"] = "ceph-vm:vm-120-disk-0", ["unused0"] = "local-lvm:vm-120-disk-1", ["ide2"] = "local-lvm:vm-120-cloudinit,media=cdrom"
            }).Blocker, Is.Null);

        void Analyze_WhenDiskOnLocalLvmPresentOnEveryNode_ShouldStillBeLocal() =>
            // A storage present on all nodes is not shared: the disk stays on the lost node.
            Assert.That(Analyze(GuestType.Qemu, new() { ["scsi0"] = "local-lvm:vm-107-disk-0,size=50G" }).Blocker, Does.Contain("local-lvm"));

        void Analyze_WhenPciPassthrough_ShouldBlockWithTheKey() =>
            Assert.That(Analyze(GuestType.Qemu, new() { ["scsi0"] = "ceph-vm:vm-114-disk-0", ["hostpci0"] = "0000:41:00.0,pcie=1" }).Blocker,
                Is.EqualTo("PCI hostpci0"));

        void Analyze_WhenPhysicalDiskPassthrough_ShouldBlock() =>
            Assert.That(Analyze(GuestType.Qemu, new() { ["scsi1"] = "/dev/disk/by-id/ata-WDC_WD40EFRX,size=4T" }).Blocker,
                Is.EqualTo("disque physique scsi1 (/dev/disk/by-id/ata-WDC_WD40EFRX)"));

        void LocalResource_ShouldFollowProxmoxMigrationRules(string key, string value, string? expected) =>
            Assert.That(GuestLocalityRules.LocalResource(GuestType.Qemu, key, value), Is.EqualTo(expected));

        void Analyze_WhenStorageIsUnknown_ShouldBeConsideredLocal() =>
            Assert.That(Analyze(GuestType.Qemu, new() { ["scsi0"] = "ancien-nfs:vm-130-disk-0" }).Blocker, Does.Contain("ancien-nfs"));

        void Unreadable_ShouldBlockWithTheReason() =>
            Assert.That(GuestLocality.Unreadable("Permission check failed").Blocker, Is.EqualTo("configuration illisible : Permission check failed"));
    }

    private static GuestLocality Analyze(GuestType type, Dictionary<string, string> config, IReadOnlyCollection<string>? replicatedTo = null) =>
        GuestLocalityRules.Analyze(type, config, _Storages, replicatedTo ?? []);

    private static GuestSummary Guest(int vmId, params string[] tags) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", VmId = vmId, Name = $"vm-{vmId}", Node = "pve1", Status = "running", Tags = tags
    };

    private static StorageSummary Storage(string id, string type, bool shared) => new()
    {
        DatacenterId = "dc", Storage = id, Node = "pve1", Type = type, Shared = shared, Active = true, Content = "images,rootdir"
    };
}
