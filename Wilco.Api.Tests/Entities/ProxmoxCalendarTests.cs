using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Next occurrence of a Proxmox schedule (calendar event), when GET /cluster/backup does not give "next-run".</summary>
[TestFixture]
public sealed class ProxmoxCalendarTests
{
    private static readonly TimeSpan _Offset = TimeSpan.FromHours(2);
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.CreateCustomTimeZone("test+2", _Offset, "test+2", "test+2");

    /// <summary>Samedi 17/10/2026, 20:08.</summary>
    private static readonly DateTimeOffset _Now = new(2026, 10, 17, 20, 8, 0, _Offset);

    private static DateTimeOffset At(int month, int day, int hour, int minute) => new(2026, month, day, hour, minute, 0, _Offset);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Next_ShouldFindTheFirstOccurrenceAfterNow", Next_ShouldFindTheFirstOccurrenceAfterNow),
            ("Next_WhenTheScheduleIsUnreadable_ShouldReturnNull", Next_WhenTheScheduleIsUnreadable_ShouldReturnNull),
            ("Next_WhenTheDateIsBeyondTheSearchedDays_ShouldReturnNull", Next_WhenTheDateIsBeyondTheSearchedDays_ShouldReturnNull),
            ("Next_WhenTheHourDoesNotExistAtTheSpringChange_ShouldSkipThatDay", Next_WhenTheHourDoesNotExistAtTheSpringChange_ShouldSkipThatDay),
            ("Next_WhenNowIsExactlyAnOccurrence_ShouldTakeTheFollowingOne", Next_WhenNowIsExactlyAnOccurrence_ShouldTakeTheFollowingOne));

        void Next_ShouldFindTheFirstOccurrenceAfterNow()
        {
            (string schedule, int month, int day, int hour, int minute)[] table =
            [
                ("21:00", 10, 17, 21, 0),
                ("sat 03:00", 10, 24, 3, 0),
                ("mon..fri 02:30", 10, 19, 2, 30),
                ("sun", 10, 18, 0, 0),
                ("daily", 10, 18, 0, 0),
                ("weekly", 10, 19, 0, 0),
                ("*/15", 10, 17, 20, 15),
                ("mon..wed 30/10", 10, 19, 0, 30),
                ("mon..fri 8..17,22:0/15", 10, 19, 8, 0),
                ("fri 12..13:5/20", 10, 23, 12, 5),
                ("12,14,16,18,20,22:5", 10, 17, 22, 5),
                ("sat..mon 05:00", 10, 18, 5, 0),
                ("Sat,Sun 1:00", 10, 18, 1, 0),
                ("12:05:30", 10, 18, 12, 5),
            ];
            var fautes = new List<string>();
            foreach (var (schedule, month, day, hour, minute) in table)
                try { Next_ShouldFindTheFirstOccurrenceAfterNowCas(schedule, month, day, hour, minute); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({schedule}, {month}, {day}, {hour}, {minute}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Next_WhenTheScheduleIsUnreadable_ShouldReturnNull()
        {
            string?[] table =
            [
                null,
                "",
                "funday 03:00",
                "25:00",
                "03:61",
                "abc",
                "sat 03:00 extra",
                "*-13-01",
                "0/0",
            ];
            var fautes = new List<string>();
            foreach (var schedule in table)
                try { Next_WhenTheScheduleIsUnreadable_ShouldReturnNullCas(schedule); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"{schedule} : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Next_WhenTheDateIsBeyondTheSearchedDays_ShouldReturnNull()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxCalendar.Next("*-01 02:00", _Now, _Zone, 7), Is.Null, "1er novembre : 15 jours plus loin");
                Assert.That(ProxmoxCalendar.Next("*-01 02:00", _Now, _Zone, 31), Is.EqualTo(At(11, 1, 2, 0)));
                Assert.That(ProxmoxCalendar.Next("monthly", _Now, _Zone, 31), Is.EqualTo(At(11, 1, 0, 0)));
                Assert.That(ProxmoxCalendar.Next("sat *-1..7 15:00", _Now, _Zone, 31), Is.EqualTo(At(11, 7, 15, 0)), "premier samedi du mois");
                Assert.That(ProxmoxCalendar.Next("2026-10-21", _Now, _Zone, 7), Is.EqualTo(At(10, 21, 0, 0)));
                Assert.That(ProxmoxCalendar.Next("2025-10-21", _Now, _Zone, 7), Is.Null, "date passée");
            });
        }

        void Next_WhenTheHourDoesNotExistAtTheSpringChange_ShouldSkipThatDay()
        {
            var paris = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Romance Standard Time" : "Europe/Paris");
            var before = new DateTimeOffset(2027, 3, 27, 12, 0, 0, TimeSpan.FromHours(1));

            Assert.That(ProxmoxCalendar.Next("02:30", before, paris, 7), Is.EqualTo(new DateTimeOffset(2027, 3, 29, 2, 30, 0, TimeSpan.FromHours(2))),
                "02:30 n'existe pas le 28/03 (passage à l'heure d'été)");
        }

        void Next_WhenNowIsExactlyAnOccurrence_ShouldTakeTheFollowingOne() =>
            Assert.That(ProxmoxCalendar.Next("21:00", At(10, 17, 21, 0), _Zone, 7), Is.EqualTo(At(10, 18, 21, 0)));
    }

    private static void Next_ShouldFindTheFirstOccurrenceAfterNowCas(string schedule, int month, int day, int hour, int minute) =>
        Assert.That(ProxmoxCalendar.Next(schedule, _Now, _Zone, 7), Is.EqualTo(At(month, day, hour, minute)));

    private static void Next_WhenTheScheduleIsUnreadable_ShouldReturnNullCas(string? schedule) =>
        Assert.That(ProxmoxCalendar.Next(schedule, _Now, _Zone, 7), Is.Null);
}
