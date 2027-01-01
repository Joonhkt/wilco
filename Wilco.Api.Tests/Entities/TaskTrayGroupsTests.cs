using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Grouping of the tasks banner: tasks of a job under that job, running job without task, order, link to the VM of a lone task.</summary>
[TestFixture]
public sealed class TaskTrayGroupsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 15, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Reload_WhenATaskFinishedDuringADisconnection_ShouldTakeItsEnd", Reload_WhenATaskFinishedDuringADisconnection_ShouldTakeItsEnd),
            ("Build_ShouldGroupTheTasksOfAJobUnderIt", Build_ShouldGroupTheTasksOfAJobUnderIt),
            ("Outdated_WhenTheEndWasPushedDuringTheReading_ShouldKeepIt", Outdated_WhenTheEndWasPushedDuringTheReading_ShouldKeepIt),
            ("ReloadJobs_WhenAJobFinishedDuringADisconnection_ShouldTakeItsEnd", ReloadJobs_WhenAJobFinishedDuringADisconnection_ShouldTakeItsEnd),
            ("ShownAtLoad_WhenARestartInterruptedAJobLately_ShouldShowItWithTheRunningOnes", ShownAtLoad_WhenARestartInterruptedAJobLately_ShouldShowItWithTheRunningOnes),
            ("Build_WhenAJobRunsWithoutVisibleTask_ShouldStillShowIt", Build_WhenAJobRunsWithoutVisibleTask_ShouldStillShowIt),
            ("AutoCollapses_WhenOpenedByHandAndEverythingIsFinished_ShouldFoldWhateverTheFailuresListed", AutoCollapses_WhenOpenedByHandAndEverythingIsFinished_ShouldFoldWhateverTheFailuresListed),
            ("Build_WhenTheJobIsNotKnown_ShouldUseTheTitleCarriedByItsTasks", Build_WhenTheJobIsNotKnown_ShouldUseTheTitleCarriedByItsTasks),
            ("FailedCount_ShouldCountFinishedLoneTasksInErrorAndFailedJobs", FailedCount_ShouldCountFinishedLoneTasksInErrorAndFailedJobs),
            ("IsStale_WhenARunningStateArrivesAfterTheEnd_ShouldIgnoreIt", IsStale_WhenARunningStateArrivesAfterTheEnd_ShouldIgnoreIt),
            ("Progress_WhenASubTaskIsRunning_ShouldCountItInTheRank", Progress_WhenASubTaskIsRunning_ShouldCountItInTheRank),
            ("Progress_ShouldCountPhasesForAJobInSubTasks", Progress_ShouldCountPhasesForAJobInSubTasks),
            ("Build_ShouldPutFinishedEntriesAfterRunningOnesThenTheMostRecentFirst", Build_ShouldPutFinishedEntriesAfterRunningOnesThenTheMostRecentFirst),
            ("Build_WhenALoneTaskHasNoDescription_ShouldTitleItWithItsFrenchTypeNotTheRawType", Build_WhenALoneTaskHasNoDescription_ShouldTitleItWithItsFrenchTypeNotTheRawType),
            ("Build_WhenARestartInterruptedAJobWithoutTask_ShouldKeepItsLine", Build_WhenARestartInterruptedAJobWithoutTask_ShouldKeepItsLine),
            ("ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill (true, 0, 0, false)", () => ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill(true, 0, 0, false)),
            ("ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill (true, 1, 0, true)", () => ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill(true, 1, 0, true)),
            ("ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill (true, 0, 1, true)", () => ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill(true, 0, 1, true)),
            ("ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill (false, 0, 0, true)", () => ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill(false, 0, 0, true)),
            ("Reload_ShouldAddAtMostTheGivenNumberOfNewTasks", Reload_ShouldAddAtMostTheGivenNumberOfNewTasks),
            ("""GuestId_ShouldKeepOnlyVmIds ("101", 101)""", () => GuestId_ShouldKeepOnlyVmIds("101", 101)),
            ("""GuestId_ShouldKeepOnlyVmIds ("9001", 9001)""", () => GuestId_ShouldKeepOnlyVmIds("9001", 9001)),
            ("GuestId_ShouldKeepOnlyVmIds (null, null)", () => GuestId_ShouldKeepOnlyVmIds(null, null)),
            ("""GuestId_ShouldKeepOnlyVmIds ("", null)""", () => GuestId_ShouldKeepOnlyVmIds("", null)),
            ("""GuestId_ShouldKeepOnlyVmIds ("pve-node-01", null)""", () => GuestId_ShouldKeepOnlyVmIds("pve-node-01", null)),
            ("""GuestId_ShouldKeepOnlyVmIds ("42", null)""", () => GuestId_ShouldKeepOnlyVmIds("42", null)),
            ("""GuestId_ShouldKeepOnlyVmIds ("-101", null)""", () => GuestId_ShouldKeepOnlyVmIds("-101", null)),
            ("GuestId_WhenPbsTask_ShouldGiveNoVmLink", GuestId_WhenPbsTask_ShouldGiveNoVmLink),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (false, -1, true) : premier affichage : replié", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(false, -1, true)),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (false, 1, false) : la dernière tâche finit : reste déplié un moment (repli différé)", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(false, 1, false)),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (true, 0, true) : tâche lancée, bandeau replié : reste replié", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(true, 0, true)),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (true, 1, true) : nouvelle tâche pendant une autre : reste replié", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(true, 1, true)),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (false, 0, false) : déplié à la main sans tâche en cours : reste déplié", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(false, 0, false)),
            ("Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself (true, 2, true) : replié à la main pendant les tâches : reste replié", () => Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(true, 2, true)),
            ("AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold (false, 0, 0, true) : déplié (à la main ou non), tout est fini : se replie", () => AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(false, 0, 0, true)),
            ("AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold (true, 0, 0, false) : déjà replié", () => AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(true, 0, 0, false)),
            ("AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold (false, 1, 0, false) : déplié, une tâche tourne : reste déplié", () => AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(false, 1, 0, false)),
            ("AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold (false, 0, 1, false) : déplié, une action est attendue : reste déplié", () => AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(false, 0, 1, false)),
            ("AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold (true, 2, 1, false) : replié, ça tourne : rien à faire", () => AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(true, 2, 1, false)),
            ("""PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone (2, 0, 1, "2 en cours|1 échec")""", () => PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone(2, 0, 1, "2 en cours|1 échec")),
            ("""PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone (0, 2, 0, "2 actions attendues")""", () => PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone(0, 2, 0, "2 actions attendues")),
            ("""PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone (1, 1, 2, "1 en cours|2 échecs|1 action attendue")""", () => PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone(1, 1, 2, "1 en cours|2 échecs|1 action attendue")),
            ("""PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone (0, 0, 0, "")""", () => PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone(0, 0, 0, "")));

        void Reload_WhenATaskFinishedDuringADisconnection_ShouldTakeItsEnd()
        {
            // The end missed during a SignalR outage was ignored on reload (task already shown), the task stayed
            // "running" and its duration grew endlessly.
            var shown = new[] { Task("u1", null, -48, TaskState.Running), Task("u2", null, -10, TaskState.Ok) };
            var tracked = new[]
            {
                Task("u1", null, -48, TaskState.Ok) with { EndedAt = _Now.AddMinutes(-45) }, Task("u2", null, -10, TaskState.Running),
                Task("u3", null, -1, TaskState.Running), Task("u4", null, -120, TaskState.Ok) with { EndedAt = _Now.AddMinutes(-100) }
            };

            var reloaded = TaskTrayGroups.Reload(shown, tracked, _Now.AddMinutes(-30), 10);

            Assert.Multiple(() =>
            {
                Assert.That(reloaded.Select(t => t.Upid), Is.EqualTo(new[] { "u3", "u2", "u1" }), "u4 : finie avant la limite des récentes");
                Assert.That(reloaded.Single(t => t.Upid == "u1").State, Is.EqualTo(TaskState.Ok));
                Assert.That(reloaded.Single(t => t.Upid == "u1").EndedAt, Is.EqualTo(_Now.AddMinutes(-45)));
                Assert.That(reloaded.Single(t => t.Upid == "u2").State, Is.EqualTo(TaskState.Ok), "jamais de retour à « en cours »");
            });
        }

        void Build_ShouldGroupTheTasksOfAJobUnderIt()
        {
            var job = Job("j1", JobState.Running);
            TaskDto[] tasks = [Task("u1", "j1", 1, TaskState.Ok), Task("u2", "j1", 2, TaskState.Running), Task("u3", null, 3, TaskState.Ok)];

            var entries = TaskTrayGroups.Build(tasks, [job]);

            Assert.Multiple(() =>
            {
                Assert.That(entries, Has.Count.EqualTo(2));
                Assert.That(entries[0].JobId, Is.EqualTo("j1"), "ce qui tourne d'abord");
                Assert.That(entries[0].Job, Is.SameAs(job));
                Assert.That(entries[0].Tasks.Select(t => t.Upid), Is.EqualTo(new[] { "u2", "u1" }), "la plus récente d'abord");
                Assert.That(entries[1].IsJob, Is.False);
                Assert.That(entries[1].Tasks.Single().Upid, Is.EqualTo("u3"));
            });
        }

        void Outdated_WhenTheEndWasPushedDuringTheReading_ShouldKeepIt()
        {
            var shown = new Dictionary<string, JobDto> { ["j1"] = Job("j1", JobState.Ok), ["j2"] = Job("j2", JobState.Running) };

            Assert.Multiple(() =>
            {
                Assert.That(TaskTrayGroups.Outdated(shown, Job("j1", JobState.Running)), Is.True, "sa fin est déjà affichée");
                Assert.That(TaskTrayGroups.Outdated(shown, Job("j2", JobState.Ok)), Is.False);
                Assert.That(TaskTrayGroups.Outdated(shown, Job("j3", JobState.Running)), Is.False, "pas encore connue");
            });
        }

        void ReloadJobs_WhenAJobFinishedDuringADisconnection_ShouldTakeItsEnd()
        {
            var shown = new Dictionary<string, JobDto>
            {
                ["j1"] = Job("j1", JobState.Running),
                ["j2"] = Job("j2", JobState.Ok)
            };

            var reloaded = TaskTrayGroups.ReloadJobs(shown, [Job("j1", JobState.Ok), Job("j2", JobState.Running), Job("j3", JobState.Running), Job("j4", JobState.Error)]);

            Assert.Multiple(() =>
            {
                Assert.That(reloaded.Select(j => j.Id), Is.EquivalentTo(new[] { "j1", "j3" }));
                Assert.That(reloaded.Single(j => j.Id == "j1").State, Is.EqualTo(JobState.Ok), "fin manquée pendant la coupure");
            });
        }

        void ShownAtLoad_WhenARestartInterruptedAJobLately_ShouldShowItWithTheRunningOnes()
        {
            var now = new DateTimeOffset(2026, 10, 23, 4, 0, 0, TimeSpan.Zero);
            var cutoff = now.AddMinutes(-10);

            Assert.Multiple(() =>
            {
                Assert.That(TaskTrayGroups.ShownAtLoad(Job("j1", JobState.Running), cutoff), Is.True, "en cours");
                Assert.That(TaskTrayGroups.ShownAtLoad(Job("j2", JobState.Interrupted) with { EndedAt = now.AddMinutes(-2) }, cutoff), Is.True,
                    "coupée par le redémarrage : montrée");
                Assert.That(TaskTrayGroups.ShownAtLoad(Job("j3", JobState.Interrupted) with { EndedAt = now.AddHours(-2) }, cutoff), Is.False, "ancienne");
                Assert.That(TaskTrayGroups.ShownAtLoad(Job("j4", JobState.Ok) with { EndedAt = now.AddMinutes(-2) }, cutoff), Is.False, "finie normalement");
            });
        }

        void Build_WhenAJobRunsWithoutVisibleTask_ShouldStillShowIt()
        {
            var waiting = Job("j1", JobState.Waiting);
            var finished = Job("j2", JobState.Ok);

            var entries = TaskTrayGroups.Build([Task("u1", null, 5, TaskState.Running)], [waiting, finished]);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Select(e => e.JobId ?? e.Tasks[0].Upid), Is.EqualTo(new[] { "j1", "u1" }), "en attente d'une personne d'abord ; terminé sans tâche : rien");
                Assert.That(entries[0].IsWaiting, Is.True);
                Assert.That(entries[0].Tasks, Is.Empty);
            });
        }

        void AutoCollapses_WhenOpenedByHandAndEverythingIsFinished_ShouldFoldWhateverTheFailuresListed()
        {
            // My tasks stayed open ("all finished"): expanded by hand, a failure arriving during that time or left in
            // the list held the menu forever. Collapsing now only depends on what runs or waits.
            var entries = TaskTrayGroups.Build([Task("ko", null, 1, TaskState.Error), Task("ok", null, 2, TaskState.Ok)], []);
            Assert.Multiple(() =>
            {
                Assert.That(TaskTrayGroups.FailedCount(entries), Is.EqualTo(1), "un échec reste listé");
                Assert.That(TaskTrayGroups.AutoCollapses(false, TaskTrayGroups.ActiveCount(entries), entries.Count(e => e.IsWaiting)), Is.True,
                    "déplié à la main, tout fini : repli après le délai, l'échec reste dans sa bulle rouge");
            });
        }

        void Build_WhenTheJobIsNotKnown_ShouldUseTheTitleCarriedByItsTasks()
        {
            var entries = TaskTrayGroups.Build([Task("u1", "j9", 1, TaskState.Running) with { JobTitle = "Vider pve-node-03" }], []);

            Assert.Multiple(() =>
            {
                Assert.That(entries.Single().Title, Is.EqualTo("Vider pve-node-03"));
                Assert.That(entries.Single().Job, Is.Null);
                Assert.That(TaskTrayGroups.Progress(entries.Single()), Is.Null);
                Assert.That(entries.Single().IsActive, Is.True);
            });
        }

        void FailedCount_ShouldCountFinishedLoneTasksInErrorAndFailedJobs()
        {
            var entries = TaskTrayGroups.Build(
                [Task("ko", null, 1, TaskState.Error), Task("ok", null, 2, TaskState.Ok), Task("warn", null, 3, TaskState.Warning), Task("run", null, 4, TaskState.Running)],
                [Job("j1", JobState.Error), Job("j2", JobState.Ok), Job("j3", JobState.Interrupted)]);

            Assert.That(TaskTrayGroups.FailedCount(entries), Is.EqualTo(2),
                "jobs finis sans tâche visible : absents du bandeau, sauf celui coupé par un redémarrage (j3), compté en échec");
            var withJobs = TaskTrayGroups.Build([Task("a", "j1", 1, TaskState.Ok), Task("b", "j3", 1, TaskState.Ok), Task("c", "j2", 1, TaskState.Error)],
                [Job("j1", JobState.Error), Job("j2", JobState.Ok), Job("j3", JobState.Interrupted)]);
            Assert.That(TaskTrayGroups.FailedCount(withJobs), Is.EqualTo(2), "j1 et j3 ; j2 réussi malgré une sous-tâche en échec");
        }

        void IsStale_WhenARunningStateArrivesAfterTheEnd_ShouldIgnoreIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(TaskTrayGroups.IsStale(Task("u", null, 0, TaskState.Ok), Task("u", null, 0, TaskState.Running)), Is.True,
                    "réponse du lancement arrivée après la fin poussée");
                Assert.That(TaskTrayGroups.IsStale(Task("u", null, 0, TaskState.Running), Task("u", null, 0, TaskState.Ok)), Is.False);
                Assert.That(TaskTrayGroups.IsStale(null, Task("u", null, 0, TaskState.Running)), Is.False, "tâche nouvelle");
                Assert.That(TaskTrayGroups.IsStale(Task("u", null, 0, TaskState.Ok), Task("u", null, 0, TaskState.Error)), Is.False, "fin corrigée");
            });

        void Progress_ShouldCountPhasesForAJobInSubTasks()
        {
            var job = Job("j1", JobState.Running) with
            {
                Phases = [new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true }, new JobPhaseDto { Index = 1, Label = "Évacuer" }],
                Steps = [new JobStepDto { Index = 0, Label = "Quorum", Phase = 0, State = JobState.Ok }]
            };

            Assert.That(TaskTrayGroups.Progress(new TaskTrayEntry("j1", job, job.Title, [])), Is.EqualTo("1 / 2"));
        }

        void Progress_WhenASubTaskIsRunning_ShouldCountItInTheRank()
        {
            var job = Job("j1", JobState.Running) with
            {
                Phases = [new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true }, new JobPhaseDto { Index = 1, Label = "Redémarrer", Planned = true }],
                Steps = [new JobStepDto { Index = 0, Label = "Quorum", Phase = 0, State = JobState.Ok }, new JobStepDto { Index = 1, Label = "Redémarrer", Phase = 1, State = JobState.Running }]
            };

            Assert.That(TaskTrayGroups.Progress(new TaskTrayEntry("j1", job, job.Title, [])), Is.EqualTo("2 / 2"), "la 2ᵉ tourne : 2 / 2, pas 1 / 2");
        }

        void Build_ShouldPutFinishedEntriesAfterRunningOnesThenTheMostRecentFirst()
        {
            TaskDto[] tasks = [Task("old", null, 1, TaskState.Running), Task("new", null, 9, TaskState.Ok), Task("mid", null, 5, TaskState.Ok)];

            var entries = TaskTrayGroups.Build(tasks, []);

            Assert.That(entries.Select(e => e.Tasks[0].Upid), Is.EqualTo(new[] { "old", "new", "mid" }));
        }

        void Build_WhenALoneTaskHasNoDescription_ShouldTitleItWithItsFrenchTypeNotTheRawType()
        {
            var entries = TaskTrayGroups.Build([Task("u1", null, 1, TaskState.Ok) with { Type = "qmsnapshot" }, Task("u2", null, 2, TaskState.Ok) with { Type = "cephsetflags" }], []);

            Assert.That(entries.Select(e => e.Title), Is.EquivalentTo(new[] { "Snapshot", "Flags Ceph" }));
        }

        void Build_WhenARestartInterruptedAJobWithoutTask_ShouldKeepItsLine()
        {
            var entries = TaskTrayGroups.Build([], [Job("j1", JobState.Interrupted), Job("j2", JobState.Ok)]);

            Assert.That(entries.Select(e => e.JobId), Is.EqualTo(new[] { "j1" }), "coupé : gardé ; fini normalement : sa ligne part");
        }

        void ShowsPill_WhenFoldedAndNothingRunsOrWaits_ShouldHideThePill(bool collapsed, int active, int waiting, bool expected) =>
            // Neither "Finished tasks" nor failure badge once the red bubble is closed again ("otherwise nothing").
            Assert.That(TaskTrayGroups.ShowsPill(collapsed, active, waiting), Is.EqualTo(expected));

        void Reload_ShouldAddAtMostTheGivenNumberOfNewTasks() =>
            Assert.That(TaskTrayGroups.Reload([], [Task("a", null, -1, TaskState.Running), Task("b", null, -2, TaskState.Running)], _Now, 1).Select(t => t.Upid),
                Is.EqualTo(new[] { "a" }));

        void GuestId_ShouldKeepOnlyVmIds(string? target, int? expected) =>
            Assert.That(TaskTrayGroups.GuestId(Task("u", null, 0, TaskState.Ok) with { TargetId = target }), Is.EqualTo(expected));

        void GuestId_WhenPbsTask_ShouldGiveNoVmLink() =>
            Assert.That(TaskTrayGroups.GuestId(Task("u", null, 0, TaskState.Ok) with { TargetId = "150011", EndpointKind = EndpointKind.Pbs }), Is.Null);

        // No longer expanded at launch (the badge and the toast are enough); a failure still expands it (TaskTray).
        void Collapsed_WhenTasksStartOrFinish_ShouldNeverOpenByItself(bool collapsed, int previous, bool expected) =>
            Assert.That(TaskTrayGroups.Collapsed(collapsed, previous), Is.EqualTo(expected));

        void AutoCollapses_WhenNothingRunsOrWaitsAnyMore_ShouldFold(bool collapsed, int active, int waiting, bool expected) =>
            Assert.That(TaskTrayGroups.AutoCollapses(collapsed, active, waiting), Is.EqualTo(expected));

        void PillParts_WhenTheTrayIsFolded_ShouldSayWhatRunsFailsAndWaitsAndNeverThatEverythingIsDone(int active, int waiting, int failed, string expected) =>
            Assert.That(string.Join("|", TaskTrayGroups.PillParts(active, waiting, failed)), Is.EqualTo(expected));
    }

    // ------------------------------------------------------------------------------------------------

    private static JobDto Job(string id, JobState state) => new()
    {
        Id = id, Tool = ToolIds.Evacuate, Title = "Job " + id, DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Now, State = state, EndedAt = state is JobState.Running or JobState.Waiting ? null : _Now.AddMinutes(1)
    };

    private static TaskDto Task(string upid, string? jobId, int minutes, TaskState state) => new()
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve-node-01", Type = "qmigrate", StartedAt = _Now.AddMinutes(minutes),
        State = state, JobId = jobId
    };
}
