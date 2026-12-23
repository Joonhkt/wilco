using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     An action that is part of a global action (a maintenance) does not pop one window per migration, only one in all:
///     a job step raises no line; the job raises one, at its end.
/// </summary>
[TestFixture]
public sealed class PopRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 7, 10, 0, 0, TimeSpan.Zero);
    private static readonly TrayAlertDelays _Delays = new(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));

    [Test]
    public void RaisesPop_ForAStepOfAJob_ShouldBeFalse() => Assert.That(PopRules.RaisesPop(Step("u1", "j1", TaskState.Running)), Is.False);

    [Test]
    public void RaisesPop_ForAStandaloneTask_ShouldBeTrue() => Assert.That(PopRules.RaisesPop(Step("u1", null, TaskState.Running)), Is.True);

    [Test]
    public void RaisesPop_ForTheStepsOfAnUnknownJob_ShouldBeFalse()
    {
        var entries = TaskTrayGroups.Build([Step("u1", "j1", TaskState.Running)], []);

        Assert.That(PopRules.RaisesPop(entries.Single()), Is.False);
    }

    [Test]
    public void Update_WhenTenStepsOfAKnownJobStartAndEnd_ShouldRaiseOneArrivalThenOneEnd()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);
        var raised = new List<(TrayTone Tone, string Key)>();

        // One VM migrated after the other: the job line arrives once, its steps do nothing more.
        for (var i = 0; i < 10; i++)
        {
            var at = _Now.AddSeconds(i * 3);
            var step = Step("u" + i, "j1", TaskState.Running, at);
            alerts.Update(TaskTrayGroups.Build([step], [Job(JobState.Running)]), at, _Delays);
            Note(alerts, raised);
            alerts.Update(TaskTrayGroups.Build([step with { State = TaskState.Ok, EndedAt = at.AddSeconds(2) }], [Job(JobState.Running)]), at.AddSeconds(2), _Delays);
            Note(alerts, raised);
        }

        alerts.Update(TaskTrayGroups.Build([Step("u9", "j1", TaskState.Ok, _Now.AddSeconds(27))], [Job(JobState.Ok)]), _Now.AddSeconds(40), _Delays);
        Note(alerts, raised);

        Assert.Multiple(() =>
        {
            Assert.That(raised.Select(r => r.Key).Distinct(), Is.EqualTo(new[] { "job:j1" }), "jamais une ligne par étape");
            Assert.That(raised.Count(r => r.Tone == TrayTone.Arrival), Is.EqualTo(1), "une arrivée");
            Assert.That(raised.Count(r => r.Tone == TrayTone.Success), Is.EqualTo(1), "une fin");
        });
    }

    [Test]
    public void Update_WhenAStepOfAJobUnknownToThePageFailsAndEnds_ShouldRaiseNothingUntilTheJobIsKnown()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);

        alerts.Update(TaskTrayGroups.Build([Step("u1", "j1", TaskState.Running)], []), _Now, _Delays);
        alerts.Update(TaskTrayGroups.Build([Step("u1", "j1", TaskState.Error)], []), _Now.AddSeconds(2), _Delays);

        Assert.That(alerts.Alerts, Is.Empty, "l'échec d'une étape se voit dans le job, pas dans une ligne de plus");
    }

    [Test]
    public void Update_WhenAStandaloneTaskArrivesAndEnds_ShouldKeepItsLines()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);

        alerts.Update(TaskTrayGroups.Build([Step("u1", null, TaskState.Running)], []), _Now, _Delays);
        Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Arrival));
        alerts.Update(TaskTrayGroups.Build([Step("u1", null, TaskState.Ok)], []), _Now.AddSeconds(3), _Delays);

        Assert.That(alerts.Alerts.Single().Tone, Is.EqualTo(TrayTone.Success));
    }

    [Test]
    public void RaisesPop_ForAPartOfABulkAction_ShouldBeFalse() => Assert.That(PopRules.RaisesPop(Part("u1", TaskState.Running, true, 0)), Is.False);

    [Test]
    public void Build_ForTheTasksOfABulkAction_ShouldMakeOneLineWithItsProgress()
    {
        var entries = TaskTrayGroups.Build([Part("u1", TaskState.Ok, true, 0), Part("u2", TaskState.Running, true, 1), Part("u3", TaskState.Error, true, 2)], []);

        var line = entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(line.IsBulk, Is.True);
            Assert.That(line.Title, Is.EqualTo("Éteindre 12 VM"));
            Assert.That(TaskTrayGroups.Key(line), Is.EqualTo("lot:b1"));
            Assert.That(TaskTrayGroups.Progress(line), Is.EqualTo("2 / 12"), "tant que le lancement dure, le total est celui des VM visées");
            Assert.That(PopRules.RaisesPop(line), Is.True, "la ligne de l'action lève la sienne");
        });
    }

    [Test]
    public void Update_WhenTwelveTasksOfABulkActionStartAndEnd_ShouldRaiseOneArrivalThenOneEndWithTheFailureInside()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);
        var raised = new List<(TrayTone, string)>();
        var tasks = new List<TaskDto>();

        for (var i = 0; i < 12; i++)
        {
            tasks.Add(Part("u" + i, TaskState.Running, true, i));
            alerts.Update(TaskTrayGroups.Build(tasks, []), _Now.AddSeconds(i), _Delays);
            Note(alerts, raised);
            tasks[i] = Part("u" + i, i == 5 ? TaskState.Error : TaskState.Ok, true, i);
            alerts.Update(TaskTrayGroups.Build(tasks, []), _Now.AddSeconds(i).AddMilliseconds(500), _Delays);
            Note(alerts, raised);
        }

        // Launch closed: all tasks go back to "closed", the line finishes once.
        alerts.Update(TaskTrayGroups.Build([.. tasks.Select(t => t with { BulkOpen = false })], []), _Now.AddSeconds(13), _Delays);
        Note(alerts, raised);

        Assert.Multiple(() =>
        {
            Assert.That(raised.Select(r => r.Item2).Distinct(), Is.EqualTo(new[] { "lot:b1" }));
            Assert.That(raised.Count(r => r.Item1 == TrayTone.Arrival), Is.EqualTo(1));
            Assert.That(raised.Count(r => r.Item1 == TrayTone.Danger), Is.EqualTo(1), "une seule fin, en rouge, l'échec dedans");
            Assert.That(raised.Count(r => r.Item1 == TrayTone.Success), Is.EqualTo(0));
        });
    }

    [Test]
    public void FromTasks_ForAFailedBulkAction_ShouldGiveOneBellLineOnlyOnceTheLaunchIsClosed()
    {
        var failed = Part("u1", TaskState.Error, false, 0);
        var ok = Part("u2", TaskState.Ok, false, 1);

        var closed = BellRules.FromTasks([failed, ok, Part("u3", TaskState.Error, false, 2)], _Now.AddHours(-1));
        var open = BellRules.FromTasks([failed with { BulkOpen = true }, ok], _Now.AddHours(-1));

        Assert.Multiple(() =>
        {
            Assert.That(closed, Has.Count.EqualTo(1));
            Assert.That(closed[0].Detail, Does.Contain("2 / 3"));
            Assert.That(open, Is.Empty, "rien avant la fin de l'action");
        });
    }

    private static TaskDto Part(string upid, TaskState state, bool open, int second) => Step(upid, null, state, _Now.AddSeconds(second)) with
    {
        BulkId = "b1", BulkTitle = "Éteindre 12 VM", BulkSize = 12, BulkOpen = open
    };

    private static void Note(TaskTrayAlerts alerts, List<(TrayTone, string)> raised)
    {
        foreach (var alert in alerts.Alerts)
            if (!raised.Contains((alert.Tone, alert.Key)))
                raised.Add((alert.Tone, alert.Key));
    }

    private static TaskDto Step(string upid, string? jobId, TaskState state, DateTimeOffset? at = null) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-node-01", Type = "qmigrate", JobId = jobId, JobTitle = jobId is null ? null : "Maintenance",
        StartedAt = at ?? _Now, State = state, EndedAt = state == TaskState.Running ? null : (at ?? _Now).AddSeconds(2)
    };

    private static JobDto Job(JobState state) => new()
    {
        Id = "j1", Tool = ToolIds.Evacuate, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Now, State = state, EndedAt = state is JobState.Running or JobState.Waiting ? null : _Now.AddMinutes(1)
    };
}
