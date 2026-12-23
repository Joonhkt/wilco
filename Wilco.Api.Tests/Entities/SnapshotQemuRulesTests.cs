using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Live snapshot of a VM with an EFI disk without OVMF: when it fails in advance, and which disk QEMU does not find (pure core).</summary>
[TestFixture]
public sealed class SnapshotQemuRulesTests
{
    private static readonly GuestDisk[] _WithEfi = [new() { Key = "scsi0", Storage = "s" }, new() { Key = "efidisk0", Storage = "s", IsEfiOrTpm = true }];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("EfiWithoutOvmf_WhenRunningQemuHasEfiDiskAndNoOvmf_ShouldBeTrue", EfiWithoutOvmf_WhenRunningQemuHasEfiDiskAndNoOvmf_ShouldBeTrue),
            ("EfiWithoutOvmf_WhenOvmfOrStoppedOrNoEfiDiskOrLxc_ShouldBeFalse", EfiWithoutOvmf_WhenOvmfOrStoppedOrNoEfiDiskOrLxc_ShouldBeFalse),
            ("MissingDrive_WhenTheTaskErrorNamesTheDrive_ShouldGiveItElseNull", MissingDrive_WhenTheTaskErrorNamesTheDrive_ShouldGiveItElseNull));

        void EfiWithoutOvmf_WhenRunningQemuHasEfiDiskAndNoOvmf_ShouldBeTrue() =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, _WithEfi, null), Is.True, "sans bios = seabios");
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, _WithEfi, "seabios"), Is.True);
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, _WithEfi, ""), Is.True);
            });

        void EfiWithoutOvmf_WhenOvmfOrStoppedOrNoEfiDiskOrLxc_ShouldBeFalse() =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, _WithEfi, "ovmf"), Is.False);
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, _WithEfi, "OVMF"), Is.False, "majuscules indifférentes");
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, false, _WithEfi, null), Is.False, "éteinte : au niveau du stockage");
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Qemu, true, [new GuestDisk { Key = "scsi0", Storage = "s" }], null), Is.False);
                Assert.That(SnapshotQemuRules.EfiWithoutOvmf(GuestType.Lxc, true, _WithEfi, null), Is.False);
            });

        void MissingDrive_WhenTheTaskErrorNamesTheDrive_ShouldGiveItElseNull() =>
            Assert.Multiple(() =>
            {
                Assert.That(SnapshotQemuRules.MissingDrive("VM 2512041 qmp command 'blockdev-snapshot-internal-sync' failed - Cannot find device='drive-efidisk0' nor node-name='drive-efidisk0'"),
                    Is.EqualTo("efidisk0"));
                Assert.That(SnapshotQemuRules.MissingDrive("Cannot find device='drive-scsi1' nor node-name='drive-scsi1'"), Is.EqualTo("scsi1"));
                Assert.That(SnapshotQemuRules.MissingDrive("storage 'x' is not online"), Is.Null);
                Assert.That(SnapshotQemuRules.MissingDrive(null), Is.Null);
            });
    }
}
