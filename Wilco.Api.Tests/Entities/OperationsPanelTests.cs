using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Header Operations menu: running then latest finished, duplicates between live and reread, links, author.</summary>
[TestFixture]
public sealed class OperationsPanelTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 15, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenTasksOfTheSameTypeStartTogether_ShouldShowOneBulkLine", Build_WhenTasksOfTheSameTypeStartTogether_ShouldShowOneBulkLine),
            ("Fraction_WhenARunningLineIsAJobABulkOrATask_ShouldGiveItsProgressOrNothing", Fraction_WhenARunningLineIsAJobABulkOrATask_ShouldGiveItsProgressOrNothing),
            ("Sub_WhenTheTitleAlreadyNamesTheDatacenter_ShouldShowTheNodeWithoutRepeatingIt", Sub_WhenTheTitleAlreadyNamesTheDatacenter_ShouldShowTheNodeWithoutRepeatingIt),
            ("Failed_ShouldFlagJobsInErrorAndFailedTasks", Failed_ShouldFlagJobsInErrorAndFailedTasks),
            ("Build_ShouldPutRunningOnesFirstThenTheMostRecentlyFinishedUpToTheLimit", Build_ShouldPutRunningOnesFirstThenTheMostRecentlyFinishedUpToTheLimit),
            ("Build_WhenAFinishedJobHasNoVisibleTask_ShouldStillListIt", Build_WhenAFinishedJobHasNoVisibleTask_ShouldStillListIt),
            ("Build_WhenTheSameTaskIsLiveAndReadAgain_ShouldKeepItOnceFinished", Build_WhenTheSameTaskIsLiveAndReadAgain_ShouldKeepItOnceFinished),
            ("Href_ShouldLeadToTheOperationPageOrTheTaskLog", Href_ShouldLeadToTheOperationPageOrTheTaskLog),
            ("Build_WhenBulkWindowIsZero_ShouldKeepEachTaskOnItsOwnLine", Build_WhenBulkWindowIsZero_ShouldKeepEachTaskOnItsOwnLine),
            ("Outside_ShouldKeepOnlyTasksWithoutAuthorOrJobRunningFirstThenNewestUpToTheLimit", Outside_ShouldKeepOnlyTasksWithoutAuthorOrJobRunningFirstThenNewestUpToTheLimit),
            ("IsMine_WhenNoAuthorOrAnotherOne_ShouldNotBeMine", IsMine_WhenNoAuthorOrAnotherOne_ShouldNotBeMine),
            ("IsMine_WhenTheAuthorIsThePersonOrFollowedByThem_ShouldBeMine", IsMine_WhenTheAuthorIsThePersonOrFollowedByThem_ShouldBeMine));

        void Build_WhenTasksOfTheSameTypeStartTogether_ShouldShowOneBulkLine()
        {
            TaskDto[] tasks =
            [
                Task("u1", 0, TaskState.Ok) with { Type = "qmstart", Node = "pve-node-01" },
                Task("u2", 0, TaskState.Error) with { Type = "qmstart", Node = "pve-node-02", StartedAt = _Now.AddSeconds(3) },
                Task("u3", 0, TaskState.Ok) with { Type = "qmstart", StartedAt = _Now.AddSeconds(5) },
                Task("u4", 0, TaskState.Ok) with { Type = "qmstart", StartedAt = _Now.AddMinutes(10) },
                Task("u5", 0, TaskState.Ok) with { Type = "qmshutdown", StartedAt = _Now.AddSeconds(1) }
            ];

            var view = OperationsPanel.Build(tasks, [], 10, TimeSpan.FromSeconds(10));
            var bulk = view.Finished.Single(e => e.Tasks.Count > 1);

            Assert.Multiple(() =>
            {
                Assert.That(view.Finished, Has.Count.EqualTo(3), "3 démarrages ensemble, 1 plus tard, 1 arrêt");
                Assert.That(bulk.Title, Is.EqualTo("Démarrer · 3 VM"));
                Assert.That(bulk.Tasks.Select(t => t.Upid), Is.EquivalentTo(new[] { "u1", "u2", "u3" }));
                Assert.That(OperationsPanel.Failed(bulk), Is.True, "une VM en échec : la ligne est en échec");
                Assert.That(OperationsPanel.Href(bulk), Is.EqualTo("/tasks?tab=proxmox&dc=dc1"));
                Assert.That(OperationsPanel.Sub(bulk, _Now, TimeZoneInfo.Utc), Does.StartWith("Paris · 2 nœuds · "));
            });
        }

        void Fraction_WhenARunningLineIsAJobABulkOrATask_ShouldGiveItsProgressOrNothing()
        {
            var job = Job("j1", JobState.Running, 0) with
            {
                Steps = [new JobStepDto { Index = 0, Label = "a", State = JobState.Ok }, new JobStepDto { Index = 1, Label = "b", State = JobState.Running }]
            };
            var bulk = new TaskTrayEntry(null, null, "Démarrage · 2 VM", [Task("u1", 1, TaskState.Ok), Task("u2", 2, TaskState.Running)]);
            var single = new TaskTrayEntry(null, null, "Migration", [Task("u3", 3, TaskState.Running)]);

            Assert.Multiple(() =>
            {
                Assert.That(OperationsPanel.Fraction(new TaskTrayEntry("j1", job, job.Title, [])), Is.EqualTo(0.5), "1 étape sur 2");
                Assert.That(OperationsPanel.Fraction(bulk), Is.EqualTo(0.5), "1 tâche finie sur 2");
                Assert.That(OperationsPanel.Fraction(single), Is.Null, "tâche seule : barre animée");
                Assert.That(OperationsPanel.Width(0.5), Is.EqualTo("50%"));
                Assert.That(OperationsPanel.Width(null), Is.EqualTo("30%"));
            });
        }

        void Sub_WhenTheTitleAlreadyNamesTheDatacenter_ShouldShowTheNodeWithoutRepeatingIt()
        {
            var task = Task("u1", 0, TaskState.Ok) with { Description = "Paris : snapshot de vm-101" };
            var plain = Task("u2", 0, TaskState.Ok) with { Description = "Snapshot de vm-102" };

            Assert.Multiple(() =>
            {
                Assert.That(OperationsPanel.Sub(new TaskTrayEntry(null, null, task.Description!, [task]), _Now, TimeZoneInfo.Utc),
                    Is.EqualTo("pve-node-01 · 09:01:00"));
                Assert.That(OperationsPanel.Sub(new TaskTrayEntry(null, null, plain.Description!, [plain]), _Now, TimeZoneInfo.Utc),
                    Is.EqualTo("Paris · pve-node-01 · 09:01:00"));
            });
        }

        void Failed_ShouldFlagJobsInErrorAndFailedTasks()
        {
            Assert.Multiple(() =>
            {
                Assert.That(OperationsPanel.Failed(new TaskTrayEntry("j1", Job("j1", JobState.Error, 0), "Job", [])), Is.True);
                Assert.That(OperationsPanel.Failed(new TaskTrayEntry("j2", Job("j2", JobState.Ok, 0), "Job", [])), Is.False);
                Assert.That(OperationsPanel.Failed(new TaskTrayEntry(null, null, "T", [Task("u1", 0, TaskState.Error)])), Is.True);
                Assert.That(OperationsPanel.Failed(new TaskTrayEntry(null, null, "T", [Task("u2", 0, TaskState.Warning)])), Is.False);
            });
        }

        void Build_ShouldPutRunningOnesFirstThenTheMostRecentlyFinishedUpToTheLimit()
        {
            TaskDto[] tasks = [Task("u1", 1, TaskState.Ok), Task("u2", 2, TaskState.Running), Task("u3", 3, TaskState.Error), Task("u4", 4, TaskState.Ok)];

            var view = OperationsPanel.Build(tasks, [Job("j1", JobState.Ok, 0)], 3);

            Assert.Multiple(() =>
            {
                Assert.That(view.Running.Single().Tasks.Single().Upid, Is.EqualTo("u2"));
                Assert.That(view.Finished.Select(e => e.JobId ?? e.Tasks[0].Upid), Is.EqualTo(new[] { "u4", "u3", "u1" }), "les 3 dernières finies");
            });
        }

        void Build_WhenAFinishedJobHasNoVisibleTask_ShouldStillListIt()
        {
            var view = OperationsPanel.Build([], [Job("j1", JobState.Ok, 5), Job("j2", JobState.Running, 0)], 10);

            Assert.Multiple(() =>
            {
                Assert.That(view.Running.Single().JobId, Is.EqualTo("j2"));
                Assert.That(view.Finished.Single().JobId, Is.EqualTo("j1"));
            });
        }

        void Build_WhenTheSameTaskIsLiveAndReadAgain_ShouldKeepItOnceFinished()
        {
            var view = OperationsPanel.Build([Task("u1", 1, TaskState.Running), Task("u1", 1, TaskState.Ok)], [], 10);

            Assert.Multiple(() =>
            {
                Assert.That(view.Running, Is.Empty);
                Assert.That(view.Finished.Single().Tasks.Single().State, Is.EqualTo(TaskState.Ok));
            });
        }

        void Href_ShouldLeadToTheOperationPageOrTheTaskLog()
        {
            var view = OperationsPanel.Build([Task("u1", 1, TaskState.Ok)], [Job("j1", JobState.Ok, 2)], 10);

            Assert.That(view.Finished.Select(OperationsPanel.Href), Is.EquivalentTo(new[] { "/jobs/j1", "/tasks?dc=dc1&upid=u1" }));
        }

        void Build_WhenBulkWindowIsZero_ShouldKeepEachTaskOnItsOwnLine()
        {
            TaskDto[] tasks = [Task("u1", 0, TaskState.Ok) with { Type = "qmstart" }, Task("u2", 0, TaskState.Ok) with { Type = "qmstart" }];

            Assert.That(OperationsPanel.Build(tasks, [], 10).Finished, Has.Count.EqualTo(2));
        }

        void Outside_ShouldKeepOnlyTasksWithoutAuthorOrJobRunningFirstThenNewestUpToTheLimit()
        {
            TaskDto[] tasks =
            [
                Task("old", 1, TaskState.Ok), Task("new", 5, TaskState.Ok), Task("run", 0, TaskState.Running),
                Task("mine", 6, TaskState.Ok) with { RequestedBy = "alice@example.com" }, Task("job", 7, TaskState.Ok) with { JobId = "j1" },
                Task("new", 5, TaskState.Running)
            ];

            var all = OperationsPanel.Outside(tasks, 10);
            var limited = OperationsPanel.Outside(tasks, 2);

            Assert.Multiple(() =>
            {
                // "new" seen live then reread: one row, finished; "run" in progress goes first; "mine" and "job" are not outside the application.
                Assert.That(all.Select(e => e.Tasks.Single().Upid), Is.EqualTo(new[] { "run", "new", "old" }));
                Assert.That(limited, Has.Count.EqualTo(2));
                Assert.That(OperationsPanel.Outside(tasks, 0), Is.Empty);
            });
        }

        // "My tasks" only shows the person's tasks, never all running Proxmox tasks.
        void IsMine_WhenNoAuthorOrAnotherOne_ShouldNotBeMine() =>
            Assert.Multiple(() =>
            {
                Assert.That(OperationsPanel.IsMine(Task("p1", 1, TaskState.Running) with { RequestedBy = null }, "alice@example.com"), Is.False, "lancée par Proxmox");
                Assert.That(OperationsPanel.IsMine(Task("p2", 1, TaskState.Running) with { RequestedBy = "" }, ""), Is.False, "auteur vide");
                Assert.That(OperationsPanel.IsMine(Task("p3", 1, TaskState.Running) with { RequestedBy = "bob@example.com" }, "alice@example.com"), Is.False, "un collègue");
                Assert.That(OperationsPanel.IsMine(Task("p4", 1, TaskState.Running) with { RequestedBy = "alice@example.com" }, null), Is.False, "personne connectée");
            });

        // "Follow" (TaskQueryService.FollowAsync) returns the followed task with the person as author: it stays in My tasks.
        void IsMine_WhenTheAuthorIsThePersonOrFollowedByThem_ShouldBeMine() =>
            Assert.Multiple(() =>
            {
                Assert.That(OperationsPanel.IsMine(Task("m1", 1, TaskState.Running) with { RequestedBy = "alice@example.com" }, "alice@example.com"), Is.True);
                Assert.That(OperationsPanel.IsMine(Task("m2", 1, TaskState.Running) with { RequestedBy = "ALICE@example.com" }, "alice@example.com"), Is.True, "casse ignorée");
            });
    }

    private static JobDto Job(string id, JobState state, int minutes) => new()
    {
        Id = id, Tool = ToolIds.Evacuate, Title = "Job " + id, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Now.AddMinutes(minutes), State = state, EndedAt = state is JobState.Running or JobState.Waiting ? null : _Now.AddMinutes(minutes + 1)
    };

    private static TaskDto Task(string upid, int minutes, TaskState state) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-node-01", Type = "qmigrate", StartedAt = _Now.AddMinutes(minutes),
        EndedAt = state == TaskState.Running ? null : _Now.AddMinutes(minutes + 1), State = state
    };
}
