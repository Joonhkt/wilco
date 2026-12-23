using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Pure sequencing of subtasks: order, blocking failure or not, decision, cancellation, state derived from the steps, progress.</summary>
[TestFixture]
public sealed class JobPhasesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Groups_WhenTheClusterMaintenanceHasThreeServers_ShouldGiveOneGroupPerServerWithItsGesturesAndItsState", Groups_WhenTheClusterMaintenanceHasThreeServers_ShouldGiveOneGroupPerServerWithItsGesturesAndItsState),
            ("PhaseState_WhenAPhaseWasPassedAtItsTurn_ShouldBeSkippedCountAsDoneAndNotBeRedone", PhaseState_WhenAPhaseWasPassedAtItsTurn_ShouldBeSkippedCountAsDoneAndNotBeRedone),
            ("OfServer_WhenTheClusterMaintenanceStoppedOnTheSecondServer_ShouldKeepOnlyItsGesturesForTheResume", OfServer_WhenTheClusterMaintenanceStoppedOnTheSecondServer_ShouldKeepOnlyItsGesturesForTheResume),
            ("PhaseState_ShouldFollowItsSteps", PhaseState_ShouldFollowItsSteps),
            ("NeverLaunched_WhenTheJobEndedBeforeTheStep_ShouldBeTrueOnlyForAStepWithoutStartEndOrReason", NeverLaunched_WhenTheJobEndedBeforeTheStep_ShouldBeTrueOnlyForAStepWithoutStartEndOrReason),
            ("ShownState_WhenThePhaseWasCutWithItsLaunchedStepsDone_ShouldBeInterruptedNotOk", ShownState_WhenThePhaseWasCutWithItsLaunchedStepsDone_ShouldBeInterruptedNotOk),
            ("Progress_WhenAPhaseWasCutByInterrupt_ShouldNotCountItDoneAndSayItInterrupted", Progress_WhenAPhaseWasCutByInterrupt_ShouldNotCountItDoneAndSayItInterrupted),
            ("FirstToRedo_WhenInterruptedDuringEvacuate_ShouldRedoEvacuateWithItsShutdownAndItsEmptinessCheck", FirstToRedo_WhenInterruptedDuringEvacuate_ShouldRedoEvacuateWithItsShutdownAndItsEmptinessCheck),
            ("FirstToRedo_WhenEvacuateHadFinishedBeforeTheInterruption_ShouldResumeAtTheNextPhaseAsBefore", FirstToRedo_WhenEvacuateHadFinishedBeforeTheInterruption_ShouldResumeAtTheNextPhaseAsBefore),
            ("StepsOf_WhenAResumedJobRanItsChecksAgain_ShouldShowOnlyTheLatestRun", StepsOf_WhenAResumedJobRanItsChecksAgain_ShouldShowOnlyTheLatestRun),
            ("Complete_ShouldSkipWhatNeverRanAndCloseThePhases", Complete_ShouldSkipWhatNeverRanAndCloseThePhases),
            ("Refresh_WhenAStepWaitsForAPerson_ShouldPutTheJobInWaiting", Refresh_WhenAStepWaitsForAPerson_ShouldPutTheJobInWaiting),
            ("CurrentAndProgress_ShouldPointAtTheRunningPhaseAndCountFinishedOnes", CurrentAndProgress_ShouldPointAtTheRunningPhaseAndCountFinishedOnes),
            ("PhaseState_WhenNotPlannedOrEmptyOrAwaitingDecision_ShouldSayIt", PhaseState_WhenNotPlannedOrEmptyOrAwaitingDecision_ShouldSayIt),
            ("ShowSteps_WhenTheManualPhaseHoldsItsGateBeforeBeingPlanned_ShouldShowTheStepsSoTheGateCanBeGiven", ShowSteps_WhenTheManualPhaseHoldsItsGateBeforeBeingPlanned_ShouldShowTheStepsSoTheGateCanBeGiven),
            ("Next_WhenTheJobHasNoPhase_ShouldBehaveLikeOneNonBlockingPhase", Next_WhenTheJobHasNoPhase_ShouldBehaveLikeOneNonBlockingPhase),
            ("FinalState_WhenABlockingPhaseFailedAndNobodyContinued_ShouldBeAnErrorEvenIfCancelled", FinalState_WhenABlockingPhaseFailedAndNobodyContinued_ShouldBeAnErrorEvenIfCancelled),
            ("FinalState_WhenTheUpdateOfASingleGuestFails_ShouldBeAnError", FinalState_WhenTheUpdateOfASingleGuestFails_ShouldBeAnError),
            ("Progress_WhenTheJobStoppedBeforeTheLastPhases_ShouldNotCountThePhasesNeverRun", Progress_WhenTheJobStoppedBeforeTheLastPhases_ShouldNotCountThePhasesNeverRun),
            ("Next_WhenAPhaseIsNotPlannedYet_ShouldRunTheFirstOneInOrder", Next_WhenAPhaseIsNotPlannedYet_ShouldRunTheFirstOneInOrder),
            ("Next_WhenAPlannedPhaseStillHasPendingSteps_ShouldRunItAgain", Next_WhenAPlannedPhaseStillHasPendingSteps_ShouldRunItAgain),
            ("Next_WhenABlockingPhaseFailed_ShouldAwaitADecisionBeforeTheNextOne", Next_WhenABlockingPhaseFailed_ShouldAwaitADecisionBeforeTheNextOne),
            ("Next_WhenANonBlockingPhaseFailed_ShouldGoOn", Next_WhenANonBlockingPhaseFailed_ShouldGoOn),
            ("Next_WhenAnAdminMadeTheJobContinue_ShouldGoOnDespiteTheFailure", Next_WhenAnAdminMadeTheJobContinue_ShouldGoOnDespiteTheFailure),
            ("Next_WhenEverythingRan_ShouldFinishWithTheSummaryOfTheSteps", Next_WhenEverythingRan_ShouldFinishWithTheSummaryOfTheSteps),
            ("Next_WhenCancelled_ShouldFinishWithoutRunningAnythingElse", Next_WhenCancelled_ShouldFinishWithoutRunningAnythingElse),
            ("Effective_WhenTheJobHasNoPhase_ShouldGiveTheImplicitOne", Effective_WhenTheJobHasNoPhase_ShouldGiveTheImplicitOne));

        void Groups_WhenTheClusterMaintenanceHasThreeServers_ShouldGiveOneGroupPerServerWithItsGesturesAndItsState()
        {
            var job = Job([Server(0, "pve1", "Vérifications", true), Server(1, "pve1", "Évacuer", true), Server(2, "pve2", "Vérifications", true),
                    Server(3, "pve2", "Évacuer", true) with { State = JobState.Skipped }, Server(4, "pve3", "Vérifications", false), Server(5, "pve3", "Évacuer", false)],
                Step(0, 0, JobState.Ok), Step(1, 1, JobState.Error), Step(2, 2, JobState.Ok));
            var groups = JobPhases.Groups(job);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Group), Is.EqualTo(new[] { "pve1", "pve2", "pve3" }));
                Assert.That(groups.Select(g => g.Phases.Count), Is.All.EqualTo(2));
                Assert.That(JobPhases.GroupState(job, groups[0].Phases), Is.EqualTo(JobState.Error));
                Assert.That(JobPhases.GroupState(job, groups[1].Phases), Is.EqualTo(JobState.Skipped), "serveur à jour : passé");
                Assert.That(JobPhases.GroupState(job, groups[2].Phases), Is.EqualTo(JobState.Pending));
                Assert.That(JobPhases.ShortLabel(groups[0].Phases[1]), Is.EqualTo("Évacuer"));
                Assert.That(JobPhases.ShortLabel(Phase(0)), Is.EqualTo("Phase 0"), "sans groupe : tel quel");
                Assert.That(JobPhases.Groups(Job([Phase(0)])), Is.Empty);
                Assert.That(groups.Select(g => JobPhases.IsZoneGroup(g.Group, g.Phases)), Is.All.False, "un serveur n'est pas une zone");
            });
        }

        void PhaseState_WhenAPhaseWasPassedAtItsTurn_ShouldBeSkippedCountAsDoneAndNotBeRedone()
        {
            // Cluster maintenance: "Evacuate" skipped on a server already up to date (no step), then a failed action.
            var passed = Phase(1, planned: true) with { State = JobState.Skipped };
            var job = Job([Phase(0, planned: true), passed, Phase(2, planned: true)], Step(0, 0, JobState.Ok), Step(1, 2, JobState.Error));
            var refreshed = JobPhases.Refresh(job);

            Assert.Multiple(() =>
            {
                Assert.That(refreshed.Phases[1].State, Is.EqualTo(JobState.Skipped), "reste passée");
                Assert.That(JobPhases.PassedAtItsTurn(passed, []), Is.True);
                Assert.That(JobPhases.PhaseState(Phase(3, planned: true), []), Is.EqualTo(JobState.Ok), "planifiée sans étape : rien à faire");
                Assert.That(JobPhases.Progress(job), Is.EqualTo((3, 3)));
                Assert.That(JobResume.FirstToRedo(job), Is.EqualTo(2), "la reprise repart du geste en échec, pas du geste passé");
            });
        }

        void OfServer_WhenTheClusterMaintenanceStoppedOnTheSecondServer_ShouldKeepOnlyItsGesturesForTheResume()
        {
            // noout set by pve1 (removed at its check): the resume of pve2 does not think it set it itself.
            var noout = new JobStepDto { Index = 1, Label = Messages.Maintenance_Step_NooutSet, Phase = 1, State = JobState.Ok, Message = Messages.Maintenance_NooutSet };
            var job = Job([Server(0, "pve1", "Vérifications", true), Server(1, "pve1", "Préparer", true), Server(2, "pve2", "Vérifications", true),
                Server(3, "pve2", "Préparer", true)], Step(0, 0, JobState.Ok), noout, Step(2, 2, JobState.Ok), Step(3, 3, JobState.Error));
            var own = MaintenanceResume.OfServer(job, "pve2");

            Assert.Multiple(() =>
            {
                Assert.That(own.Phases.Select(p => p.Index), Is.EqualTo(new[] { 2, 3 }));
                Assert.That(own.Steps.Select(s => s.Index), Is.EqualTo(new[] { 2, 3 }));
                Assert.That(MaintenanceResume.NooutSetByUs(own), Is.False);
                Assert.That(MaintenanceResume.NooutSetByUs(MaintenanceResume.OfServer(job, "pve1")), Is.True);
            });
        }

        void PhaseState_ShouldFollowItsSteps()
        {
            var fautes = new List<string>();
            foreach (var (steps, expected) in PhaseState_ShouldFollowItsStepsCases)
            {
                try { Check(steps, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({steps}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(JobState[] steps, JobState expected)
            {
                var list = steps.Select((s, i) => Step(i, 0, s)).ToList();

                Assert.That(JobPhases.PhaseState(Phase(0, planned: true), list), Is.EqualTo(expected));
            }
        }

        void NeverLaunched_WhenTheJobEndedBeforeTheStep_ShouldBeTrueOnlyForAStepWithoutStartEndOrReason()
        {
            // "Stop" during Evacuate, 2 migrations done, shutdown and check never launched, shown as "4 / 4".
            var done = JobPhases.Complete(Job([Phase(0, planned: true)], Step(0, 0, JobState.Ok), Step(1, 0, JobState.Pending)), JobState.Cancelled, _Now);
            var skipped = Step(2, 0, JobState.Skipped);

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.NeverLaunched(done.Steps[1]), Is.True, "jamais lancée : le job s'est terminé avant elle");
                Assert.That(JobPhases.NeverLaunched(done.Steps[0]), Is.False, "aboutie");
                Assert.That(JobPhases.NeverLaunched(skipped with { Passed = true, EndedAt = _Now }), Is.False, "passée par une personne");
                Assert.That(JobPhases.NeverLaunched(skipped with { EndedAt = _Now }), Is.False, "passée par son propre choix : elle a une fin");
                Assert.That(JobPhases.NeverLaunched(skipped with { Message = "Précondition en échec" }), Is.False, "écartée avec sa raison");
                Assert.That(JobPhases.NeverLaunched(Step(3, 0, JobState.Cancelled)), Is.False);
            });
        }

        void ShownState_WhenThePhaseWasCutWithItsLaunchedStepsDone_ShouldBeInterruptedNotOk()
        {
            // "Stop" during Evacuate, the subtask stayed "OK" in the job tree.
            var cut = JobPhases.Complete(Job([Phase(0, planned: true), Phase(1, planned: true)], Step(0, 0, JobState.Ok), Step(1, 0, JobState.Pending),
                Step(2, 1, JobState.Ok), Step(3, 1, JobState.Ok)), JobState.Cancelled, _Now);
            var failed = JobPhases.Complete(Job([Phase(0, planned: true)], Step(0, 0, JobState.Error), Step(1, 0, JobState.Pending)), JobState.Error, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(cut.Phases[0].State, Is.EqualTo(JobState.Ok), "l'état calculé ne change pas");
                Assert.That(JobResume.ShownState(cut.Phases[0], JobPhases.StepsOf(cut, 0)), Is.EqualTo(JobState.Cancelled), "coupée : « Interrompu »");
                Assert.That(JobResume.ShownState(cut.Phases[1], JobPhases.StepsOf(cut, 1)), Is.EqualTo(JobState.Ok), "finie : « OK »");
                Assert.That(JobResume.ShownState(failed.Phases[0], JobPhases.StepsOf(failed, 0)), Is.EqualTo(JobState.Error), "un échec reste un échec");
            });
        }

        void Progress_WhenAPhaseWasCutByInterrupt_ShouldNotCountItDoneAndSayItInterrupted()
        {
            // "2/3 · 1 not started" was shown while the tree says "Interrupted". PO's choice: the header only counts
            // the subtasks really finished and names the one that was cut (same source as the tree: JobResume.ShownState).
            var cut = JobPhases.Complete(Job([Phase(0, planned: true), Phase(1, planned: true), Phase(2, planned: true)], Step(0, 0, JobState.Ok), Step(1, 1, JobState.Ok),
                Step(2, 1, JobState.Ok), Step(3, 2, JobState.Ok), Step(4, 2, JobState.Pending)), JobState.Cancelled, _Now);
            var neverRun = JobPhases.Complete(Job([Phase(0, planned: true), Phase(1), Phase(2)], Step(0, 0, JobState.Ok)), JobState.Cancelled, _Now);
            var done = JobPhases.Complete(Job([Phase(0, planned: true), Phase(1, planned: true)], Step(0, 0, JobState.Ok), Step(1, 1, JobState.Ok)), JobState.Ok, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.Progress(cut), Is.EqualTo((2, 3)), "la coupée n'est pas comptée faite");
                Assert.That(JobRules.InterruptedPhases(cut), Is.EqualTo(1));
                Assert.That(JobRules.NotLaunched(cut), Is.EqualTo(0), "coupée n'est pas « non lancée »");
                Assert.That(JobRules.StepsOutcome(cut), Is.EqualTo("1 interrompue"));
                Assert.That(JobRules.StepsOutcome(JobRules.Summary(cut)), Is.EqualTo("1 interrompue"), "la ligne de la liste dit comme la fenêtre");
                Assert.That(JobPhases.Progress(neverRun), Is.EqualTo((1, 3)));
                Assert.That((JobRules.InterruptedPhases(neverRun), JobRules.NotLaunched(neverRun), JobRules.StepsOutcome(neverRun)), Is.EqualTo((0, 2, "2 non lancées")), "jamais lancées : comme avant");
                Assert.That(JobPhases.Progress(done), Is.EqualTo((2, 2)), "finies : comme avant");
                Assert.That(JobRules.InterruptedPhases(done), Is.EqualTo(0));
                Assert.That(JobRules.StepsOutcome(done), Is.Null);
            });
        }

        void FirstToRedo_WhenInterruptedDuringEvacuate_ShouldRedoEvacuateWithItsShutdownAndItsEmptinessCheck()
        {
            // "Stop" during Evacuate, the ongoing
            // migration succeeds, the shutdown and the drain check are never launched; the resume redoes Evacuate, not "Bring back".
            var running = EvacuationJob(JobState.Ok, JobState.Pending, JobState.Pending, returnPlanned: false);
            var cancelled = JobPhases.Complete(running, JobState.Cancelled, _Now);
            var restarted = JobRules.Interrupt(running, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(JobResume.FirstToRedo(cancelled), Is.EqualTo(1), "interrompue : Évacuer refait");
                Assert.That(JobResume.FirstToRedo(restarted), Is.EqualTo(1), "API redémarrée pendant Évacuer : pareil");
                Assert.That(JobResume.CanResume(cancelled), Is.True);
                Assert.That(MaintenanceResume.ChecksToRedo(cancelled, powerSent: false), Is.EqualTo(new[] { 0 }), "les vérifications d'abord");
                var resumed = JobResume.Prepare(cancelled, "b@x.example", _Now, alsoRedo: [0]);
                Assert.That(resumed.Phases.Select(p => p.Planned), Is.EqualTo(new[] { false, false, false }), "Évacuer replanifiée : extinction et contrôle recalculés");
                Assert.That(resumed.Steps.Where(s => s.Phase == 1).Select(s => s.Resumed), Is.All.True, "l'ancien passage reste à l'historique");
                Assert.That(JobPhases.Next(resumed, cancelled: false).Phase, Is.EqualTo(0));
                Assert.That(MaintenanceResume.ShutDown(cancelled), Is.Empty, "vm-windows n'a pas été éteinte : la reprise l'éteindra");
            });
        }

        void FirstToRedo_WhenEvacuateHadFinishedBeforeTheInterruption_ShouldResumeAtTheNextPhaseAsBefore()
        {
            // "Resume at Bring back" unchanged: Evacuate finished (migration, shutdown, check), interrupted at the go-ahead of "Bring back".
            var waiting = EvacuationJob(JobState.Ok, JobState.Ok, JobState.Ok, returnPlanned: true);
            // "Stop" ends the wait for the go-ahead (step interrupted), then the job finishes.
            var stopped = waiting with { Steps = [.. waiting.Steps.Select(s => s.State == JobState.Waiting ? s with { State = JobState.Cancelled, EndedAt = _Now } : s)] };
            var cancelled = JobPhases.Complete(stopped, JobState.Cancelled, _Now);
            var restarted = JobRules.Interrupt(waiting, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(JobResume.FirstToRedo(cancelled), Is.EqualTo(2), "reprise à Récupérer");
                Assert.That(JobResume.FirstToRedo(restarted), Is.EqualTo(2));
                Assert.That(JobResume.Prepare(cancelled, "b@x.example", _Now, alsoRedo: [0]).Phases.Select(p => p.Planned), Is.EqualTo(new[] { false, true, false }),
                    "Évacuer gardé");
                Assert.That(MaintenanceResume.ShutDown(cancelled).Values, Is.EqualTo(new[] { "vm-windows" }), "éteinte au 1er passage, redémarrée à la récupération");
            });
        }

        void Complete_ShouldSkipWhatNeverRanAndCloseThePhases()
        {
            var job = Job([Phase(0, planned: true) with { AwaitingDecision = true }, Phase(1)], Step(0, 0, JobState.Error), Step(1, 0, JobState.Pending));

            var done = JobPhases.Complete(job, JobState.Error, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.EqualTo(JobState.Error));
                Assert.That(done.EndedAt, Is.EqualTo(_Now));
                Assert.That(done.Steps[1].State, Is.EqualTo(JobState.Skipped));
                Assert.That(done.Phases[0].AwaitingDecision, Is.False);
                Assert.That(done.Phases[0].State, Is.EqualTo(JobState.Error), "une étape en échec, l'autre jamais lancée");
                Assert.That(done.Phases[1].State, Is.EqualTo(JobState.Skipped), "jamais planifiée");
            });
        }

        void Refresh_WhenAStepWaitsForAPerson_ShouldPutTheJobInWaiting()
        {
            var job = Job([Phase(0, planned: true), Phase(1)], Step(0, 0, JobState.Ok), Step(1, 0, JobState.Waiting));

            var refreshed = JobPhases.Refresh(job);

            Assert.Multiple(() =>
            {
                Assert.That(refreshed.State, Is.EqualTo(JobState.Waiting));
                Assert.That(refreshed.IsWaiting, Is.True);
                Assert.That(refreshed.IsFinished, Is.False, "un job en attente n'est pas terminé");
                Assert.That(refreshed.Phases[0].State, Is.EqualTo(JobState.Waiting));
                Assert.That(JobPhases.WaitingStep(refreshed)?.Index, Is.Null, "sans action manuelle décrite, pas d'étape à confirmer");
            });
        }

        void CurrentAndProgress_ShouldPointAtTheRunningPhaseAndCountFinishedOnes()
        {
            var job = Job([Phase(0, planned: true), Phase(1, planned: true), Phase(2)], Step(0, 0, JobState.Ok), Step(1, 1, JobState.Running));

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.Current(job)?.Index, Is.EqualTo(1));
                Assert.That(JobPhases.Progress(job), Is.EqualTo((1, 3)));
                Assert.That(JobPhases.Progress(Flat(Step(0, 0, JobState.Ok), Step(1, 0, JobState.Running))), Is.EqualTo((1, 2)), "sans sous-tâche : les étapes");
                Assert.That(JobPhases.Current(Flat(Step(0, 0, JobState.Running))), Is.Null);
            });
        }

        void PhaseState_WhenNotPlannedOrEmptyOrAwaitingDecision_ShouldSayIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.PhaseState(Phase(0), []), Is.EqualTo(JobState.Pending), "à venir");
                Assert.That(JobPhases.PhaseState(Phase(0, planned: true), []), Is.EqualTo(JobState.Ok), "rien à faire");
                Assert.That(JobPhases.PhaseState(Phase(0, planned: true) with { AwaitingDecision = true }, [Step(0, 0, JobState.Error)]),
                    Is.EqualTo(JobState.Waiting));
            });
        }

        void ShowSteps_WhenTheManualPhaseHoldsItsGateBeforeBeingPlanned_ShouldShowTheStepsSoTheGateCanBeGiven()
        {
            // Evacuate "by hand": the go-ahead is added before the subtask is scheduled.
            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.ShowSteps(Phase(0), [Step(0, 0, JobState.Waiting)]), Is.True, "feu vert en attente");
                Assert.That(JobPhases.ShowSteps(Phase(0), []), Is.False, "pas encore d'étape");
                Assert.That(JobPhases.ShowSteps(Phase(0, planned: true), []), Is.True);
            });
        }

        void Next_WhenTheJobHasNoPhase_ShouldBehaveLikeOneNonBlockingPhase()
        {
            var running = Flat(Step(0, 0, JobState.Error), Step(1, 0, JobState.Pending));
            var done = Flat(Step(0, 0, JobState.Error), Step(1, 0, JobState.Ok));

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.Next(running, cancelled: false), Is.EqualTo(JobNext.Run(0)), "une étape en échec n'arrête pas les autres");
                Assert.That(JobPhases.Next(done, cancelled: false), Is.EqualTo(JobNext.Finish(JobState.Warning)), "échecs partiels, comme avant");
            });
        }

        void FinalState_WhenTheUpdateOfASingleGuestFails_ShouldBeAnError()
        {
            // PO: a failed CT said "Partial failures · 1 not started" (snapshot done, update failed, check passed).
            var packages = Flat(Step(0, -1, JobState.Ok), Step(1, -1, JobState.Error), Step(2, -1, JobState.Skipped)) with { Tool = ToolIds.GuestPackages };

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.FinalState(packages, cancelled: false), Is.EqualTo(JobState.Error));
                Assert.That(JobPhases.FinalState(packages with { Steps = [Step(0, -1, JobState.Ok), Step(1, -1, JobState.Ok), Step(2, -1, JobState.Error)] }, cancelled: false),
                    Is.EqualTo(JobState.Warning), "mise à jour faite, dernière étape en échec : échecs partiels");
                Assert.That(JobPhases.FinalState(packages with { Tool = ToolIds.Maintenance }, cancelled: false), Is.EqualTo(JobState.Warning), "autre outil : inchangé");
                Assert.That(JobPhases.FinalState(packages, cancelled: true), Is.EqualTo(JobState.Cancelled));
            });
        }

        void FinalState_WhenABlockingPhaseFailedAndNobodyContinued_ShouldBeAnErrorEvenIfCancelled()
        {
            var job = Job([Phase(0, planned: true), Phase(1)], Step(0, 0, JobState.Error));

            Assert.Multiple(() =>
            {
                Assert.That(JobPhases.FinalState(job, cancelled: true), Is.EqualTo(JobState.Error));
                Assert.That(JobPhases.FinalState(job, cancelled: false), Is.EqualTo(JobState.Error));
            });
        }

        void Progress_WhenTheJobStoppedBeforeTheLastPhases_ShouldNotCountThePhasesNeverRun()
        {
            // Maintenance interrupted (API restart) at the 2nd subtask: the 3rd, never launched, is not "done" ("2 / 3", not "3 / 3").
            var job = Job([Phase(0, planned: true), Phase(1, planned: true), Phase(2, planned: true)],
                Step(0, 0, JobState.Ok), Step(1, 1, JobState.Error), Step(2, 2, JobState.Skipped));

            Assert.That(JobPhases.Progress(job), Is.EqualTo((2, 3)));
        }

        void Next_WhenAPhaseIsNotPlannedYet_ShouldRunTheFirstOneInOrder()
        {
            var job = Job([Phase(0, planned: true), Phase(1), Phase(2)], Step(0, 0, JobState.Ok));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Run(1)));
        }

        void Next_WhenAPlannedPhaseStillHasPendingSteps_ShouldRunItAgain()
        {
            var job = Job([Phase(0, planned: true), Phase(1)], Step(0, 0, JobState.Ok), Step(1, 0, JobState.Pending));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Run(0)));
        }

        void Next_WhenABlockingPhaseFailed_ShouldAwaitADecisionBeforeTheNextOne()
        {
            var job = Job([Phase(0, planned: true), Phase(1)], Step(0, 0, JobState.Ok), Step(1, 0, JobState.Error));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Await(0)));
        }

        void Next_WhenANonBlockingPhaseFailed_ShouldGoOn()
        {
            var job = Job([Phase(0, planned: true, blocking: false), Phase(1)], Step(0, 0, JobState.Error));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Run(1)));
        }

        void Next_WhenAnAdminMadeTheJobContinue_ShouldGoOnDespiteTheFailure()
        {
            var job = Job([Phase(0, planned: true) with { ContinuedBy = "admin@example.com" }, Phase(1)], Step(0, 0, JobState.Error));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Run(1)));
        }

        void Next_WhenEverythingRan_ShouldFinishWithTheSummaryOfTheSteps()
        {
            var job = Job([Phase(0, planned: true), Phase(1, planned: true, blocking: false)], Step(0, 0, JobState.Ok), Step(1, 1, JobState.Warning));

            Assert.That(JobPhases.Next(job, cancelled: false), Is.EqualTo(JobNext.Finish(JobState.Warning)));
        }

        void Next_WhenCancelled_ShouldFinishWithoutRunningAnythingElse()
        {
            var job = Job([Phase(0, planned: true), Phase(1)], Step(0, 0, JobState.Ok));

            Assert.That(JobPhases.Next(job, cancelled: true), Is.EqualTo(JobNext.Finish(JobState.Cancelled)));
        }

        void Effective_WhenTheJobHasNoPhase_ShouldGiveTheImplicitOne()
        {
            var phases = JobPhases.Effective(Flat(Step(0, 0, JobState.Pending)));

            Assert.That(phases.Single(), Is.EqualTo(new JobPhaseDto { Index = 0, Label = "Job", Planned = true, Blocking = false, Parallelism = 2 }));
        }
    }

    private static readonly (JobState[] steps, JobState expected)[] PhaseState_ShouldFollowItsStepsCases =
    [
        (new[] { JobState.Pending, JobState.Pending }, JobState.Pending),
        (new[] { JobState.Ok, JobState.Pending }, JobState.Running),
        (new[] { JobState.Ok, JobState.Running }, JobState.Running),
        (new[] { JobState.Ok, JobState.Waiting }, JobState.Waiting),
        (new[] { JobState.Ok, JobState.Ok }, JobState.Ok),
        (new[] { JobState.Ok, JobState.Error }, JobState.Warning),
        (new[] { JobState.Error, JobState.Error }, JobState.Error),
        (new[] { JobState.Ok, JobState.Skipped }, JobState.Ok),
        (new[] { JobState.Skipped, JobState.Skipped }, JobState.Skipped),
        (new[] { JobState.Ok, JobState.Cancelled }, JobState.Cancelled),
    ];

    // ------------------------------------------------------------------------------------------------

    // After "Resume", the redone checks were added to the old ones (22 / 22, each line twice).
    private static void StepsOf_WhenAResumedJobRanItsChecksAgain_ShouldShowOnlyTheLatestRun()
    {
        var job = Job([Phase(0, planned: true), Phase(1, planned: true)],
            Step(0, 0, JobState.Ok) with { Label = "Quorum", Resumed = true }, Step(1, 0, JobState.Ok) with { Label = "Ceph", Resumed = true },
            Step(2, 1, JobState.Ok) with { Label = "Évacuer" }, Step(3, 0, JobState.Ok) with { Label = "Quorum" }, Step(4, 0, JobState.Ok) with { Label = "Ceph" });

        Assert.That(JobPhases.StepsOf(job, 0).Select(s => s.Index), Is.EqualTo(new[] { 3, 4 }), "le dernier passage seul, une fois chaque vérification");
    }

    /// <summary>
    ///     "Evacuate then Bring back" maintenance of pve-demo2: checks done, migration of f1-vm-a, shutdown of vm-windows, drain
    ///     check, then the "Bring back" go-ahead waiting if it is scheduled; not finished.
    /// </summary>
    private static JobDto EvacuationJob(JobState migration, JobState shutdown, JobState check, bool returnPlanned)
    {
        JobStepDto Ran(int index, int phase, string label, JobState state) => new()
        {
            Index = index, Label = label, Phase = phase, State = state,
            StartedAt = state == JobState.Pending ? null : _Now.AddMinutes(-5), EndedAt = state is JobState.Pending or JobState.Running ? null : _Now.AddMinutes(-4)
        };
        var phases = new[]
        {
            new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true },
            new JobPhaseDto { Index = 1, Label = Messages.Maintenance_Op_Evacuate, Planned = true },
            new JobPhaseDto { Index = 2, Label = Messages.Maintenance_Op_Return, Planned = returnPlanned }
        };
        var steps = new List<JobStepDto>
        {
            Ran(0, 0, "Quorum", JobState.Ok),
            Ran(1, 1, "f1-vm-a (101) pve-demo2 → pve-demo1", migration),
            Ran(2, 1, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Shutdown, "vm-windows", 102), shutdown),
            Ran(3, 1, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_EvacuationCheck_Label, "pve-demo2"), check)
        };
        if (returnPlanned)
            steps.Add(Ran(4, 2, "Feu vert", JobState.Waiting));
        var job = Job(phases, [.. steps]) with { State = JobState.Running, ResumeData = "{}" };
        return JobPhases.Refresh(job);
    }

    private static JobPhaseDto Phase(int index, bool planned = false, bool blocking = true) =>
        new() { Index = index, Label = "Phase " + index, Planned = planned, Blocking = blocking };

    private static JobPhaseDto Server(int index, string node, string gesture, bool planned) =>
        new() { Index = index, Label = $"{node} : {gesture}", Group = node, Planned = planned };

    private static JobStepDto Step(int index, int phase, JobState state) => new() { Index = index, Label = "Étape " + index, Phase = phase, State = state };

    private static JobDto Job(IReadOnlyList<JobPhaseDto> phases, params JobStepDto[] steps) => Flat(steps) with { Phases = phases };

    private static JobDto Flat(params JobStepDto[] steps) => new()
    {
        Id = "j1", Tool = ToolIds.Maintenance, Title = "Job", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice@example.com",
        StartedAt = _Now, Parallelism = 2, Steps = steps
    };
}
