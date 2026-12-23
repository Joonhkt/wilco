using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Task timeline per node: period, window, ticks, bars in lanes, operation frames, groups per datacenter.</summary>
[TestFixture]
public sealed class TaskTimelineTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 9, 15, 0, TimeSpan.Zero);

    [Test]
    public void Ticks_WhenDstChange_ShouldStayOnRoundHours()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");
        // Back to winter time: the window starts at midnight (+02:00) and moves to +01:00 at 03:00.
        var start = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(2));
        var ticks = TaskTimeline.Ticks(new TimelineWindow(start, start.AddHours(24)), zone);

        Assert.Multiple(() =>
        {
            Assert.That(ticks, Is.Not.Empty);
            Assert.That(ticks.Select(t => TimeZoneInfo.ConvertTime(t.At, zone)).All(t => t.Minute == 0 && t.Hour % 3 == 0), Is.True,
                "heures rondes locales : " + string.Join(" ", ticks.Select(t => TimeZoneInfo.ConvertTime(t.At, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))));
            Assert.That(ticks.Select(t => t.At.Offset), Is.EqualTo(ticks.Select(t => zone.GetUtcOffset(t.At))), "chaque graduation porte le décalage de son jour");
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Jobs_ShouldSpanFromTheJobStartToNowWhileItRuns", Jobs_ShouldSpanFromTheJobStartToNowWhileItRuns),
            ("Layout_WhenTasksOverlap_ShouldPutThemInSeparateLanes", Layout_WhenTasksOverlap_ShouldPutThemInSeparateLanes),
            ("Groups_ShouldGroupByDatacenterThenNodeInNameOrder", Groups_ShouldGroupByDatacenterThenNodeInNameOrder),
            ("Layout_ShouldKeepAVisibleWidthAndDropTasksOutsideTheWindow", Layout_ShouldKeepAVisibleWidthAndDropTasksOutsideTheWindow),
            ("Window_ShouldEndATwelfthOfThePeriodAfterNow", Window_ShouldEndATwelfthOfThePeriodAfterNow),
            ("Ticks_ShouldUseARoundStepAlignedOnTheLocalHour", Ticks_ShouldUseARoundStepAlignedOnTheLocalHour),
            ("""Ticks_ShouldKeepAtMostEightTicks ("1h", 10)""", () => Ticks_ShouldKeepAtMostEightTicks("1h", 10)),
            ("""Ticks_ShouldKeepAtMostEightTicks ("24h", 240)""", () => Ticks_ShouldKeepAtMostEightTicks("24h", 240)),
            ("Jobs_WhenTheJobEndedBeforeTheWindow_ShouldGiveNothing", Jobs_WhenTheJobEndedBeforeTheWindow_ShouldGiveNothing),
            ("""Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault ("1h", "1h")""", () => Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault("1h", "1h")),
            ("""Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault ("24h", "24h")""", () => Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault("24h", "24h")),
            ("""Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault (null, "6h")""", () => Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault(null, "6h")),
            ("""Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault ("12h", "6h")""", () => Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault("12h", "6h")),
            ("Layout_WhenNothingIsVisible_ShouldStillGiveOneLane", Layout_WhenNothingIsVisible_ShouldStillGiveOneLane));

        void Jobs_ShouldSpanFromTheJobStartToNowWhileItRuns()
        {
            var window = TaskTimeline.Window("6h", _Now);
            var job = new JobDto
            {
                Id = "j1", Tool = "maintenance", Title = "Maintenance de pve-02", DatacenterId = "dc-1", DatacenterName = "Paris DC1", RequestedBy = "am",
                StartedAt = _Now.AddMinutes(-25), State = JobState.Waiting
            };
            TaskDto[] tasks =
            [
                Task("m1", _Now.AddMinutes(-10), _Now.AddMinutes(-9)) with { JobId = "j1" },
                Task("m2", _Now.AddMinutes(-5), null) with { JobId = "j1" },
                Task("x", _Now.AddMinutes(-120), _Now.AddMinutes(-100)) with { JobId = "j2", JobTitle = "Évacuer pve-02" },
                Task("solo", _Now.AddMinutes(-3), null)
            ];

            var spans = TaskTimeline.Jobs(tasks, new Dictionary<string, JobDto> { ["j1"] = job }, window, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(spans.Select(s => s.JobId), Is.EqualTo(new[] { "j2", "j1" }), "par début");
                var known = spans.Single(s => s.JobId == "j1");
                Assert.That(known.Title, Is.EqualTo("Maintenance de pve-02"));
                Assert.That(known.State, Is.EqualTo(JobState.Waiting));
                Assert.That(known.Left, Is.EqualTo(window.Position(job.StartedAt)).Within(1e-9));
                Assert.That(known.Left + known.Width, Is.EqualTo(window.Position(_Now)).Within(1e-9));
                var unknown = spans.Single(s => s.JobId == "j2");
                Assert.That(unknown.Title, Is.EqualTo("Évacuer pve-02"), "titre porté par ses tâches");
                Assert.That(unknown.State, Is.EqualTo(JobState.Ok));
                Assert.That(unknown.Left + unknown.Width, Is.EqualTo(window.Position(_Now.AddMinutes(-100))).Within(1e-9));
            });
        }

        void Layout_WhenTasksOverlap_ShouldPutThemInSeparateLanes()
        {
            var window = TaskTimeline.Window("1h", _Now);
            TaskDto[] tasks =
            [
                Task("a", _Now.AddMinutes(-50), _Now.AddMinutes(-40)),
                Task("b", _Now.AddMinutes(-45), _Now.AddMinutes(-30)),
                Task("c", _Now.AddMinutes(-20), _Now.AddMinutes(-10)),
                Task("d", _Now.AddMinutes(-5), null)
            ];

            var (bars, lanes) = TaskTimeline.Layout(tasks, window, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(lanes, Is.EqualTo(2));
                Assert.That(bars.Single(b => b.Task.Upid == "a").Lane, Is.Zero);
                Assert.That(bars.Single(b => b.Task.Upid == "b").Lane, Is.EqualTo(1), "chevauche a");
                Assert.That(bars.Single(b => b.Task.Upid == "c").Lane, Is.Zero, "a est fini : le premier couloir est libre");
                var running = bars.Single(b => b.Task.Upid == "d");
                Assert.That(running.Left + running.Width, Is.EqualTo(window.Position(_Now)).Within(1e-9), "en cours : jusqu'à maintenant");
            });
        }

        void Groups_ShouldGroupByDatacenterThenNodeInNameOrder()
        {
            TaskDto[] tasks =
            [
                Task("1", _Now.AddMinutes(-5), null) with { DatacenterId = "dc-2", DatacenterName = "Metz", Node = "metz-02" },
                Task("2", _Now.AddMinutes(-5), null) with { DatacenterId = "dc-1", DatacenterName = "Lyon Lab", Node = "pve-lyon-01" },
                Task("3", _Now.AddMinutes(-5), null) with { DatacenterId = "dc-2", DatacenterName = "Metz", Node = "metz-01" },
                Task("4", _Now.AddDays(-2), _Now.AddDays(-2).AddMinutes(1)) with { DatacenterId = "dc-2", DatacenterName = "Metz", Node = "metz-03" }
            ];

            var groups = TaskTimeline.Groups(tasks, new Dictionary<string, JobDto>(), TaskTimeline.Window("1h", _Now), _Now);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "Lyon Lab", "Metz" }));
                Assert.That(groups[1].Rows.Select(r => r.Node), Is.EqualTo(new[] { "metz-01", "metz-02", "metz-03" }), "un nœud sans tâche dans la fenêtre garde sa ligne");
                Assert.That(groups[1].Rows[2].Bars, Is.Empty);
                Assert.That(groups[1].Sample.DatacenterId, Is.EqualTo("dc-2"));
            });
        }

        void Layout_ShouldKeepAVisibleWidthAndDropTasksOutsideTheWindow()
        {
            var window = TaskTimeline.Window("24h", _Now);
            TaskDto[] tasks =
            [
                Task("short", _Now.AddMinutes(-30), _Now.AddMinutes(-30).AddSeconds(1)),
                Task("old", _Now.AddDays(-3), _Now.AddDays(-3).AddMinutes(5))
            ];

            var (bars, lanes) = TaskTimeline.Layout(tasks, window, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(bars.Select(b => b.Task.Upid), Is.EquivalentTo(new[] { "short" }));
                Assert.That(bars[0].Width, Is.EqualTo(TaskTimeline.MinBarWidth));
                Assert.That(lanes, Is.EqualTo(1));
            });
        }

        void Window_ShouldEndATwelfthOfThePeriodAfterNow()
        {
            var window = TaskTimeline.Window("6h", _Now);

            Assert.Multiple(() =>
            {
                Assert.That(window.Start, Is.EqualTo(_Now.AddHours(-6)));
                Assert.That(window.End, Is.EqualTo(_Now.AddMinutes(30)));
                Assert.That(window.Position(_Now), Is.EqualTo(12.0 / 13).Within(1e-9));
                Assert.That(window.Position(_Now.AddDays(-1)), Is.Zero, "bornée");
                Assert.That(window.Position(_Now.AddDays(1)), Is.EqualTo(1));
            });
        }

        void Ticks_ShouldUseARoundStepAlignedOnTheLocalHour()
        {
            var ticks = TaskTimeline.Ticks(TaskTimeline.Window("6h", _Now), TimeZoneInfo.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(ticks.Select(t => t.At.Hour), Is.EqualTo(new[] { 4, 5, 6, 7, 8, 9 }), "toutes les heures, de 03:15 à 09:45");
                Assert.That(ticks.All(t => t.At.Minute == 0), Is.True);
                Assert.That(ticks[0].Position, Is.EqualTo((45.0 / 60) / 6.5).Within(1e-9));
            });
        }

        void Ticks_ShouldKeepAtMostEightTicks(string period, int stepMinutes)
        {
            var ticks = TaskTimeline.Ticks(TaskTimeline.Window(period, _Now), TimeZoneInfo.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(ticks, Has.Count.LessThanOrEqualTo(8).And.Count.GreaterThan(3));
                Assert.That((ticks[1].At - ticks[0].At).TotalMinutes, Is.EqualTo(stepMinutes));
            });
        }

        void Jobs_WhenTheJobEndedBeforeTheWindow_ShouldGiveNothing()
        {
            var window = TaskTimeline.Window("1h", _Now);
            TaskDto[] tasks = [Task("old", _Now.AddHours(-3), _Now.AddHours(-2)) with { JobId = "j1" }];

            Assert.That(TaskTimeline.Jobs(tasks, new Dictionary<string, JobDto>(), window, _Now), Is.Empty);
        }

        void Normalize_WhenThePeriodIsUnknown_ShouldFallBackToTheDefault(string? period, string expected) =>
            Assert.That(TaskTimeline.Normalize(period), Is.EqualTo(expected));

        void Layout_WhenNothingIsVisible_ShouldStillGiveOneLane() =>
            Assert.That(TaskTimeline.Layout([], TaskTimeline.Window("1h", _Now), _Now).Lanes, Is.EqualTo(1));
    }

    private static TaskDto Task(string upid, DateTimeOffset start, DateTimeOffset? end) => new()
    {
        Upid = upid, DatacenterId = "dc-1", DatacenterName = "Paris DC1", Node = "pve-01", Type = "qmigrate", StartedAt = start, EndedAt = end,
        State = end is null ? TaskState.Running : TaskState.Ok
    };
}
