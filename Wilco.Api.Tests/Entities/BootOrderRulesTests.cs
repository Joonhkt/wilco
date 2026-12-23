using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Boot order: a CD drive first to boot from the ISO, put back last on eject.</summary>
[TestFixture]
public sealed class BootOrderRulesTests
{
    /// <summary>Without "order=", Proxmox tries the disk, then the CD, then the network ("cdn").</summary>
    [Test]
    public void Items_WhenNoOrderIsWritten_ShouldListDisksBeforeTheDrive()
    {
        GuestDisk[] disks = [new() { Key = "ide2", IsCdrom = true }, new() { Key = "scsi0" }];

        Assert.That(BootOrderRules.Items(null, disks, []).Select(i => i.Key), Is.EqualTo(new[] { "scsi0", "ide2" }));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Fallback_WhenUefiVmHasNoOrder_ShouldKeepOnlyBootableDisks", Fallback_WhenUefiVmHasNoOrder_ShouldKeepOnlyBootableDisks),
            ("WithFirst_WhenOrderKnown_ShouldPutDriveFirstAndKeepTheRest", WithFirst_WhenOrderKnown_ShouldPutDriveFirstAndKeepTheRest),
            ("WithFirst_WhenNoBootKey_ShouldUseFallbackDisksBehind", WithFirst_WhenNoBootKey_ShouldUseFallbackDisksBehind),
            ("WithFirst_WhenCdOnScsiSlot_ShouldPutThatSlotFirst", () =>
                Assert.That(BootOrderRules.WithFirst("order=scsi0;net0", "scsi1", []), Is.EqualTo("order=scsi1;scsi0;net0"), "la clé du lecteur qui porte l'ISO, en tête")),
            ("WithFirst_WhenOtherOptions_ShouldKeepThem", WithFirst_WhenOtherOptions_ShouldKeepThem),
            ("WithoutFirst_WhenDriveFirst_ShouldMoveItLast", WithoutFirst_WhenDriveFirst_ShouldMoveItLast),
            ("WithoutFirst_WhenDriveNotFirst_ShouldLeaveOrderAlone", WithoutFirst_WhenDriveNotFirst_ShouldLeaveOrderAlone),
            ("WithoutAdded_WhenTheEjectedDriveIsNotInTheRunningOrder_ShouldGiveBackTheRunningOrder", WithoutAdded_WhenTheEjectedDriveIsNotInTheRunningOrder_ShouldGiveBackTheRunningOrder),
            ("IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst (null, false)", () => IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst(null, false)),
            ("""IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst ("cdn", false)""", () => IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst("cdn", false)),
            ("""IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst ("order=scsi0;ide2", false)""", () => IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst("order=scsi0;ide2", false)),
            ("""IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst ("order=ide2;scsi0", true)""", () => IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst("order=ide2;scsi0", true)));

        void WithoutAdded_WhenTheEjectedDriveIsNotInTheRunningOrder_ShouldGiveBackTheRunningOrder()
        {
            // CD hot-inserted: Proxmox added it to the pending order (order=scsi0;scsi2); currently, the order is order=scsi0.
            Assert.Multiple(() =>
            {
                Assert.That(BootOrderRules.WithoutAdded("order=scsi0;scsi2", "order=scsi0", ["scsi2"]), Is.EqualTo("order=scsi0"), "plus de changement en attente");
                Assert.That(BootOrderRules.WithoutAdded("order=scsi0;scsi2,bootdisk=x", "order=scsi0", ["scsi2"]), Is.EqualTo("order=scsi0,bootdisk=x"), "autres options gardées");
                Assert.That(BootOrderRules.WithoutAdded("order=scsi0;scsi2", "order=scsi0;scsi2", ["scsi2"]), Is.EqualTo("order=scsi0;scsi2"), "déjà dans l'ordre en cours : gardé");
                Assert.That(BootOrderRules.WithoutAdded("order=scsi2", "order=scsi0", ["scsi2"]), Is.EqualTo("order=scsi2"), "jamais un ordre vide");
                Assert.That(BootOrderRules.WithoutAdded("order=scsi0;scsi2", "order=scsi0", ["ide2"]), Is.EqualTo("order=scsi0;scsi2"), "un autre lecteur n'est pas touché");
            });
        }

        void Fallback_WhenUefiVmHasNoOrder_ShouldKeepOnlyBootableDisks()
        {
            GuestDisk[] disks =
            [
                new() { Key = "ide2", IsCdrom = true }, new() { Key = "efidisk0", IsEfiOrTpm = true }, new() { Key = "scsi0" },
                new() { Key = "scsi1", IsUnused = true }, new() { Key = "tpmstate0", IsEfiOrTpm = true }, new() { Key = "ide0", IsCloudInit = true }
            ];

            Assert.That(BootOrderRules.WithFirst(null, "ide2", BootOrderRules.Fallback(disks)), Is.EqualTo("order=ide2;scsi0"));
        }

        void WithFirst_WhenOrderKnown_ShouldPutDriveFirstAndKeepTheRest() =>
            Assert.That(BootOrderRules.WithFirst("order=scsi0;ide2;net0", "ide2", []), Is.EqualTo("order=ide2;scsi0;net0"));

        void WithFirst_WhenNoBootKey_ShouldUseFallbackDisksBehind() =>
            Assert.That(BootOrderRules.WithFirst(null, "ide2", ["scsi0"]), Is.EqualTo("order=ide2;scsi0"));

        void WithFirst_WhenOtherOptions_ShouldKeepThem() =>
            Assert.That(BootOrderRules.WithFirst("order=scsi0,legacy=0", "ide3", []), Is.EqualTo("order=ide3;scsi0,legacy=0"));

        void WithoutFirst_WhenDriveFirst_ShouldMoveItLast() =>
            Assert.That(BootOrderRules.WithoutFirst("order=ide2;scsi0;net0", "ide2"), Is.EqualTo("order=scsi0;net0;ide2"));

        void WithoutFirst_WhenDriveNotFirst_ShouldLeaveOrderAlone() =>
            Assert.That(BootOrderRules.WithoutFirst("order=scsi0;ide2", "ide2"), Is.EqualTo("order=scsi0;ide2"));

        void IsFirst_WhenOrderGiven_ShouldTellIfDriveBootsFirst(string? boot, bool expected) =>
            Assert.That(BootOrderRules.IsFirst(boot, "ide2"), Is.EqualTo(expected));
    }
}
