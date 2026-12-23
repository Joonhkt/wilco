using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Collapsed My tasks shows the row that arrives and the one that finishes: blue, then green, yellow or red, without extra noise.</summary>
[TestFixture]
public sealed class TaskTrayAlertsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly TrayAlertDelays _Delays = new(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("EmptiesOnExpire_WhenAnotherLineStaysAfterTheExpiredOne_ShouldNotSendTheWholeBubbleBackToItsPill", EmptiesOnExpire_WhenAnotherLineStaysAfterTheExpiredOne_ShouldNotSendTheWholeBubbleBackToItsPill),
            ("Update_WhenALineFails_ShouldStayUntilTheClick", Update_WhenALineFails_ShouldStayUntilTheClick),
            ("Visible_ShouldKeepThreeLinesWithTheFailureFirstAndSummariseTheRest", Visible_ShouldKeepThreeLinesWithTheFailureFirstAndSummariseTheRest),
            ("Update_WhenARunningLineEnds_ShouldShowItWithTheToneAndTheDelayOfItsEnd (TaskState.Ok, TrayTone.Success, 4)", () => Update_WhenARunningLineEnds_ShouldShowItWithTheToneAndTheDelayOfItsEnd(TaskState.Ok, TrayTone.Success, 4)),
            ("Update_WhenARunningLineEnds_ShouldShowItWithTheToneAndTheDelayOfItsEnd (TaskState.Warning, TrayTone.Warning, 15)", () => Update_WhenARunningLineEnds_ShouldShowItWithTheToneAndTheDelayOfItsEnd(TaskState.Warning, TrayTone.Warning, 15)),
            ("Update_WhenALineArrives_ShouldShowItInBlueForAShortTimeOnly", Update_WhenALineArrives_ShouldShowItInBlueForAShortTimeOnly),
            ("Update_OnTheFirstCall_ShouldShowNothingForWhatIsAlreadyThere", Update_OnTheFirstCall_ShouldShowNothingForWhatIsAlreadyThere),
            ("Update_WhenTheJobStartsAnotherStep_ShouldDropTheEndItShowed", Update_WhenTheJobStartsAnotherStep_ShouldDropTheEndItShowed),
            ("Hide_ShouldFoldEveryLineButStillShowTheNextEnd", Hide_ShouldFoldEveryLineButStillShowTheNextEnd),
            ("Ignore_ShouldDropTheLineAndNeverShowThatOperationAgain", Ignore_ShouldDropTheLineAndNeverShowThatOperationAgain),
            ("Update_WhenTheEntryLeavesTheTray_ShouldDropItsLine", Update_WhenTheEntryLeavesTheTray_ShouldDropItsLine),
            ("EmptiesOnExpire_WhenAFailureStaysUntilTheClick_ShouldNeverEmptyBySheerTime", EmptiesOnExpire_WhenAFailureStaysUntilTheClick_ShouldNeverEmptyBySheerTime),
            ("NextExpiry_ShouldBeTheEarliestEndOfALineThatFadesByItself", NextExpiry_ShouldBeTheEarliestEndOfALineThatFadesByItself),
            ("Update_WhenALineIsOldAtItsFirstSight_ShouldStayStill", Update_WhenALineIsOldAtItsFirstSight_ShouldStayStill),
            ("Update_WhenATaskIsAlreadyFinishedAtItsFirstSight_ShouldShowItsEnd", Update_WhenATaskIsAlreadyFinishedAtItsFirstSight_ShouldShowItsEnd),
            ("EndTone_ForAJob_ShouldFollowItsState (JobState.Ok, TrayTone.Success)", () => EndTone_ForAJob_ShouldFollowItsState(JobState.Ok, TrayTone.Success)),
            ("EndTone_ForAJob_ShouldFollowItsState (JobState.Warning, TrayTone.Warning)", () => EndTone_ForAJob_ShouldFollowItsState(JobState.Warning, TrayTone.Warning)),
            ("EndTone_ForAJob_ShouldFollowItsState (JobState.Cancelled, TrayTone.Warning)", () => EndTone_ForAJob_ShouldFollowItsState(JobState.Cancelled, TrayTone.Warning)),
            ("EndTone_ForAJob_ShouldFollowItsState (JobState.Error, TrayTone.Danger)", () => EndTone_ForAJob_ShouldFollowItsState(JobState.Error, TrayTone.Danger)),
            ("EndTone_ForAJob_ShouldFollowItsState (JobState.Interrupted, TrayTone.Danger)", () => EndTone_ForAJob_ShouldFollowItsState(JobState.Interrupted, TrayTone.Danger)));

        void EmptiesOnExpire_WhenAnotherLineStaysAfterTheExpiredOne_ShouldNotSendTheWholeBubbleBackToItsPill()
        {
            // Two operations started 3 s apart, the first one due closed the whole bubble (animation) then the 2nd came out again.
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);
            alerts.Update(Build(Task("u1", TaskState.Running, 0), Task("u2", TaskState.Running, 0)), _Now.AddSeconds(3), _Delays);
            var firstEnd = _Now + TrayAlertDelays.Arrival;

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Alerts, Has.Count.EqualTo(2));
                Assert.That(alerts.EmptiesOnExpire(firstEnd), Is.False, "la ligne qui reste garde la bulle ouverte");
                Assert.That(alerts.EmptiesOnExpire(firstEnd.AddSeconds(3)), Is.True, "la dernière ligne échue : la bulle retourne dans sa pastille");
                Assert.That(new TaskTrayAlerts().EmptiesOnExpire(firstEnd), Is.False, "rien à fermer");
            });
        }

        void Update_WhenALineFails_ShouldStayUntilTheClick()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);

            alerts.Update(Build(Task("u1", TaskState.Error, 0)), _Now.AddSeconds(5), _Delays);

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Danger));
                Assert.That(alerts.Alerts.Single().Until, Is.Null);
                Assert.That(alerts.Expire(_Now.AddDays(1)), Is.False, "rien ne l'efface seul");
                Assert.That(alerts.NextExpiry, Is.Null);
            });
        }

        void Visible_ShouldKeepThreeLinesWithTheFailureFirstAndSummariseTheRest()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("a", TaskState.Running, 0), Task("b", TaskState.Running, 0), Task("c", TaskState.Running, 0), Task("d", TaskState.Running, 0)), _Now, _Delays);
            alerts.Update(Build(Task("a", TaskState.Ok, 0), Task("b", TaskState.Ok, 0), Task("c", TaskState.Ok, 0), Task("d", TaskState.Error, 0)), _Now.AddSeconds(2), _Delays);

            var (shown, more) = TaskTrayAlerts.Visible(alerts.Alerts, TaskTrayAlerts.MaxVisible);

            Assert.Multiple(() =>
            {
                Assert.That(shown, Has.Count.EqualTo(3));
                Assert.That(shown[0].Tone, Is.EqualTo(TrayTone.Danger), "l'échec reste en vue");
                Assert.That(more, Is.EqualTo(1));
            });
        }

        void Update_WhenARunningLineEnds_ShouldShowItWithTheToneAndTheDelayOfItsEnd(TaskState end, TrayTone tone, int seconds)
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);
            var later = _Now.AddSeconds(30);

            alerts.Update(Build(Task("u1", end, 0)), later, _Delays);

            var shown = alerts.Alerts.Single();
            Assert.Multiple(() =>
            {
                Assert.That(shown.Tone, Is.EqualTo(tone));
                Assert.That(shown.Until, Is.EqualTo(later.AddSeconds(seconds)), "le délai est celui du réglage");
            });
        }

        void Update_WhenALineArrives_ShouldShowItInBlueForAShortTimeOnly()
        {
            var alerts = Seeded();

            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Arrival));
                Assert.That(alerts.Alerts.Single().Until, Is.EqualTo(_Now + TrayAlertDelays.Arrival));
                Assert.That(alerts.Expire(_Now + TrayAlertDelays.Arrival), Is.True);
                Assert.That(alerts.Alerts, Is.Empty, "puis le menu se replie sur « N en cours »");
            });
        }

        void Update_OnTheFirstCall_ShouldShowNothingForWhatIsAlreadyThere()
        {
            var alerts = new TaskTrayAlerts();

            Assert.Multiple(() =>
            {
                Assert.That(alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays), Is.False);
                Assert.That(alerts.Alerts, Is.Empty, "page ouverte avec une tâche en cours : rien ne bouge");
            });
        }

        void Update_WhenTheJobStartsAnotherStep_ShouldDropTheEndItShowed()
        {
            var alerts = Seeded();
            alerts.Update([new TaskTrayEntry("j1", Job("j1", JobState.Running), "Job", [])], _Now, _Delays);
            alerts.Update([new TaskTrayEntry("j1", Job("j1", JobState.Ok), "Job", [])], _Now.AddSeconds(1), _Delays);
            Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Success));

            alerts.Update([new TaskTrayEntry("j1", Job("j1", JobState.Running), "Job", [])], _Now.AddSeconds(2), _Delays);

            Assert.That(alerts.Alerts, Is.Empty);
        }

        void Hide_ShouldFoldEveryLineButStillShowTheNextEnd()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);

            Assert.That(alerts.Hide(), Is.True);
            alerts.Update(Build(Task("u1", TaskState.Ok, 0)), _Now.AddSeconds(5), _Delays);

            Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Success), "masquer replie, il n'ignore pas");
        }

        void Ignore_ShouldDropTheLineAndNeverShowThatOperationAgain()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);

            alerts.Ignore("tache:u1");
            alerts.Update(Build(Task("u1", TaskState.Error, 0)), _Now.AddSeconds(5), _Delays);

            Assert.That(alerts.Alerts, Is.Empty, "ignorée : ni arrivée ni fin");
        }

        void Update_WhenTheEntryLeavesTheTray_ShouldDropItsLine()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);

            Assert.That(alerts.Update([], _Now.AddSeconds(1), _Delays), Is.True);
            Assert.That(alerts.Alerts, Is.Empty);
        }

        void EmptiesOnExpire_WhenAFailureStaysUntilTheClick_ShouldNeverEmptyBySheerTime()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("u1", TaskState.Running, 0)), _Now, _Delays);
            alerts.Update(Build(Task("u1", TaskState.Error, 0)), _Now.AddSeconds(2), _Delays);

            Assert.That(alerts.EmptiesOnExpire(_Now.AddHours(1)), Is.False, "rouge : jusqu'au clic sur Masquer");
        }

        void NextExpiry_ShouldBeTheEarliestEndOfALineThatFadesByItself()
        {
            var alerts = Seeded();
            alerts.Update(Build(Task("a", TaskState.Running, 0), Task("b", TaskState.Running, 0)), _Now, _Delays);
            alerts.Update(Build(Task("a", TaskState.Warning, 0), Task("b", TaskState.Ok, 0)), _Now.AddSeconds(1), _Delays);

            Assert.That(alerts.NextExpiry, Is.EqualTo(_Now.AddSeconds(5)));
        }

        void Update_WhenALineIsOldAtItsFirstSight_ShouldStayStill()
        {
            var alerts = Seeded();

            alerts.Update(Build(Task("old", TaskState.Running, -10)), _Now, _Delays);

            Assert.That(alerts.Alerts, Is.Empty, "reprise après une coupure : pas d'arrivée");
        }

        void Update_WhenATaskIsAlreadyFinishedAtItsFirstSight_ShouldShowItsEnd()
        {
            var alerts = Seeded();

            alerts.Update(Build(Task("fast", TaskState.Ok, 0)), _Now, _Delays);

            Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Success), "tâche si courte qu'elle arrive finie");
        }

        void EndTone_ForAJob_ShouldFollowItsState(JobState state, TrayTone expected) =>
            Assert.That(TaskTrayAlerts.EndTone(new TaskTrayEntry("j1", Job("j1", state), "Job", [])), Is.EqualTo(expected));
    }

    private static TaskTrayAlerts Seeded()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);
        return alerts;
    }

    private static IReadOnlyList<TaskTrayEntry> Build(params TaskDto[] tasks) => TaskTrayGroups.Build(tasks, []);

    private static TaskDto Task(string upid, TaskState state, int minutes) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-node-01", Type = "qmigrate", StartedAt = _Now.AddMinutes(minutes), State = state,
        EndedAt = state == TaskState.Running ? null : _Now.AddMinutes(minutes).AddSeconds(2)
    };

    private static JobDto Job(string id, JobState state) => new()
    {
        Id = id, Tool = ToolIds.Evacuate, Title = "Job " + id, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Now, State = state, EndedAt = state is JobState.Running or JobState.Waiting ? null : _Now.AddMinutes(1)
    };
}
