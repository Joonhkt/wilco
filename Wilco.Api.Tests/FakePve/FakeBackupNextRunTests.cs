using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Fake PVE: next run of a scheduled backup derived from its schedule ("next: Fri at 06:07" for a Saturday job).</summary>
[TestFixture]
public sealed class FakeBackupNextRunTests
{
    [Test]
    public void NextRun_ShouldFollowTheSchedule()
    {
        var now = new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 23, 12, 0, 0)));

        Assert.Multiple(() =>
        {
            Assert.That(FakePveState.NextRun("sat 01:10", now).DayOfWeek, Is.EqualTo(DayOfWeek.Saturday));
            Assert.That(TimeZoneInfo.ConvertTime(FakePveState.NextRun("sat 01:10", now), TimeZoneInfo.Local).TimeOfDay, Is.EqualTo(new TimeSpan(1, 10, 0)));
            Assert.That(TimeZoneInfo.ConvertTime(FakePveState.NextRun("01:00", now), TimeZoneInfo.Local).Date, Is.EqualTo(new DateTime(2026, 10, 24)), "demain à 1 h");
            Assert.That(FakePveState.NextRun("mon..fri 21:00", now) - now, Is.EqualTo(TimeSpan.FromHours(9)), "ce soir, un vendredi");
            Assert.That(FakePveState.NextRun("*/15", now) - now, Is.EqualTo(TimeSpan.FromHours(6)), "horaire non lu : dans 6 h");
        });
    }
}
