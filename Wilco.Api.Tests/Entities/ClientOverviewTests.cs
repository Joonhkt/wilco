using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientOverviewTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    private static ClientVmDto Vm(bool expected = true, ClientBackupDto? backup = null) =>
        new() { VmId = 5030, Name = "delta-app-01", Status = expected ? "running" : "stopped", BackupExpected = expected, LastBackup = backup };

    private static ClientBackupDto Backup(double daysAgo, long? size = 24L << 30) =>
        new() { At = _Now.AddDays(-daysAgo), Storage = "pbs", SizeBytes = size };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Backup_WhenRecent_ShouldFillByAgeOverThresholdInGreen", Backup_WhenRecent_ShouldFillByAgeOverThresholdInGreen),
            ("Backup_WhenNotExpected_ShouldShowAnEmptyTrackEvenWithABackup", Backup_WhenNotExpected_ShouldShowAnEmptyTrackEvenWithABackup),
            ("Backup_WhenOlderThanThreshold_ShouldBeFullAndOrange", Backup_WhenOlderThanThreshold_ShouldBeFullAndOrange),
            ("Backup_WhenMissing_ShouldBeFullAndRed", Backup_WhenMissing_ShouldBeFullAndRed),
            ("Backup_WhenBackupsAreUnreadable_ShouldSayUnknownNeverMissing", Backup_WhenBackupsAreUnreadable_ShouldSayUnknownNeverMissing),
            ("ContactLine_WhenContactHasSeveralLines_ShouldKeepTheFirstNonEmptyOne", ContactLine_WhenContactHasSeveralLines_ShouldKeepTheFirstNonEmptyOne),
            ("AvatarIndex_WhenSameNameComesBack_ShouldKeepItsColor", AvatarIndex_WhenSameNameComesBack_ShouldKeepItsColor),
            ("Backup_WhenTakenToday_ShouldKeepAVisibleFill", Backup_WhenTakenToday_ShouldKeepAVisibleFill),
            ("ShortWhen_WhenTaskIsFromToday_ShouldGiveTheTimeElseTheDay", ShortWhen_WhenTaskIsFromToday_ShouldGiveTheTimeElseTheDay),
            ("Alerts_WhenCounted_ShouldAgreeInNumber", Alerts_WhenCounted_ShouldAgreeInNumber),
            ("Backup_WhenItMatchesTheClientAlerts_ShouldAgreeOnOldBackups", Backup_WhenItMatchesTheClientAlerts_ShouldAgreeOnOldBackups),
            ("Monitor_WhenStatusIsGiven_ShouldGiveItsTone (UptimeStatus.Up, ClientTone.Ok)", () => Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus.Up, ClientTone.Ok)),
            ("Monitor_WhenStatusIsGiven_ShouldGiveItsTone (UptimeStatus.Down, ClientTone.Critical)", () => Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus.Down, ClientTone.Critical)),
            ("Monitor_WhenStatusIsGiven_ShouldGiveItsTone (UptimeStatus.Pending, ClientTone.Warning)", () => Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus.Pending, ClientTone.Warning)),
            ("Monitor_WhenStatusIsGiven_ShouldGiveItsTone (UptimeStatus.Maintenance, ClientTone.Muted)", () => Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus.Maintenance, ClientTone.Muted)),
            ("Monitor_WhenStatusIsGiven_ShouldGiveItsTone (UptimeStatus.Unknown, ClientTone.Muted)", () => Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus.Unknown, ClientTone.Muted)));

        // ------------------------------------------------------------------------------------------- Sauvegardes
        void Backup_WhenRecent_ShouldFillByAgeOverThresholdInGreen()
        {
            var gauge = ClientOverview.Backup(Vm(backup: Backup(1)), backupsKnown: true, maxAgeDays: 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.EqualTo(1.0 / 7).Within(1e-9));
                Assert.That(gauge.Tone, Is.EqualTo(ClientTone.Ok));
                Assert.That(gauge.Label, Is.EqualTo("1 jour"));
                Assert.That(gauge.Title, Does.Contain("pbs").And.Contain("24,0 Go"));
            });
        }

        void Backup_WhenNotExpected_ShouldShowAnEmptyTrackEvenWithABackup()
        {
            var gauge = ClientOverview.Backup(Vm(expected: false, backup: Backup(30)), true, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.Null);
                Assert.That(gauge.Tone, Is.EqualTo(ClientTone.Muted));
                Assert.That(gauge.Label, Is.EqualTo("non attendue"));
                Assert.That(gauge.Title, Does.Contain("pbs"), "la dernière sauvegarde reste au survol");
            });
        }

        void Backup_WhenOlderThanThreshold_ShouldBeFullAndOrange()
        {
            var gauge = ClientOverview.Backup(Vm(backup: Backup(9)), true, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.EqualTo(1));
                Assert.That(gauge.Tone, Is.EqualTo(ClientTone.Warning));
                Assert.That(gauge.Label, Is.EqualTo("9 jours"));
            });
        }

        void Backup_WhenMissing_ShouldBeFullAndRed()
        {
            var gauge = ClientOverview.Backup(Vm(), true, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.EqualTo(1));
                Assert.That(gauge.Tone, Is.EqualTo(ClientTone.Critical));
                Assert.That(gauge.Label, Is.EqualTo("aucune"));
            });
        }

        void Backup_WhenBackupsAreUnreadable_ShouldSayUnknownNeverMissing()
        {
            var gauge = ClientOverview.Backup(Vm(), backupsKnown: false, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.Null);
                Assert.That(gauge.Tone, Is.EqualTo(ClientTone.Muted));
                Assert.That(gauge.Label, Is.EqualTo("inconnue"));
            });
        }

        void ContactLine_WhenContactHasSeveralLines_ShouldKeepTheFirstNonEmptyOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOverview.ContactLine("\n  Claire Dubois · DSI \r\n04 65 71 30 30"), Is.EqualTo("Claire Dubois · DSI"));
                Assert.That(ClientOverview.ContactLine("  "), Is.Null);
                Assert.That(ClientOverview.ContactLine(null), Is.Null);
            });
        }

        void AvatarIndex_WhenSameNameComesBack_ShouldKeepItsColor()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOverview.AvatarIndex("sophie"), Is.EqualTo(ClientOverview.AvatarIndex(" Sophie ")));
                Assert.That(new[] { "sophie", "karim", "julie", "amartin", "" }.Select(u => ClientOverview.AvatarIndex(u)), Has.All.InRange(0, 3));
                Assert.That(ClientOverview.AvatarIndex("sophie", 1), Is.Zero);
            });
        }

        void Backup_WhenTakenToday_ShouldKeepAVisibleFill()
        {
            var gauge = ClientOverview.Backup(Vm(backup: Backup(0.01)), true, 7, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(gauge.Fraction, Is.GreaterThan(0));
                Assert.That(gauge.Label, Is.EqualTo("aujourd'hui"));
            });
        }

        void ShortWhen_WhenTaskIsFromToday_ShouldGiveTheTimeElseTheDay()
        {
            var now = new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 5, 12, 0, 0)));

            Assert.Multiple(() =>
            {
                Assert.That(ClientOverview.ShortWhen(now.AddMinutes(-26), now), Is.EqualTo("11:34"));
                Assert.That(ClientOverview.ShortWhen(now.AddDays(-2), now), Is.EqualTo("03/10"));
            });
        }

        // ------------------------------------------------------------------------------------------- Textes courts
        void Alerts_WhenCounted_ShouldAgreeInNumber()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientOverview.Alerts(1), Is.EqualTo("1 alerte"));
                Assert.That(ClientOverview.Alerts(3), Is.EqualTo("3 alertes"));
            });
        }

        void Backup_WhenItMatchesTheClientAlerts_ShouldAgreeOnOldBackups()
        {
            var vms = new[] { Vm(backup: Backup(6.9)), Vm(backup: Backup(7.1)) with { VmId = 5031 } };

            var alerts = ClientRules.Alerts(vms, [], _Now, 7);

            Assert.That(vms.Select(v => ClientOverview.Backup(v, true, 7, _Now).Tone == ClientTone.Warning),
                Is.EqualTo(vms.Select(v => alerts.Any(a => a.VmId == v.VmId && a.Kind == ClientAlertKind.BackupOld))));
        }

        // ------------------------------------------------------------------------------------------- Supervision
        void Monitor_WhenStatusIsGiven_ShouldGiveItsTone(UptimeStatus status, ClientTone tone) =>
            Assert.That(ClientOverview.Monitor(status), Is.EqualTo(tone));

    }
}
