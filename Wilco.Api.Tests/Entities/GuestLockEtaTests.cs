using System.Globalization;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Estimated release time of a locked VM: progress from the log, otherwise usual duration, otherwise nothing.</summary>
[TestFixture]
public sealed class GuestLockEtaTests
{
    private static readonly DateTimeOffset _Start = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Progress_WhenTheLastPercentIsNotAProgress_ShouldKeepTheLastProgress", Progress_WhenTheLastPercentIsNotAProgress_ShouldKeepTheLastProgress),
            ("Text_ShouldGiveTheLocalTimeSoonOrUnknown", Text_ShouldGiveTheLocalTimeSoonOrUnknown),
            ("Progress_ShouldReadTheLastPercentOfTheLog", Progress_ShouldReadTheLastPercentOfTheLog),
            ("Progress_WhenABackupJobMovesToTheNextVm_ShouldStartAgainFromZero", Progress_WhenABackupJobMovesToTheNextVm_ShouldStartAgainFromZero),
            ("Estimate_WhenNoProgress_ShouldUseTheMedianOfPastDurations", Estimate_WhenNoProgress_ShouldUseTheMedianOfPastDurations),
            ("Progress_WhenNoPercent_ShouldBeNull", Progress_WhenNoPercent_ShouldBeNull),
            ("Estimate_WhenProgressKnown_ShouldExtrapolateTheElapsedTime", Estimate_WhenProgressKnown_ShouldExtrapolateTheElapsedTime),
            ("Estimate_WhenNothingKnown_ShouldBeNull", Estimate_WhenNothingKnown_ShouldBeNull),
            ("Estimate_WhenAlreadyOverdue_ShouldNeverBeBeforeNow", Estimate_WhenAlreadyOverdue_ShouldNeverBeBeforeNow));

        void Progress_WhenTheLastPercentIsNotAProgress_ShouldKeepTheLastProgress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockEta.Progress(["INFO:  40% (4.0 GiB of 10.0 GiB) in 20s", "INFO: backup is sparse: 2.00 GiB (20%) total zero data"]),
                    Is.EqualTo(0.4).Within(1e-9), "zones vides, pas l'avancement");
                Assert.That(GuestLockEta.Progress(["INFO: backup was done incrementally, reused 9.80 GiB (98%)"]), Is.Null);
                Assert.That(GuestLockEta.Progress(["progress 45% (read 4.5 GiB of 10.0 GiB)"]), Is.EqualTo(0.45).Within(1e-9), "restauration");
            });
        }

        void Text_ShouldGiveTheLocalTimeSoonOrUnknown()
        {
            var paris = TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");
            Assert.Multiple(() =>
            {
                Assert.That(GuestLockEta.Text(_Start.AddMinutes(35), _Start, paris), Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaAt, "14:35")));
                Assert.That(GuestLockEta.Text(_Start.AddSeconds(30), _Start, paris), Is.EqualTo(Messages.Lock_EtaSoon));
                Assert.That(GuestLockEta.Text(null, _Start, paris), Is.EqualTo(Messages.Lock_EtaUnknown));
            });
        }

        void Progress_ShouldReadTheLastPercentOfTheLog() =>
            Assert.That(GuestLockEta.Progress(["INFO: starting new backup job", "INFO:  12% (1.2 GiB of 10.0 GiB) in 5s", null,
                "drive-scsi0: transferred 4.5 GiB of 10.0 GiB (45.00%) in 30s"]), Is.EqualTo(0.45).Within(1e-9));

        void Progress_WhenABackupJobMovesToTheNextVm_ShouldStartAgainFromZero() =>
            Assert.That(GuestLockEta.Progress(["INFO: Starting Backup of VM 100 (qemu)", "INFO: 100% (10.0 GiB of 10.0 GiB) in 60s",
                "INFO: Finished Backup of VM 100 (00:01:00)", "INFO: Starting Backup of VM 101 (qemu)", "INFO: creating archive"]), Is.Null);

        void Estimate_WhenNoProgress_ShouldUseTheMedianOfPastDurations() =>
            Assert.That(GuestLockEta.Estimate(_Start, _Start.AddMinutes(1), null,
                [TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(12)]), Is.EqualTo(_Start.AddMinutes(12)));

        void Progress_WhenNoPercent_ShouldBeNull() =>
            Assert.That(GuestLockEta.Progress(["INFO: starting new backup job", "INFO: creating archive"]), Is.Null);

        void Estimate_WhenProgressKnown_ShouldExtrapolateTheElapsedTime() =>
            Assert.That(GuestLockEta.Estimate(_Start, _Start.AddMinutes(10), 0.25, [TimeSpan.FromHours(3)]), Is.EqualTo(_Start.AddMinutes(40)));

        void Estimate_WhenNothingKnown_ShouldBeNull() =>
            Assert.That(GuestLockEta.Estimate(_Start, _Start.AddMinutes(1), null, []), Is.Null);

        void Estimate_WhenAlreadyOverdue_ShouldNeverBeBeforeNow() =>
            Assert.That(GuestLockEta.Estimate(_Start, _Start.AddHours(1), null, [TimeSpan.FromMinutes(10)]), Is.EqualTo(_Start.AddHours(1)));
    }

    [Test]
    public void EcheanceDuLendemainDitLeJour()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");
        // 12:00 UTC = 14:00 local: +22 h = 12:00 the next day; +3 h = 17:00 the same day.
        var tomorrow = GuestLockEta.Text(_Start.AddHours(22), _Start, zone);
        var sameDay = GuestLockEta.Text(_Start.AddHours(3), _Start, zone);
        var later = GuestLockEta.Text(_Start.AddHours(70), _Start, zone);
        Assert.Multiple(() =>
        {
            Assert.That(tomorrow, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaTomorrow, "12:00")));
            Assert.That(sameDay, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Lock_EtaAt, "17:00")));
            Assert.That(later, Does.Contain(new DateTime(2026, 10, 20).ToString("m", CultureInfo.CurrentCulture)).And.Contain("12:00"), "au-delà de demain : la date, dans la langue");
        });
    }
}
