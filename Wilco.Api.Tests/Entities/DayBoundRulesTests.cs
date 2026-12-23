using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Day bounds in a time zone: the offset is that of the target date, not today's (23 h and 25 h days, skipped midnight).</summary>
[TestFixture]
public sealed class DayBoundRulesTests
{
    private static readonly TimeZoneInfo _Paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
    private static readonly TimeZoneInfo _Havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");

    // Switch to winter time on 2026-10-25: midnight of the 25th is at +02:00, midnight of the 26th at +01:00.
    [Test]
    public void EndExclusive_WhenToIsTheDstEndDay_ShouldUseTheOffsetOfTheNextMidnight()
    {
        var end = DayBoundRules.EndExclusive(new DateTime(2026, 10, 25), _Paris);

        Assert.That(end, Is.EqualTo(new DateTimeOffset(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(1))));
    }

    [Test]
    public void StartOfDay_WhenTheDayStartsInSummerTime_ShouldUseItsOwnOffset()
    {
        Assert.That(DayBoundRules.StartOfDay(new DateTime(2026, 10, 25, 15, 30, 0), _Paris), Is.EqualTo(new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(2))));
    }

    [Test]
    public void ToBound_WhenDstChangeDay_ShouldBeNextLocalMidnight()
    {
        // Spring: 2026-03-29 lasts 23 h; the "to" bound of the 28th is midnight of the 29th at +01:00.
        Assert.Multiple(() =>
        {
            Assert.That(DayBoundRules.EndExclusive(new DateTime(2026, 3, 28), _Paris), Is.EqualTo(new DateTimeOffset(2026, 3, 29, 0, 0, 0, TimeSpan.FromHours(1))));
            Assert.That(DayBoundRules.EndExclusive(new DateTime(2026, 3, 29), _Paris), Is.EqualTo(new DateTimeOffset(2026, 3, 30, 0, 0, 0, TimeSpan.FromHours(2))));
        });
    }

    // Havana skips midnight on 2026-03-08 (00:00 becomes 01:00): the day starts at 01:00.
    [Test]
    public void StartOfDay_WhenMidnightDoesNotExist_ShouldBeTheFirstValidInstant()
    {
        Assert.That(DayBoundRules.StartOfDay(new DateTime(2026, 3, 8), _Havana), Is.EqualTo(new DateTimeOffset(2026, 3, 8, 1, 0, 0, TimeSpan.FromHours(-4))));
    }

    [Test]
    public void SilenceEnd_WhenDstChangeTonight_ShouldEndAt8Local()
    {
        var now = new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.FromHours(2));

        var end = NotificationEngineRules.SilenceEnd(NotificationSilenceChoice.UntilEight, now, 48, _Paris);

        Assert.That(end, Is.EqualTo(new DateTimeOffset(2026, 10, 25, 8, 0, 0, TimeSpan.FromHours(1))));
    }

    [Test]
    public void SilenceEnd_WhenNoDstChange_ShouldEndAt8Local()
    {
        var now = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.FromHours(1));

        Assert.That(NotificationEngineRules.SilenceEnd(NotificationSilenceChoice.UntilEight, now, 48, _Paris), Is.EqualTo(new DateTimeOffset(2026, 11, 4, 8, 0, 0, TimeSpan.FromHours(1))));
    }

    [Test]
    public void Planned_WhenMidnightIsSkippedByDaylightSaving_ShouldNotThrow()
    {
        var job = new BackupJobDto { Id = "j1", Enabled = true, Schedule = "21:00" };
        var now = new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.FromHours(-4));

        DateTimeOffset? planned = null;
        Assert.DoesNotThrow(() => planned = BackupsReportRules.Planned(job, now, _Havana));

        Assert.That(planned, Is.EqualTo(new DateTimeOffset(2026, 3, 8, 21, 0, 0, TimeSpan.FromHours(-4))));
    }
}
