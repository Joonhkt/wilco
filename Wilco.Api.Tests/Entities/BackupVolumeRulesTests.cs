using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Actions on a NAS backup: protect, annotate, delete (name retyped, refused if protected).</summary>
[TestFixture]
public sealed class BackupVolumeRulesTests
{
    private static readonly DateTimeOffset _Day = new(2026, 11, 2, 2, 0, 0, TimeSpan.Zero);

    private static BackupDto Nas(int day, bool protect = false, bool earlier = false) => new()
    {
        VolId = $"nas-sauv:backup/vzdump-qemu-101-2026_11_{day:00}-02_00_01.vma.zst", Storage = "nas-sauv", Created = _Day.AddDays(day - 2), Protected = protect,
        OfEarlierGuest = earlier
    };

    private static readonly BackupDto _Pbs = new() { VolId = "pbs-paris:backup/vm/101/2026-11-09T02:00:00Z", Storage = "pbs-paris" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsFileBackup_ShouldBeTrueForAVzdumpFileOnly", IsFileBackup_ShouldBeTrueForAVzdumpFileOnly),
            ("DeleteRefusal_WhenProtected_ShouldRefuseWithTheWayOut", DeleteRefusal_WhenProtected_ShouldRefuseWithTheWayOut),
            ("DeleteRefusal_WhenTheNameIsNotRetyped_ShouldRefuse", DeleteRefusal_WhenTheNameIsNotRetyped_ShouldRefuse),
            ("DeleteRefusal_WhenAPbsBackupOrMissing_ShouldRefuse", DeleteRefusal_WhenAPbsBackupOrMissing_ShouldRefuse),
            ("EditRefusal_WhenTheNoteHasControlCharacters_ShouldRefuse", EditRefusal_WhenTheNoteHasControlCharacters_ShouldRefuse),
            ("Form_ShouldSendTheTrimmedNoteAndProtectionAsZeroOrOne", Form_ShouldSendTheTrimmedNoteAndProtectionAsZeroOrOne),
            ("Remaining_ShouldCountTheOthersOfThisVmAndGiveTheOldest", Remaining_ShouldCountTheOthersOfThisVmAndGiveTheOldest));

        void IsFileBackup_ShouldBeTrueForAVzdumpFileOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupVolumeRules.IsFileBackup(Nas(2)), Is.True);
                Assert.That(BackupVolumeRules.IsFileBackup(_Pbs), Is.False);
            });
        }

        void DeleteRefusal_WhenProtected_ShouldRefuseWithTheWayOut() =>
            Assert.That(BackupVolumeRules.DeleteRefusal(Nas(8, protect: true), "app-demo1", "app-demo1", 101), Is.EqualTo(Messages.BackupVolume_Protected));

        void DeleteRefusal_WhenTheNameIsNotRetyped_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupVolumeRules.DeleteRefusal(Nas(2), "app-demo", "app-demo1", 101), Is.Not.Null);
                Assert.That(BackupVolumeRules.DeleteRefusal(Nas(2), null, "app-demo1", 101), Is.Not.Null);
                Assert.That(BackupVolumeRules.DeleteRefusal(Nas(2), "app-demo1", "app-demo1", 101), Is.Null);
            });
        }

        void DeleteRefusal_WhenAPbsBackupOrMissing_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupVolumeRules.DeleteRefusal(_Pbs, "app-demo1", "app-demo1", 101), Is.EqualTo(Messages.BackupVolume_NotFile));
                Assert.That(BackupVolumeRules.DeleteRefusal(null, "app-demo1", "app-demo1", 101), Is.EqualTo(Messages.BackupVolume_NotFile));
            });
        }

        void EditRefusal_WhenTheNoteHasControlCharacters_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupVolumeRules.EditRefusal(Nas(2), new BackupVolumeRequest { VolId = "x", Notes = "a\u0007b" }), Is.Not.Null);
                Assert.That(BackupVolumeRules.EditRefusal(Nas(2), new BackupVolumeRequest { VolId = "x", Notes = "Avant la mise à jour du proxy" }), Is.Null);
                Assert.That(BackupVolumeRules.EditRefusal(_Pbs, new BackupVolumeRequest { VolId = "x" }), Is.EqualTo(Messages.BackupVolume_NotFile));
            });
        }

        void Form_ShouldSendTheTrimmedNoteAndProtectionAsZeroOrOne()
        {
            var form = BackupVolumeRules.Form(new BackupVolumeRequest { VolId = "x", Notes = "  note ", Protected = true });
            var cleared = BackupVolumeRules.Form(new BackupVolumeRequest { VolId = "x" });
            Assert.Multiple(() =>
            {
                Assert.That(form["notes"], Is.EqualTo("note"));
                Assert.That(form["protected"], Is.EqualTo("1"));
                Assert.That(cleared["notes"], Is.Empty, "note vide : retirée dans Proxmox");
                Assert.That(cleared["protected"], Is.EqualTo("0"));
            });
        }

        void Remaining_ShouldCountTheOthersOfThisVmAndGiveTheOldest()
        {
            var all = new[] { Nas(1), Nas(2), Nas(8), Nas(9), Nas(1, earlier: true) with { VolId = "old" } };
            var (count, oldest) = BackupVolumeRules.Remaining(all, Nas(2).VolId);
            var (none, noDate) = BackupVolumeRules.Remaining([Nas(2)], Nas(2).VolId);
            Assert.Multiple(() =>
            {
                Assert.That(count, Is.EqualTo(3), "celles d'une ancienne VM de même n° ne comptent pas");
                Assert.That(oldest, Is.EqualTo(Nas(1).Created));
                Assert.That(none, Is.Zero);
                Assert.That(noDate, Is.Null);
            });
        }
    }
}
