using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"VM deleted" page: is a restore of this number running, has it just failed, or succeeded (the page becomes the VM page again)?</summary>
[TestFixture]
public sealed class GuestGoneRestoreRulesTests
{
    private static readonly DateTimeOffset _Opened = new(2026, 10, 25, 13, 30, 0, TimeSpan.Zero);

    private static TaskDto Restore(string upid, TaskState state = TaskState.Running, string vmId = "100", string dc = "dc1", string type = "qmrestore",
        int startedMinutes = 1, int? endedMinutes = null, string? exit = null) =>
        new()
        {
            Upid = upid, DatacenterId = dc, DatacenterName = "Labo", Node = "pve1", Type = type, TargetId = vmId, State = state, ExitStatus = exit,
            StartedAt = _Opened.AddMinutes(startedMinutes), EndedAt = endedMinutes is { } m ? _Opened.AddMinutes(m) : null
        };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FailedJob_WhenTheLatestRestoreJobFailedAfterOpening_ShouldGiveItsReason", FailedJob_WhenTheLatestRestoreJobFailedAfterOpening_ShouldGiveItsReason),
            ("JustSucceeded_WhenStillRunningFailedOrOlderThanThePage_ShouldReturnNothing", JustSucceeded_WhenStillRunningFailedOrOlderThanThePage_ShouldReturnNothing),
            ("Failed_WhenTheLatestRestoreFailedAfterOpening_ShouldReturnItWithItsReason", Failed_WhenTheLatestRestoreFailedAfterOpening_ShouldReturnItWithItsReason),
            ("Queued_WhenARestoreJobOfThisNumberWaitsItsTurn_ShouldReturnIt", Queued_WhenARestoreJobOfThisNumberWaitsItsTurn_ShouldReturnIt),
            ("JustSucceeded_WhenTheLatestRestoreEndedWell_ShouldReturnItSoThePageBecomesTheSheet", JustSucceeded_WhenTheLatestRestoreEndedWell_ShouldReturnItSoThePageBecomesTheSheet),
            ("Running_WhenARestoreOfThisNumberRuns_ShouldReturnTheMostRecentOne", Running_WhenARestoreOfThisNumberRuns_ShouldReturnTheMostRecentOne),
            ("Failed_WhenAMoreRecentRestoreSucceeded_ShouldReturnNothing", Failed_WhenAMoreRecentRestoreSucceeded_ShouldReturnNothing),
            ("""Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing ("101", "dc1", "qmrestore") : autre n°""", () => Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing("101", "dc1", "qmrestore")),
            ("""Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing ("100", "dc2", "qmrestore") : un n° se répète d'un datacenter à l'autre""", () => Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing("100", "dc2", "qmrestore")),
            ("""Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing ("100", "dc1", "qmstart") : pas une restauration""", () => Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing("100", "dc1", "qmstart")),
            ("Running_WhenItIsAContainerRestore_ShouldAlsoCount", Running_WhenItIsAContainerRestore_ShouldAlsoCount),
            ("Running_WhenTheRestoreIsFinished_ShouldReturnNothing", Running_WhenTheRestoreIsFinished_ShouldReturnNothing),
            ("Failed_WhenItFailedBeforeTheOpening_ShouldReturnNothing", Failed_WhenItFailedBeforeTheOpening_ShouldReturnNothing));

        void FailedJob_WhenTheLatestRestoreJobFailedAfterOpening_ShouldGiveItsReason()
        {
            var failed = GuestGoneRestoreRules.FailedJob([RestoreJob("j", JobState.Error, endedMinutes: 3, failure: "storage 'zfs' is not available")], "dc1", 100, _Opened);

            Assert.That(failed, Is.Not.Null);
            Assert.That(GuestGoneRestoreRules.JobProblem(failed!), Is.EqualTo("storage 'zfs' is not available"));
            Assert.That(GuestGoneRestoreRules.FailedJob([RestoreJob("new", startedMinutes: 5), RestoreJob("old", JobState.Error, endedMinutes: 3)], "dc1", 100, _Opened), Is.Null, "une plus récente tourne");
            Assert.That(GuestGoneRestoreRules.FailedJob([RestoreJob("old", JobState.Error, startedMinutes: -9, endedMinutes: -8)], "dc1", 100, _Opened), Is.Null, "échec d'avant l'ouverture");
        }

        void JustSucceeded_WhenStillRunningFailedOrOlderThanThePage_ShouldReturnNothing()
        {
            Assert.That(GuestGoneRestoreRules.JustSucceeded([Restore("run")], "dc1", 100, _Opened), Is.Null);
            Assert.That(GuestGoneRestoreRules.JustSucceeded([Restore("fail", TaskState.Error, endedMinutes: 3)], "dc1", 100, _Opened), Is.Null);
            Assert.That(GuestGoneRestoreRules.JustSucceeded([Restore("old", TaskState.Ok, startedMinutes: -10, endedMinutes: -9)], "dc1", 100, _Opened), Is.Null);
        }

        void Failed_WhenTheLatestRestoreFailedAfterOpening_ShouldReturnItWithItsReason()
        {
            var failed = GuestGoneRestoreRules.Failed([Restore("t", TaskState.Error, endedMinutes: 3, exit: "storage 'local-lvm' does not exist")], "dc1", 100, _Opened);

            Assert.That(failed, Is.Not.Null);
            Assert.That(TaskDisplay.Problem(failed!), Is.EqualTo("storage 'local-lvm' does not exist"));
        }

        void Queued_WhenARestoreJobOfThisNumberWaitsItsTurn_ShouldReturnIt()
        {
            var jobs = new[] { RestoreJob("queued"), RestoreJob("other-vm", vmId: 101), RestoreJob("other-dc", dc: "dc2"), RestoreJob("other-tool", tool: ToolIds.Clone) };

            Assert.That(GuestGoneRestoreRules.Queued(jobs, "dc1", 100)?.Id, Is.EqualTo("queued"));
            Assert.That(GuestGoneRestoreRules.Queued([RestoreJob("done", JobState.Ok, endedMinutes: 2)], "dc1", 100), Is.Null, "un job fini n'attend plus");
        }

        void JustSucceeded_WhenTheLatestRestoreEndedWell_ShouldReturnItSoThePageBecomesTheSheet()
        {
            Assert.That(GuestGoneRestoreRules.JustSucceeded([Restore("ok", TaskState.Ok, endedMinutes: 3)], "dc1", 100, _Opened)?.Upid, Is.EqualTo("ok"));
            Assert.That(GuestGoneRestoreRules.JustSucceeded([Restore("warn", TaskState.Warning, endedMinutes: 3)], "dc1", 100, _Opened), Is.Not.Null, "des avertissements : la VM est revenue");
        }

        void Running_WhenARestoreOfThisNumberRuns_ShouldReturnTheMostRecentOne()
        {
            var tasks = new[] { Restore("old", startedMinutes: 1), Restore("new", startedMinutes: 2), Restore("other-vm", vmId: "101", startedMinutes: 3) };

            Assert.That(GuestGoneRestoreRules.Running(tasks, "dc1", 100)?.Upid, Is.EqualTo("new"));
        }

        void Failed_WhenAMoreRecentRestoreSucceeded_ShouldReturnNothing()
        {
            var tasks = new[] { Restore("fail", TaskState.Error, startedMinutes: 1, endedMinutes: 2), Restore("ok", TaskState.Ok, startedMinutes: 3, endedMinutes: 4) };

            Assert.That(GuestGoneRestoreRules.Failed(tasks, "dc1", 100, _Opened), Is.Null);
        }

        void Running_WhenTheTaskIsNotAboutThisGuest_ShouldReturnNothing(string vmId, string dc, string type) =>
            Assert.That(GuestGoneRestoreRules.Running([Restore("t", vmId: vmId, dc: dc, type: type)], "dc1", 100), Is.Null);

        void Running_WhenItIsAContainerRestore_ShouldAlsoCount() =>
            Assert.That(GuestGoneRestoreRules.Running([Restore("ct", type: "vzrestore")], "dc1", 100)?.Upid, Is.EqualTo("ct"));

        void Running_WhenTheRestoreIsFinished_ShouldReturnNothing() =>
            Assert.That(GuestGoneRestoreRules.Running([Restore("t", TaskState.Ok, endedMinutes: 3)], "dc1", 100), Is.Null);

        void Failed_WhenItFailedBeforeTheOpening_ShouldReturnNothing() =>
            Assert.That(GuestGoneRestoreRules.Failed([Restore("t", TaskState.Error, startedMinutes: -10, endedMinutes: -9)], "dc1", 100, _Opened), Is.Null);
    }

    private static JobDto RestoreJob(string id, JobState state = JobState.Running, string dc = "dc1", int vmId = 100, string tool = ToolIds.GuestRestore, int startedMinutes = 1,
        int? endedMinutes = null, string? failure = null) =>
        new()
        {
            Id = id, Tool = tool, Title = "Restauration de pbs vers la nouvelle VM 100", DatacenterId = dc, DatacenterName = "Labo", RequestedBy = "admin", State = state,
            Origin = AppLinks.Guest(dc, vmId), StartedAt = _Opened.AddMinutes(startedMinutes), EndedAt = endedMinutes is { } m ? _Opened.AddMinutes(m) : null,
            Steps = failure is null ? [] : [new JobStepDto { Index = 0, Label = "Restauration", State = JobState.Error, Message = failure }]
        };
}
