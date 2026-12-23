using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class DurationsTests
{
    private static readonly (int seconds, string expected)[] Format_ShouldWriteOneWayWhateverTheSizeCases =
    [
        (-30, "0 s"),
        (5, "5 s"),
        (45, "45 s"),
        (192, "3 min"),
        (750, "12 min"),
        (3900, "1h05"),
        (3600, "1h"),
        (7200, "2h"),
        (86400, "1j"),
        (172800, "2j"),
        (90000, "1j 1h"),
        (183840, "2j 3h04"),
        (86460, "1j 0h01"),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Format_ShouldWriteOneWayWhateverTheSize", Format_ShouldWriteOneWayWhateverTheSize),
            ("CalendarDays_WhenTheDayChangesInTheZone_ShouldCountCalendarDays", CalendarDays_WhenTheDayChangesInTheZone_ShouldCountCalendarDays));

        void Format_ShouldWriteOneWayWhateverTheSize()
        {
            var fautes = new List<string>();
            foreach (var (seconds, expected) in Format_ShouldWriteOneWayWhateverTheSizeCases)
            {
                try { Check(seconds, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({seconds}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(int seconds, string expected)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(Durations.Format(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));
                    Assert.That(Durations.Format((long)seconds), Is.EqualTo(expected));
                });
            }
        }

        void CalendarDays_WhenTheDayChangesInTheZone_ShouldCountCalendarDays()
        {
            var paris = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
            var now = new DateTimeOffset(2026, 10, 23, 0, 30, 0, TimeSpan.FromHours(2));
            Assert.Multiple(() =>
            {
                Assert.That(RelativeTime.CalendarDays(now.AddMinutes(-40), now, paris), Is.EqualTo(1), "23:50 la veille");
                Assert.That(RelativeTime.CalendarDays(now.AddMinutes(-20), now, paris), Is.Zero);
                Assert.That(RelativeTime.CalendarDays(now.AddDays(-3), now, paris), Is.EqualTo(3));
                Assert.That(RelativeTime.CalendarDays(now.AddDays(1), now, paris), Is.EqualTo(-1));
            });
        }
    }
}
