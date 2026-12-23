using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OperationHidingTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);

    private static TaskDto Task(string upid, string type, TaskState state, string? jobId = null) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pbs-1", Type = type, State = state, StartedAt = _Now,
        EndedAt = state == TaskState.Running ? null : _Now.AddMinutes(5), JobId = jobId
    };

    private static JobDto Job(string id, JobState state, string tool = "maintenance") => new()
    {
        Id = id, Tool = tool, Title = id, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "am", State = state, StartedAt = _Now
    };

    [TestCase("verify")]
    [TestCase("verificationjob")]
    [TestCase("verify_group")]
    [TestCase("verify_snapshot")]
    public void Hides_WhenNoChoiceYet_ShouldHideARunningPbsVerifyTask(string type) =>
        Assert.That(OperationHiding.Default.Hides(Task("u", type, TaskState.Running)), Is.True);

    [Test]
    public void Hides_WhenNoChoiceYet_ShouldKeepOtherTasksVisible() =>
        Assert.That(OperationHiding.Default.Hides(Task("u", "vzdump", TaskState.Running)), Is.False);

    [TestCase(TaskState.Error)]
    [TestCase(TaskState.Warning)]
    [TestCase(TaskState.Ok)]
    public void Hides_WhenTheTaskEnded_ShouldShowItAgain(TaskState state) =>
        Assert.That(OperationHiding.Default.Hides(Task("u", "verify", state)), Is.False);

    [Test]
    public void Effective_WhenThePersonShowsPbsVerifyAgain_ShouldNotHideIt()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.KindKey(OperationHiding.PbsVerifyKind), false)]);
        Assert.Multiple(() =>
        {
            Assert.That(hiding.Hides(Task("u", "verify", TaskState.Running)), Is.False);
            Assert.That(hiding.Kinds, Is.Empty);
        });
    }

    [Test]
    public void Effective_WhenThePersonHidesAKind_ShouldHideEveryRunningTaskOfThatKindOnly()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.KindKey("task:vzdump"), true)]);
        Assert.Multiple(() =>
        {
            Assert.That(hiding.Hides(Task("a", "vzdump", TaskState.Running)), Is.True);
            Assert.That(hiding.Hides(Task("b", "qmstart", TaskState.Running)), Is.False);
            Assert.That(hiding.Kinds, Is.EquivalentTo(new[] { OperationHiding.PbsVerifyKind, "task:vzdump" }));
        });
    }

    [Test]
    public void Hides_WhenOneOperationIsHidden_ShouldHideOnlyThatOneWhileItRuns()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.OneKey("u1"), true)]);
        Assert.Multiple(() =>
        {
            Assert.That(hiding.Hides(Task("u1", "vzdump", TaskState.Running)), Is.True);
            Assert.That(hiding.Hides(Task("u2", "vzdump", TaskState.Running)), Is.False);
            Assert.That(hiding.Hides(Task("u1", "vzdump", TaskState.Error)), Is.False, "un échec n'est jamais masqué");
            Assert.That(hiding.Hides(Job("u1", JobState.Running)), Is.True, "même clé : l'identifiant d'une opération");
            Assert.That(hiding.Hides(Job("u1", JobState.Error)), Is.False);
        });
    }

    [Test]
    public void Filter_WhenAJobIsHidden_ShouldDropItAndItsRunningStepsButKeepOtherWork()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.OneKey("j1"), true)]);
        var tasks = new[] { Task("t1", "qmstart", TaskState.Running, "j1"), Task("t2", "qmstart", TaskState.Running, "j2"), Task("t3", "verify", TaskState.Running) };
        var jobs = new[] { Job("j1", JobState.Running), Job("j2", JobState.Running) };

        var (keptTasks, keptJobs) = hiding.Filter(tasks, jobs);

        Assert.Multiple(() =>
        {
            Assert.That(keptTasks.Select(t => t.Upid), Is.EqualTo(new[] { "t2" }));
            Assert.That(keptJobs.Select(j => j.Id), Is.EqualTo(new[] { "j2" }));
        });
    }

    [Test]
    public void Filter_WhenAHiddenJobHasAFinishedStep_ShouldLeaveNoLineOfTheJob()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.OneKey("j1"), true)]);
        var tasks = new[] { Task("t0", "qmigrate", TaskState.Ok, "j1"), Task("t1", "qmigrate", TaskState.Running, "j1") };
        var jobs = new[] { Job("j1", JobState.Running) };

        var (keptTasks, keptJobs) = hiding.Filter(tasks, jobs);

        Assert.That(TaskTrayGroups.Build(keptTasks, keptJobs).Where(e => e.JobId == "j1"), Is.Empty, "ni le job ni ses étapes finies");
    }

    [Test]
    public void Hides_WhenAHiddenJobWaitsForAPerson_ShouldShowItAgain()
    {
        var hiding = OperationHiding.From([new HiddenOperationRow(OperationHiding.OneKey("j1"), true)]);

        Assert.That(hiding.Hides(Job("j1", JobState.Waiting)), Is.False, "une personne est attendue : la ligne revient");
    }

    [Test]
    public void KindOf_ShouldGroupPbsVerifyTypesAndKeepOtherTypesApart()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OperationHiding.KindOf(Task("u", "verificationjob", TaskState.Running)), Is.EqualTo(OperationHiding.PbsVerifyKind));
            Assert.That(OperationHiding.KindOf(Task("u", "vzdump", TaskState.Running)), Is.EqualTo("task:vzdump"));
        });
    }

    [Test]
    public void From_WhenRowsAreUnknownOrBlank_ShouldIgnoreThem() =>
        Assert.That(OperationHiding.From([new HiddenOperationRow("", true), new HiddenOperationRow("autre:x", true)]).Kinds,
            Is.EquivalentTo(new[] { OperationHiding.PbsVerifyKind }));

    [Test]
    public void Label_ShouldNameTheKindInPlainLanguage() =>
        Assert.That(OperationHiding.Label(OperationHiding.PbsVerifyKind), Is.Not.Empty.And.Not.EqualTo(OperationHiding.PbsVerifyKind));
}

