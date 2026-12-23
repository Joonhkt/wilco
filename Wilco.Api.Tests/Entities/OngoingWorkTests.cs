using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class OngoingWorkTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 5, 9, 0, 0, TimeSpan.Zero);

    private static JobDto Job(string id, JobState state, DateTimeOffset started, DateTimeOffset? ended = null, IReadOnlyList<JobPhaseDto>? phases = null,
        IReadOnlyList<JobStepDto>? steps = null) => new()
    {
        Id = id, Tool = "maintenance", Title = id, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "am", State = state,
        StartedAt = started, EndedAt = ended, Phases = phases ?? [], Steps = steps ?? []
    };

    private static TaskDto Task(string upid, TaskState state, DateTimeOffset started, string? jobId = null, string? target = null) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-1", Type = "vzdump", State = state, StartedAt = started,
        EndedAt = state == TaskState.Running ? null : started.AddMinutes(5), JobId = jobId, TargetId = target
    };

    private static JobStepDto Step(int index, JobState state, int phase = 0) => new() { Index = index, Label = $"étape {index}", State = state, Phase = phase };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Items_WhenJobsAndTasksMix_ShouldListOnlyWhatRunsMostRecentFirst", Items_WhenJobsAndTasksMix_ShouldListOnlyWhatRunsMostRecentFirst),
            ("Failures_WhenTasksFailed_ShouldCountProxmoxTasksInErrorEndedInPeriodLikeHealth", Failures_WhenTasksFailed_ShouldCountProxmoxTasksInErrorEndedInPeriodLikeHealth),
            ("FailureCount_WhenTheServerCountedTheWindow_ShouldTakeItInsteadOfTheRecentList", FailureCount_WhenTheServerCountedTheWindow_ShouldTakeItInsteadOfTheRecentList),
            ("Progress_WhenJobHasPhases_ShouldGiveTheRankOfTheCurrentOne", Progress_WhenJobHasPhases_ShouldGiveTheRankOfTheCurrentOne),
            ("TargetName_WhenTargetIsAKnownVmId_ShouldGiveTheVmName", TargetName_WhenTargetIsAKnownVmId_ShouldGiveTheVmName),
            ("Progress_WhenJobHasNoPhase_ShouldCountFinishedSteps", Progress_WhenJobHasNoPhase_ShouldCountFinishedSteps),
            ("Items_WhenABackupReadSessionIsOpen_ShouldNotShowItAsWork", Items_WhenABackupReadSessionIsOpen_ShouldNotShowItAsWork),
            ("FailedTasksLink_ShouldOpenProxmoxTasksFilteredOnErrors", FailedTasksLink_ShouldOpenProxmoxTasksFilteredOnErrors));

        void Items_WhenJobsAndTasksMix_ShouldListOnlyWhatRunsMostRecentFirst()
        {
            var jobs = new[]
            {
                Job("ancien en cours", JobState.Running, _Now.AddHours(-3)),
                Job("récent en cours", JobState.Waiting, _Now.AddMinutes(-10)),
                Job("ok", JobState.Ok, _Now.AddHours(-2), _Now.AddHours(-1)),
                Job("échec", JobState.Error, _Now.AddHours(-5), _Now.AddHours(-4))
            };
            var tasks = new[]
            {
                Task("UPID:sauvegarde", TaskState.Error, _Now.AddHours(-6), target: "105"),
                Task("UPID:étape en cours", TaskState.Running, _Now.AddMinutes(-2), jobId: "ancien en cours"),
                Task("UPID:ok", TaskState.Ok, _Now.AddMinutes(-20)),
                Task("UPID:en cours", TaskState.Running, _Now.AddMinutes(-5))
            };

            var items = OngoingWork.Items(jobs, tasks, 10);

            Assert.Multiple(() =>
            {
                Assert.That(items.Select(i => i.Job?.Id ?? i.Task!.Upid), Is.EqualTo(new[] { "UPID:en cours", "récent en cours", "ancien en cours" }));
                Assert.That(items.Select(i => i.Kind), Is.EqualTo(new[] { OngoingKind.Running, OngoingKind.Waiting, OngoingKind.Running }));
                Assert.That(items.All(i => i.Active), Is.True);
                Assert.That(OngoingWork.Items(jobs, tasks, 2), Has.Count.EqualTo(2));
            });
        }

        void FailureCount_WhenTheServerCountedTheWindow_ShouldTakeItInsteadOfTheRecentList()
        {
            var since = _Now.AddHours(-24);
            // The application's wall counts like the dashboard (server reading, 24 h); the list of latest tasks is only used as a fallback.
            var recent = new[] { Task("a", TaskState.Error, _Now.AddHours(-1)), Task("b", TaskState.Ok, _Now.AddHours(-2)) };
            Assert.Multiple(() =>
            {
                Assert.That(OngoingWork.FailureCount(25, recent, since), Is.EqualTo(25), "12 sur 300 tâches contre 25 en vrai : le relevé du serveur gagne");
                Assert.That(OngoingWork.FailureCount(null, recent, since), Is.EqualTo(1), "sans relevé : la liste des dernières tâches");
            });
        }

        void Failures_WhenTasksFailed_ShouldCountProxmoxTasksInErrorEndedInPeriodLikeHealth()
        {
            // "8 failures in 24 h" on the Dashboard for 4 tasks in error (Health, Proxmox tasks): jobs "with
            // warnings" were counted. A single count: Proxmox tasks in error finished within the period, job steps included.
            var since = _Now.AddHours(-24);
            var tasks = new[]
            {
                Task("UPID:sauvegarde", TaskState.Error, _Now.AddHours(-6), target: "105"),
                Task("UPID:étape", TaskState.Error, _Now.AddMinutes(-30), jobId: "échec"),
                Task("UPID:avertissement", TaskState.Warning, _Now.AddHours(-2)),
                Task("UPID:ok", TaskState.Ok, _Now.AddHours(-2)),
                Task("UPID:finie-dans-la-période", TaskState.Error, since.AddMinutes(-3)),
                Task("UPID:ancienne", TaskState.Error, _Now.AddDays(-2))
            };

            Assert.Multiple(() =>
            {
                Assert.That(OngoingWork.Failures(tasks, since), Is.EqualTo(3), "sauvegarde, étape, finie après le début de la période");
                Assert.That(OngoingWork.Failures([], since), Is.Zero);
            });
        }

        void Progress_WhenJobHasPhases_ShouldGiveTheRankOfTheCurrentOne()
        {
            var phases = Enumerable.Range(0, 6).Select(i => new JobPhaseDto
            {
                Index = i, Label = $"phase {i}", Planned = i <= 2, State = i < 2 ? JobState.Ok : i == 2 ? JobState.Running : JobState.Pending
            }).ToList();
            var job = Job("maintenance", JobState.Running, _Now, phases: phases,
                steps: [Step(0, JobState.Ok, 0), Step(1, JobState.Ok, 1), Step(2, JobState.Running, 2)]);

            var progress = OngoingWork.Progress(job);

            Assert.Multiple(() =>
            {
                Assert.That(progress, Is.EqualTo((3, 6)));
                Assert.That(OngoingWork.Fraction(progress), Is.EqualTo(0.5));
                Assert.That(OngoingWork.Progress(job with { State = JobState.Ok, EndedAt = _Now }), Is.EqualTo((6, 6)), "terminé : tout");
            });
        }

        void TargetName_WhenTargetIsAKnownVmId_ShouldGiveTheVmName()
        {
            var guests = new[]
            {
                new GuestSummary { DatacenterId = "dc1", DatacenterName = "Paris", VmId = 105, Name = "sql-prod-02" },
                new GuestSummary { DatacenterId = "dc2", DatacenterName = "Lyon", VmId = 106, Name = "ailleurs" }
            };

            Assert.Multiple(() =>
            {
                Assert.That(OngoingWork.TargetName(Task("a", TaskState.Error, _Now, target: "105"), guests), Is.EqualTo("sql-prod-02"));
                Assert.That(OngoingWork.TargetName(Task("b", TaskState.Error, _Now, target: "106"), guests), Is.EqualTo("106"), "autre datacenter");
                Assert.That(OngoingWork.TargetName(Task("c", TaskState.Error, _Now, target: "local"), guests), Is.EqualTo("local"));
                Assert.That(OngoingWork.TargetName(Task("d", TaskState.Error, _Now), guests), Is.Null);
            });
        }

        void Progress_WhenJobHasNoPhase_ShouldCountFinishedSteps()
        {
            var job = Job("outil", JobState.Running, _Now, steps: [Step(0, JobState.Ok), Step(1, JobState.Error), Step(2, JobState.Running), Step(3, JobState.Pending)]);

            Assert.Multiple(() =>
            {
                Assert.That(OngoingWork.Progress(job), Is.EqualTo((2, 4)));
                Assert.That(OngoingWork.Fraction((0, 0)), Is.Zero);
            });
        }

        void Items_WhenABackupReadSessionIsOpen_ShouldNotShowItAsWork()
        {
            // "reader de lab:vm/213/…" stayed on the home page for 12 minutes after Files was closed.
            var items = OngoingWork.Items([], [Task("a", TaskState.Running, _Now) with { Type = "reader" }, Task("b", TaskState.Running, _Now.AddMinutes(-1))], 6);

            Assert.That(items.Select(i => i.Task?.Upid), Is.EqualTo(new[] { "b" }));
        }

        void FailedTasksLink_ShouldOpenProxmoxTasksFilteredOnErrors()
        {
            Assert.That(AppLinks.FailedTasks, Is.EqualTo("/tasks?tab=proxmox&state=error"));
        }
    }
}
