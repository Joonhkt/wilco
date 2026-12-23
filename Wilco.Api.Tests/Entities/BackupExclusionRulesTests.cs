using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Disks left out of backup: VM with <c>backup=0</c>, container mount point without <c>backup=1</c>.</summary>
[TestFixture]
public sealed class BackupExclusionRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ExcludedDisks_WhenAVmDiskHasBackupZero_ShouldNameItButNotTheCdrom", ExcludedDisks_WhenAVmDiskHasBackupZero_ShouldNameItButNotTheCdrom),
            ("ExcludedDisks_WhenAContainerMountHasNoBackupFlag_ShouldNameItButNotRootfsOrBindMounts", ExcludedDisks_WhenAContainerMountHasNoBackupFlag_ShouldNameItButNotRootfsOrBindMounts),
            ("ExcludedDisks_WhenNoConfig_ShouldBeEmpty", ExcludedDisks_WhenNoConfig_ShouldBeEmpty));

        void ExcludedDisks_WhenAVmDiskHasBackupZero_ShouldNameItButNotTheCdrom()
        {
            var config = new Dictionary<string, string>
            {
                ["scsi0"] = "ceph-vm:vm-101-disk-0,size=32G",
                ["scsi1"] = "ceph-vm:vm-101-disk-1,backup=0,size=100G",
                ["ide2"] = "none,media=cdrom,backup=0",
                ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0"
            };
            Assert.That(BackupExclusionRules.ExcludedDisks(GuestType.Qemu, config), Is.EqualTo(new[] { "scsi1" }));
        }

        void ExcludedDisks_WhenAContainerMountHasNoBackupFlag_ShouldNameItButNotRootfsOrBindMounts()
        {
            var config = new Dictionary<string, string>
            {
                ["rootfs"] = "local-lvm:vm-141-disk-0,size=4G",
                ["mp0"] = "local-lvm:vm-141-disk-1,mp=/data,size=8G",
                ["mp1"] = "local-lvm:vm-141-disk-2,mp=/logs,backup=1,size=2G",
                ["mp2"] = "/srv/partage,mp=/partage"
            };
            Assert.That(BackupExclusionRules.ExcludedDisks(GuestType.Lxc, config), Is.EqualTo(new[] { "mp0" }));
        }

        void ExcludedDisks_WhenNoConfig_ShouldBeEmpty() => Assert.That(BackupExclusionRules.ExcludedDisks(GuestType.Qemu, null), Is.Empty);
    }
}
