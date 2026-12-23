using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Backup column of a datacenter's page: matching of backups and vzdump failures, displayed state.</summary>
[TestFixture]
public sealed class BackupStatusRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Merge_WhenBackupsAndFailuresExist_ShouldGiveOneRowPerVmWithItsLatestFailure", Merge_WhenBackupsAndFailuresExist_ShouldGiveOneRowPerVmWithItsLatestFailure),
            ("State_WhenFailureIsNewerThanLastBackup_ShouldBeFailed", State_WhenFailureIsNewerThanLastBackup_ShouldBeFailed),
            ("State_WhenNoBackup_ShouldDependOnWhetherOneIsExpected", State_WhenNoBackup_ShouldDependOnWhetherOneIsExpected),
            ("State_WhenBackupAges_ShouldFollowTheAgeThresholds", State_WhenBackupAges_ShouldFollowTheAgeThresholds),
            ("""Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified ("pbs-vm", "ok")""", () => Assert.That(Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified("pbs-vm", "ok"), Is.EqualTo(BackupVerification.Ok))),
            ("""Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified ("pbs-vm", "failed")""", () => Assert.That(Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified("pbs-vm", "failed"), Is.EqualTo(BackupVerification.Failed))),
            ("""Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified ("pbs-vm", null)""", () => Assert.That(Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified("pbs-vm", null), Is.EqualTo(BackupVerification.Unverified))),
            ("""Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified ("pbs-ct", "none")""", () => Assert.That(Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified("pbs-ct", "none"), Is.EqualTo(BackupVerification.Unverified))),
            ("""Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified ("vma.zst", null)""", () => Assert.That(Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified("vma.zst", null), Is.EqualTo(BackupVerification.None))));

        void Merge_WhenBackupsAndFailuresExist_ShouldGiveOneRowPerVmWithItsLatestFailure()
        {
            var backups = new Dictionary<int, ClientBackupDto>
            {
                [101] = new() { At = _Now.AddHours(-10), Storage = "pbs", SizeBytes = 42 },
                [999] = new() { At = _Now.AddHours(-1), Storage = "pbs" }
            };
            PbsBackupFailureDto Failure(int vmId, int hoursAgo, string message) =>
                new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Message = message, Time = _Now.AddHours(-hoursAgo) };

            var rows = BackupStatusRules.Merge([101, 102, 101, 103], backups, [Failure(102, 5, "ancien"), Failure(102, 2, "récent")]);

            Assert.Multiple(() =>
            {
                Assert.That(rows.Select(r => r.VmId), Is.EqualTo(new[] { 101, 102, 103 }), "une ligne par VM visible, sans doublon ni VM hors périmètre");
                Assert.That((rows[0].LastBackup, rows[0].Storage, rows[0].SizeBytes, rows[0].LastFailure), Is.EqualTo((_Now.AddHours(-10), "pbs", 42L, (DateTimeOffset?)null)));
                Assert.That((rows[1].LastBackup, rows[1].LastFailure, rows[1].FailureMessage), Is.EqualTo(((DateTimeOffset?)null, _Now.AddHours(-2), "récent")));
                Assert.That((rows[2].LastBackup, rows[2].LastFailure), Is.EqualTo(((DateTimeOffset?)null, (DateTimeOffset?)null)));
            });
        }

        void State_WhenFailureIsNewerThanLastBackup_ShouldBeFailed()
        {
            var status = new GuestBackupStatusDto { VmId = 1, LastBackup = _Now.AddHours(-30), LastFailure = _Now.AddHours(-3) };

            Assert.Multiple(() =>
            {
                Assert.That(BackupStatusRules.State(status, true, _Now, 26, 72), Is.EqualTo(BackupState.Failed));
                Assert.That(BackupStatusRules.State(status with { LastBackup = null }, false, _Now, 26, 72), Is.EqualTo(BackupState.Failed));
                Assert.That(BackupStatusRules.State(status with { LastBackup = _Now.AddHours(-1) }, true, _Now, 26, 72), Is.EqualTo(BackupState.Ok),
                    "une sauvegarde réussie après l'échec l'efface");
            });
        }

        void State_WhenNoBackup_ShouldDependOnWhetherOneIsExpected()
        {
            var status = new GuestBackupStatusDto { VmId = 1 };

            Assert.Multiple(() =>
            {
                Assert.That(BackupStatusRules.State(status, true, _Now, 26, 72), Is.EqualTo(BackupState.Missing));
                Assert.That(BackupStatusRules.State(status, false, _Now, 26, 72), Is.EqualTo(BackupState.NotExpected));
                Assert.That(BackupStatusRules.State(null, true, _Now, 26, 72), Is.EqualTo(BackupState.Unknown), "sauvegardes non lues");
            });
        }

        void State_WhenBackupAges_ShouldFollowTheAgeThresholds()
        {
            GuestBackupStatusDto Aged(int hours) => new() { VmId = 1, LastBackup = _Now.AddHours(-hours) };

            Assert.Multiple(() =>
            {
                Assert.That(BackupStatusRules.State(Aged(25), true, _Now, 26, 72), Is.EqualTo(BackupState.Ok));
                Assert.That(BackupStatusRules.State(Aged(26), true, _Now, 26, 72), Is.EqualTo(BackupState.Old));
                Assert.That(BackupStatusRules.State(Aged(72), true, _Now, 26, 72), Is.EqualTo(BackupState.VeryOld));
            });
        }

        BackupVerification Verification_WhenThePbsGivesAStateOrNone_ShouldNeverCallAnUnverifiedBackupVerified(string format, string? state) =>
            BackupStatusRules.Verification(new BackupDto { VolId = "pbs:backup/vm/5000/2026-10-22T00:55:00Z", Storage = "pbs", Format = format, Verification = state });
    }
}