[TestFixture]
public sealed class TaskTrayQuietAlertsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly TrayAlertDelays _Delays = new(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(15));

    private static TaskDto Verify(TaskState state) => new()
    {
        Upid = "u1", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pbs-1", Type = "verify", StartedAt = _Now, State = state,
        EndedAt = state == TaskState.Running ? null : _Now.AddHours(6)
    };

    private static TaskTrayAlerts Seeded()
    {
        var alerts = new TaskTrayAlerts();
        alerts.Update([], _Now, _Delays);
        return alerts;
    }

    private static IReadOnlyList<TaskTrayEntry> Build(TaskState state) => TaskTrayGroups.Build([Verify(state)], []);

    [Test]
    public void Update_WhenAHiddenOperationArrives_ShouldRaiseNoLine()
    {
        var alerts = Seeded();
        var entries = Build(TaskState.Running);
        alerts.Update(entries, _Now, _Delays, new HashSet<string> { TaskTrayGroups.Key(entries[0]) });
        Assert.That(alerts.Alerts, Is.Empty);
    }

    [Test]
    public void Update_WhenAHiddenOperationFails_ShouldRaiseTheRedLineAnyway()
    {
        var alerts = Seeded();
        var running = Build(TaskState.Running);
        alerts.Update(running, _Now, _Delays, new HashSet<string> { TaskTrayGroups.Key(running[0]) });
        alerts.Update(Build(TaskState.Error), _Now.AddHours(6), _Delays);
        Assert.That(alerts.Alerts.Select(a => a.Tone), Is.EqualTo(new[] { TrayTone.Danger }));
    }

    [Test]
    public void Update_WhenAHiddenOperationSucceeds_ShouldStayQuiet()
    {
        var alerts = Seeded();
        var running = Build(TaskState.Running);
        alerts.Update(running, _Now, _Delays, new HashSet<string> { TaskTrayGroups.Key(running[0]) });
        alerts.Update(Build(TaskState.Ok), _Now.AddHours(6), _Delays);
        Assert.That(alerts.Alerts, Is.Empty);
    }
}
