using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class JobRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 10, 0, 0, TimeSpan.Zero);

    private static JobStepDto Step(int index, JobState state, string? upid = null, DateTimeOffset? started = null, DateTimeOffset? ended = null) =>
        new() { Index = index, Label = $"Étape {index}", State = state, Upid = upid, StartedAt = started, EndedAt = ended };

    private static JobDto Job(JobState state, params JobStepDto[] steps) => new()
    {
        Id = "job1",
        Tool = ToolIds.Evacuate,
        Title = "Vider pve-node-03",
        DatacenterId = "dc1",
        DatacenterName = "Paris DC1",
        RequestedBy = "alice@example.com",
        StartedAt = _Now.AddMinutes(-10),
        State = state,
        Steps = steps
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LiftWarning_WhenTheConditionIsSettled_ShouldTurnTheWarningStepOkAndLetTheJobEndOk", LiftWarning_WhenTheConditionIsSettled_ShouldTurnTheWarningStepOkAndLetTheJobEndOk),
            ("Interrupt_ShouldFailRunningStepsAndSkipPendingOnes", Interrupt_ShouldFailRunningStepsAndSkipPendingOnes),
            ("Interrupt_WhenTheJobWaitsForAPerson_ShouldFailTheWaitingStepAndSkipUnplannedPhases", Interrupt_WhenTheJobWaitsForAPerson_ShouldFailTheWaitingStepAndSkipUnplannedPhases),
            ("StepTask_ShouldReadTheNodeFromTheUpid", StepTask_ShouldReadTheNodeFromTheUpid),
            ("Summary_ShouldCountStepsInsteadOfListingThem", Summary_ShouldCountStepsInsteadOfListingThem),
            ("StepsOutcome_WhenAStepWasPassedWhileRunning_ShouldCountItPassedNotUnlaunched", StepsOutcome_WhenAStepWasPassedWhileRunning_ShouldCountItPassedNotUnlaunched),
            ("NotLaunched_WhenTheJobStoppedBeforeItsLastPhases_ShouldCountEveryNeverPlannedPhase", NotLaunched_WhenTheJobStoppedBeforeItsLastPhases_ShouldCountEveryNeverPlannedPhase),
            ("NotLaunched_WhenAResumedJobFinishedItsPhases_ShouldNotCountTheStepLeftByTheFirstRun", NotLaunched_WhenAResumedJobFinishedItsPhases_ShouldNotCountTheStepLeftByTheFirstRun),
            ("SafeOrigin_ShouldKeepOnlyRelativePathsOfTheApplication", SafeOrigin_ShouldKeepOnlyRelativePathsOfTheApplication),
            ("NamesNode_ShouldMatchTheWholeNodeNameOnly", NamesNode_ShouldMatchTheWholeNodeNameOnly),
            ("Summary_ShouldGiveThePhaseCountAndTheCurrentPhase", Summary_ShouldGiveThePhaseCountAndTheCurrentPhase),
            ("StepsOutcome_WhenAFinishedJobHasFailedAndSkippedSteps_ShouldSayItInsteadOfAllDone", StepsOutcome_WhenAFinishedJobHasFailedAndSkippedSteps_ShouldSayItInsteadOfAllDone),
            ("StepsOutcome_WhenTheListLineOfAJobIsBuilt_ShouldSayTheSameAsTheWindow", StepsOutcome_WhenTheListLineOfAJobIsBuilt_ShouldSayTheSameAsTheWindow),
            ("StepProgressTask_WhenTheHaLaunchedTheRealMigration_ShouldReadItsLogInsteadOfHamigrate", StepProgressTask_WhenTheHaLaunchedTheRealMigration_ShouldReadItsLogInsteadOfHamigrate),
            ("StepTask_WhenTheUpidComesFromAPbs_ShouldReadItsExtraField", StepTask_WhenTheUpidComesFromAPbs_ShouldReadItsExtraField),
            ("PreviousRun_WhenSeveralEarlierRunsOfTheSameTarget_ShouldTakeTheLatestFinishedOne", PreviousRun_WhenSeveralEarlierRunsOfTheSameTarget_ShouldTakeTheLatestFinishedOne),
            ("StepTask_WhenTheUpidHasNoTarget_ShouldLeaveTheTargetEmpty", StepTask_WhenTheUpidHasNoTarget_ShouldLeaveTheTargetEmpty),
            ("Elapsed_WhenStillRunningOrNotStarted_ShouldUseNowOrDash", Elapsed_WhenStillRunningOrNotStarted_ShouldUseNowOrDash),
            ("Interrupt_WhenAPhaseWasRunning_ShouldCloseItWithTheJob", Interrupt_WhenAPhaseWasRunning_ShouldCloseItWithTheJob),
            ("Interrupt_WhenTheStepHadNoTaskYet_ShouldSayItWasInterrupted", Interrupt_WhenTheStepHadNoTaskYet_ShouldSayItWasInterrupted),
            ("IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff (JobState.Ok, -91, true)", () => IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState.Ok, -91, true)),
            ("IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff (JobState.Interrupted, -91, true)", () => IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState.Interrupted, -91, true)),
            ("IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff (JobState.Ok, -89, false)", () => IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState.Ok, -89, false)),
            ("IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff (JobState.Running, -91, false)", () => IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState.Running, -91, false)),
            ("IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff (JobState.Pending, -91, false)", () => IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState.Pending, -91, false)),
            ("VisibleReadStates_ShouldBeTheFailuresOnly", VisibleReadStates_ShouldBeTheFailuresOnly),
            ("FinalState_WhenStepsHaveEnded_ShouldSummarizeThem (new[] { JobState.Ok, JobState.Ok }, JobState.Ok)", () => FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(new[] { JobState.Ok, JobState.Ok }, JobState.Ok)),
            ("FinalState_WhenStepsHaveEnded_ShouldSummarizeThem (new[] { JobState.Ok, JobState.Error }, JobState.Warning)", () => FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(new[] { JobState.Ok, JobState.Error }, JobState.Warning)),
            ("FinalState_WhenStepsHaveEnded_ShouldSummarizeThem (new[] { JobState.Warning, JobState.Error }, JobState.Warning)", () => FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(new[] { JobState.Warning, JobState.Error }, JobState.Warning)),
            ("FinalState_WhenStepsHaveEnded_ShouldSummarizeThem (new[] { JobState.Error, JobState.Error }, JobState.Error)", () => FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(new[] { JobState.Error, JobState.Error }, JobState.Error)),
            ("FinalState_WhenStepsHaveEnded_ShouldSummarizeThem (new[] { JobState.Ok, JobState.Warning }, JobState.Warning)", () => FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(new[] { JobState.Ok, JobState.Warning }, JobState.Warning)),
            ("FinalState_WhenCancelled_ShouldBeCancelledWhateverTheSteps", FinalState_WhenCancelled_ShouldBeCancelledWhateverTheSteps),
            ("RetentionCutoff_WhenDaysPositive_ShouldGoBackThatManyDays", RetentionCutoff_WhenDaysPositive_ShouldGoBackThatManyDays),
            ("RetentionCutoff_WhenAbsurdlyLong_ShouldStopAtACentury", RetentionCutoff_WhenAbsurdlyLong_ShouldStopAtACentury),
            ("""Elapsed_ShouldReadLikeAClock (0, "0 s")""", () => Elapsed_ShouldReadLikeAClock(0, "0 s")),
            ("""Elapsed_ShouldReadLikeAClock (42, "42 s")""", () => Elapsed_ShouldReadLikeAClock(42, "42 s")),
            ("""Elapsed_ShouldReadLikeAClock (185, "3 min")""", () => Elapsed_ShouldReadLikeAClock(185, "3 min")),
            ("""Elapsed_ShouldReadLikeAClock (7620, "2h07")""", () => Elapsed_ShouldReadLikeAClock(7620, "2h07")),
            ("StepTask_WhenNoTaskWasLaunched_ShouldBeNull (null)", () => StepTask_WhenNoTaskWasLaunched_ShouldBeNull(null)),
            ("""StepTask_WhenNoTaskWasLaunched_ShouldBeNull ("")""", () => StepTask_WhenNoTaskWasLaunched_ShouldBeNull("")),
            ("StepTask_WhenUpidIsNotProxmoxLike_ShouldLeaveTheNodeEmpty", StepTask_WhenUpidIsNotProxmoxLike_ShouldLeaveTheNodeEmpty),
            ("SafeOrigin_WhenTooLong_ShouldBeDropped", SafeOrigin_WhenTooLong_ShouldBeDropped),
            ("""MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome (JobState.Waiting, "Maintenance de pve1 : en attente d'une décision")""", () => MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome(JobState.Waiting, "Maintenance de pve1 : en attente d'une décision")),
            ("""MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome (JobState.Ok, "Maintenance de pve1 : terminée")""", () => MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome(JobState.Ok, "Maintenance de pve1 : terminée")),
            ("""MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome (JobState.Interrupted, "Maintenance de pve1 : interrompue")""", () => MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome(JobState.Interrupted, "Maintenance de pve1 : interrompue")),
            ("MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome (JobState.Running, null)", () => MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome(JobState.Running, null)),
            ("MaintenanceNotice_WhenOtherTool_ShouldBeNull", MaintenanceNotice_WhenOtherTool_ShouldBeNull),
            ("HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest (false, new string[0], true)", () => HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest(false, Array.Empty<string>(), true)),
            ("HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest (true, new string[0], false)", () => HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest(true, Array.Empty<string>(), false)),
            ("HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest (false, new[] { ToolIds.Evacuate }, true)", () => HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest(false, new[] { ToolIds.Evacuate }, true)),
            ("HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest (false, new[] { ToolIds.Evacuate, ToolIds.ReportRead }, false)", () => HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest(false, new[] { ToolIds.Evacuate, ToolIds.ReportRead }, false)),
            ("PreviousRun_WhenNoEarlierRun_ShouldBeNull", PreviousRun_WhenNoEarlierRun_ShouldBeNull),
            ("PreviousRun_WhenMaintenanceChecksDifferBetweenRuns_ShouldTakeTheLatestRunOfTheSameNode", PreviousRun_WhenMaintenanceChecksDifferBetweenRuns_ShouldTakeTheLatestRunOfTheSameNode),
            ("PreviousSearch_WhenMaintenance_ShouldSearchTheTitleNotTheFirstCheck", PreviousSearch_WhenMaintenance_ShouldSearchTheTitleNotTheFirstCheck),
            ("PreviousRun_WhenSameTitleButOtherSteps_ShouldIgnoreItAndMatchTheSameTarget", PreviousRun_WhenSameTitleButOtherSteps_ShouldIgnoreItAndMatchTheSameTarget),
            ("""RequesterMail_ShouldKeepOnlyARealAddress ("claude", null)""", () => RequesterMail_ShouldKeepOnlyARealAddress("claude", null)),
            ("""RequesterMail_ShouldKeepOnlyARealAddress ("system", null)""", () => RequesterMail_ShouldKeepOnlyARealAddress("system", null)),
            ("""RequesterMail_ShouldKeepOnlyARealAddress ("", null)""", () => RequesterMail_ShouldKeepOnlyARealAddress("", null)),
            ("RequesterMail_ShouldKeepOnlyARealAddress (null, null)", () => RequesterMail_ShouldKeepOnlyARealAddress(null, null)),
            ("""RequesterMail_ShouldKeepOnlyARealAddress (" paul@acme.example.com ", "paul@acme.example.com")""", () => RequesterMail_ShouldKeepOnlyARealAddress(" paul@acme.example.com ", "paul@acme.example.com")),
            ("RetentionCutoff_WhenZeroOrNegative_ShouldDisableThePurge (0)", () => RetentionCutoff_WhenZeroOrNegative_ShouldDisableThePurge(0)),
            ("RetentionCutoff_WhenZeroOrNegative_ShouldDisableThePurge (-5)", () => RetentionCutoff_WhenZeroOrNegative_ShouldDisableThePurge(-5)),
            ("PagePath_ShouldEscapeTheJobId", PagePath_ShouldEscapeTheJobId));

        void LiftWarning_WhenTheConditionIsSettled_ShouldTurnTheWarningStepOkAndLetTheJobEndOk()
        {
            var kind = JobRules.NodeNotEmptyKind("pve-demo1");
            var warned = Step(1, JobState.Warning) with { Message = "1 VM en marche restera sur pve-demo1", WarningKind = kind };
            var other = Step(2, JobState.Warning) with { Message = "Ceph en HEALTH_WARN" };
            var elsewhere = Step(3, JobState.Warning) with { Message = "1 VM restera sur pve-demo2", WarningKind = JobRules.NodeNotEmptyKind("pve-demo2") };

            var steps = new[] { warned, other, elsewhere }.Select(s => JobRules.LiftWarning(s, kind, "Plus aucune VM en marche sur pve-demo1.")).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(steps[0].State, Is.EqualTo(JobState.Ok), "la VM est partie : plus d'avertissement");
                Assert.That(steps[0].Message, Does.Contain("Plus aucune VM"));
                Assert.That(steps[1].State, Is.EqualTo(JobState.Warning), "un autre avertissement reste");
                Assert.That(steps[2].State, Is.EqualTo(JobState.Warning), "un autre nœud n'est pas concerné");
                Assert.That(JobRules.FinalState([steps[0], Step(4, JobState.Ok)], cancelled: false), Is.EqualTo(JobState.Ok), "le job ne finit plus « Avec avertissements »");
            });
        }

        void Interrupt_ShouldFailRunningStepsAndSkipPendingOnes()
        {
            var job = Job(JobState.Running, Step(0, JobState.Ok, ended: _Now.AddMinutes(-8)), Step(1, JobState.Running, "UPID:pve-node-02:1:2:3:qmigrate:101:x:"),
                Step(2, JobState.Pending));

            var interrupted = JobRules.Interrupt(job, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(interrupted.State, Is.EqualTo(JobState.Interrupted));
                Assert.That(interrupted.IsFinished, Is.True, "un job interrompu ne bloque plus rien (labo)");
                Assert.That(interrupted.EndedAt, Is.EqualTo(_Now));
                Assert.That(interrupted.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error, JobState.Skipped }));
                // Task already launched: it went on without the application (without this, successful restarts passed for failures).
                Assert.That(interrupted.Steps[1].Message, Is.EqualTo(Messages.Jobs_StepInterruptedTaskLaunched));
                Assert.That(interrupted.Steps[1].EndedAt, Is.EqualTo(_Now));
                Assert.That(interrupted.Steps[1].Upid, Is.Not.Null, "l'UPID reste : sa tâche dit si l'opération a abouti");
                Assert.That(interrupted.Steps[0].EndedAt, Is.EqualTo(_Now.AddMinutes(-8)), "une étape finie ne change pas");
                Assert.That(interrupted.Done, Is.EqualTo(2), "the step never started is not over");
                Assert.That(interrupted.Failed, Is.EqualTo(1));
            });
        }

        void Interrupt_WhenTheJobWaitsForAPerson_ShouldFailTheWaitingStepAndSkipUnplannedPhases()
        {
            var job = Job(JobState.Waiting, Step(0, JobState.Ok) with { Phase = 0 }, Step(1, JobState.Waiting) with { Phase = 1 }) with
            {
                Phases =
                [
                    new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true },
                    new JobPhaseDto { Index = 1, Label = "Préparer", Planned = true, AwaitingDecision = true },
                    new JobPhaseDto { Index = 2, Label = "Évacuer" }
                ]
            };

            var interrupted = JobRules.Interrupt(job, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(interrupted.State, Is.EqualTo(JobState.Interrupted));
                Assert.That(interrupted.Steps[1].State, Is.EqualTo(JobState.Error));
                Assert.That(interrupted.Phases.Select(p => p.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error, JobState.Skipped }));
                Assert.That(interrupted.Phases[1].AwaitingDecision, Is.False);
            });
        }

        void StepTask_ShouldReadTheNodeFromTheUpid()
        {
            var step = Step(1, JobState.Error, "UPID:pve-node-02:0000A1B2:00C0FFEE:66FC1234:qmigrate:101:wilco@pve!wilco:", _Now.AddMinutes(-5),
                _Now) with { Message = "migration aborted" };

            var task = JobRules.StepTask(Job(JobState.Warning, step), step)!;

            Assert.Multiple(() =>
            {
                Assert.That(task.Node, Is.EqualTo("pve-node-02"));
                Assert.That(task.Upid, Is.EqualTo(step.Upid));
                Assert.That(task.DatacenterId, Is.EqualTo("dc1"));
                Assert.That(task.Description, Is.EqualTo("Étape 1"));
                Assert.That(task.State, Is.EqualTo(TaskState.Error));
                Assert.That(task.ExitStatus, Is.EqualTo("migration aborted"));
                Assert.That(task.StartedAt, Is.EqualTo(_Now.AddMinutes(-5)));
                Assert.That(task.Type, Is.EqualTo("qmigrate"));
                Assert.That(task.TargetId, Is.EqualTo("101"), "la cible mène à la fiche de la VM");
                Assert.That(task.ProxmoxUser, Is.EqualTo("wilco@pve!wilco"));
            });
        }

        void Summary_ShouldCountStepsInsteadOfListingThem()
        {
            var summary = JobRules.Summary(Job(JobState.Warning, Step(0, JobState.Ok), Step(1, JobState.Error), Step(2, JobState.Skipped)) with
            {
                EndedAt = _Now
            });

            Assert.Multiple(() =>
            {
                Assert.That(summary.Id, Is.EqualTo("job1"));
                Assert.That(summary.Title, Is.EqualTo("Vider pve-node-03"));
                Assert.That(summary.DatacenterName, Is.EqualTo("Paris DC1"));
                Assert.That(summary.RequestedBy, Is.EqualTo("alice@example.com"));
                Assert.That(summary.EndedAt, Is.EqualTo(_Now));
                Assert.That(summary.State, Is.EqualTo(JobState.Warning));
                Assert.That((summary.StepCount, summary.DoneCount, summary.FailedCount), Is.EqualTo((3, 2, 1)));
                Assert.That(summary.IsFinished, Is.True);
            });
        }

        void NotLaunched_WhenTheJobStoppedBeforeItsLastPhases_ShouldCountEveryNeverPlannedPhase()
        {
            // Maintenance interrupted at the go-ahead of "Evacuate" (ring 2/7): "1 not started" while 5 subtasks are not done.
            var phases = Enumerable.Range(0, 7).Select(i => new JobPhaseDto
            {
                Index = i, Label = $"P{i}", Planned = i <= 2, State = i < 2 ? JobState.Ok : i == 2 ? JobState.Cancelled : JobState.Skipped
            }).ToList();
            var job = Job(JobState.Interrupted, Step(1, JobState.Ok) with { Phase = 0 }, Step(2, JobState.Ok) with { Phase = 1 }, Step(3, JobState.Cancelled) with { Phase = 2 })
                with { Phases = phases, EndedAt = _Now };

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.NotLaunched(job), Is.EqualTo(5), "le feu vert + 4 sous-tâches jamais planifiées");
                Assert.That(JobRules.StepsOutcome(job), Is.EqualTo("5 non lancées"));
                Assert.That(JobRules.NotLaunched(job with { State = JobState.Running, EndedAt = null }), Is.EqualTo(1), "en cours : les suivantes ne sont qu'en attente");
            });

            // Resume interrupted again before phase 3; the step the 1st run had left there ("not started,
            // resume") is not added to the subtask never rescheduled: 5, not 6.
            var resumedTwice = job with { Steps = [.. job.Steps, Step(4, JobState.Skipped) with { Phase = 3, Resumed = true }] };
            Assert.That(JobRules.NotLaunched(resumedTwice), Is.EqualTo(5), "le dernier passage seulement");

            // "3/10 · Interrupted" with two interrupted steps in the 4th subtask: 7 not started, not 8.
            var ten = Enumerable.Range(0, 10).Select(i => new JobPhaseDto
            {
                Index = i, Label = $"P{i}", Planned = i <= 3, State = i < 3 ? JobState.Ok : i == 3 ? JobState.Cancelled : JobState.Skipped
            }).ToList();
            var interrupted = Job(JobState.Cancelled, Step(1, JobState.Ok) with { Phase = 0 }, Step(2, JobState.Ok) with { Phase = 1 },
                    Step(3, JobState.Ok) with { Phase = 2 }, Step(4, JobState.Cancelled) with { Phase = 3 }, Step(5, JobState.Cancelled) with { Phase = 3 })
                with { Phases = ten, EndedAt = _Now };
            Assert.That((JobPhases.Progress(interrupted), JobRules.StepsOutcome(interrupted)), Is.EqualTo(((3, 10), "7 non lancées")));
        }

        void NotLaunched_WhenAResumedJobFinishedItsPhases_ShouldNotCountTheStepLeftByTheFirstRun()
        {
            // "Resume at Bring back"; the Evacuate check, left "not started" on the 1st run, no longer counts at 3/3.
            var phases = Enumerable.Range(0, 2).Select(i => new JobPhaseDto { Index = i, Label = $"P{i}", Planned = true, State = JobState.Ok }).ToList();
            var job = Job(JobState.Ok, Step(1, JobState.Ok) with { Phase = 0 }, Step(2, JobState.Skipped) with { Phase = 0 }, Step(3, JobState.Ok) with { Phase = 1 })
                with { Phases = phases, EndedAt = _Now };

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.NotLaunched(job), Is.EqualTo(0), "2/2 sous-tâches faites, aucune non lancée (un seul compteur)");
                Assert.That(JobRules.NotLaunched(job with { ResumedAt = _Now }), Is.EqualTo(0));
                // PO's decision: the check left "not started" cuts the subtask ("Interrupted" in the tree): the header no longer counts it as
                // done and names it ("1/2 · 1 interrupted"), without "not started" on top.
                Assert.That(JobPhases.Progress(job with { ResumedAt = _Now }), Is.EqualTo((1, 2)));
                Assert.That(JobRules.StepsOutcome(job with { ResumedAt = _Now }), Is.EqualTo("1 interrompue"));
            });
        }

        void StepsOutcome_WhenAStepWasPassedWhileRunning_ShouldCountItPassedNotUnlaunched()
        {
            // guac-demo skipped at 30% of the copy was counted as "1 not started" although it had started.
            var passed = Step(2, JobState.Skipped, started: _Now.AddMinutes(-5)) with { Passed = true };
            var job = Job(JobState.Warning, Step(1, JobState.Ok), passed, Step(3, JobState.Skipped));
            var line = JobRules.Summary(job);

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.NotLaunched(job), Is.EqualTo(1), "seule l'étape jamais lancée");
                Assert.That(JobRules.Passed(job), Is.EqualTo(1));
                Assert.That(JobRules.StepsOutcome(job), Is.EqualTo("1 non lancée · 1 passée"));
                Assert.That(JobRules.StepsOutcome(line), Is.EqualTo("1 non lancée · 1 passée"));
                Assert.That(JobRules.StepsOutcome(Job(JobState.Warning, Step(1, JobState.Ok), passed)), Is.EqualTo("1 passée"));
            });
        }

        void SafeOrigin_ShouldKeepOnlyRelativePathsOfTheApplication()
        {
            var fautes = new List<string>();
            foreach (var (origin, expected) in SafeOrigin_ShouldKeepOnlyRelativePathsOfTheApplicationCases)
            {
                try { Check(origin, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({origin}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? origin, string? expected)
            {
                Assert.That(JobRules.SafeOrigin(origin), Is.EqualTo(expected));
            }
        }

        void NamesNode_ShouldMatchTheWholeNodeNameOnly()
        {
            var fautes = new List<string>();
            foreach (var (title, node, expected) in NamesNode_ShouldMatchTheWholeNodeNameOnlyCases)
            {
                try { Check(title, node, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({title}, {node}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string title, string node, bool expected)
            {
                Assert.That(JobRules.NamesNode(title, node), Is.EqualTo(expected));
            }
        }

        void Summary_ShouldGiveThePhaseCountAndTheCurrentPhase()
        {
            var job = Job(JobState.Running, Step(0, JobState.Ok) with { Phase = 0 }, Step(1, JobState.Running) with { Phase = 1 }) with
            {
                Phases = [new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true }, new JobPhaseDto { Index = 1, Label = "Évacuer", Planned = true }]
            };

            var summary = JobRules.Summary(job);

            Assert.Multiple(() =>
            {
                Assert.That(summary.PhaseCount, Is.EqualTo(2));
                Assert.That(summary.CurrentPhase, Is.EqualTo("Évacuer"));
            });
        }

        void StepsOutcome_WhenAFinishedJobHasFailedAndSkippedSteps_ShouldSayItInsteadOfAllDone()
        {
            // The summary said "3/3 steps done" although one step failed and two were not started.
            var job = Job(JobState.Error, Step(1, JobState.Error), Step(2, JobState.Skipped), Step(3, JobState.Skipped));

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.StepsOutcome(job), Is.EqualTo("1 en échec · 2 non lancées"));
                Assert.That(JobRules.StepsOutcome(Job(JobState.Error, Step(1, JobState.Ok), Step(2, JobState.Skipped))), Is.EqualTo("1 non lancée"));
                Assert.That(JobRules.StepsOutcome(Job(JobState.Ok, Step(1, JobState.Ok), Step(2, JobState.Ok))), Is.Null, "tout est fait : « étapes terminées »");
                Assert.That(JobRules.StepsOutcome(Job(JobState.Running, Step(1, JobState.Error))), Is.Null, "en cours : rien à conclure");
            });
        }

        void StepsOutcome_WhenTheListLineOfAJobIsBuilt_ShouldSayTheSameAsTheWindow()
        {
            // The list said "3 / 3 · 1 failure", the dialog "1 failed · 2 not started".
            var job = Job(JobState.Error, Step(1, JobState.Error), Step(2, JobState.Skipped), Step(3, JobState.Skipped));
            var line = JobRules.Summary(job);

            Assert.Multiple(() =>
            {
                Assert.That(line.SkippedCount, Is.EqualTo(2));
                Assert.That(JobRules.StepsOutcome(line), Is.EqualTo(JobRules.StepsOutcome(job)).And.EqualTo("1 en échec · 2 non lancées"));
                Assert.That(JobRules.StepsOutcome(JobRules.Summary(Job(JobState.Ok, Step(1, JobState.Ok)))), Is.Null, "tout fait : la liste garde « 1 / 1 »");
            });
        }

        void StepProgressTask_WhenTheHaLaunchedTheRealMigration_ShouldReadItsLogInsteadOfHamigrate()
        {
            var step = Step(1, JobState.Running, "UPID:pve-node-02:0000A1B2:00C0FFEE:66FC1234:hamigrate:101:wilco@pve!wilco:", _Now.AddMinutes(-1), null);
            var followed = step with { ProgressUpid = "UPID:pve-node-02:0000B1C2:00C0FFEF:66FC1240:qmigrate:101:root@pam:" };

            Assert.Multiple(() =>
            {
                Assert.That(JobRules.StepProgressTask(Job(JobState.Running, step), step)!.Type, Is.EqualTo("hamigrate"), "pas encore trouvée : la tâche de l'étape");
                Assert.That(JobRules.StepProgressTask(Job(JobState.Running, followed), followed)!.Upid, Is.EqualTo(followed.ProgressUpid));
                Assert.That(JobRules.StepProgressTask(Job(JobState.Running, followed), followed)!.Type, Is.EqualTo("qmigrate"), "son journal porte l'avancement");
            });
        }

        void StepTask_WhenTheUpidComesFromAPbs_ShouldReadItsExtraField()
        {
            var step = Step(0, JobState.Ok, "UPID:pbs:000004E3:00001234:00000001:66FC1234:garbage_collection:backups:root@pam:");

            var task = JobRules.StepTask(Job(JobState.Ok, step), step)!;

            Assert.Multiple(() =>
            {
                Assert.That(task.Type, Is.EqualTo("garbage_collection"));
                Assert.That(task.TargetId, Is.EqualTo("backups"));
                Assert.That(task.ProxmoxUser, Is.EqualTo("root@pam"));
            });
        }

        void PreviousRun_WhenSeveralEarlierRunsOfTheSameTarget_ShouldTakeTheLatestFinishedOne()
        {
            var job = Job(JobState.Running);
            var history = new[]
            {
                Summary("old", _Now.AddDays(-9)), Summary("last", _Now.AddDays(-2), JobState.Error), Summary("later", _Now.AddMinutes(5)),
                Summary("running", _Now.AddDays(-1), JobState.Running), Summary("other-node", _Now.AddDays(-1), title: "Vider pve-node-04"),
                Summary("other-tool", _Now.AddDays(-1), tool: ToolIds.Relocation), Summary("job1", _Now.AddDays(-3))
            };

            Assert.That(JobRules.PreviousRun(job, history)?.Id, Is.EqualTo("last"));
        }

        void StepTask_WhenTheUpidHasNoTarget_ShouldLeaveTheTargetEmpty()
        {
            var step = Step(0, JobState.Ok, "UPID:pve-node-02:0000A1B2:00C0FFEE:66FC1234:aptupdate::root@pam:");

            var task = JobRules.StepTask(Job(JobState.Ok, step), step)!;

            Assert.Multiple(() =>
            {
                Assert.That(task.Type, Is.EqualTo("aptupdate"));
                Assert.That(task.TargetId, Is.Null);
            });
        }

        void Elapsed_WhenStillRunningOrNotStarted_ShouldUseNowOrDash()
        {
            Assert.Multiple(() =>
            {
                Assert.That(JobRules.Elapsed(_Now.AddSeconds(-30), null, _Now), Is.EqualTo("30 s"));
                Assert.That(JobRules.Elapsed(null, null, _Now), Is.EqualTo("—"));
                Assert.That(JobRules.Elapsed(_Now.AddSeconds(5), null, _Now), Is.EqualTo("0 s"), "horloges décalées : jamais négatif");
            });
        }

        void Interrupt_WhenAPhaseWasRunning_ShouldCloseItWithTheJob()
        {
            var job = Job(JobState.Running, Step(0, JobState.Ok) with { Phase = 0 }, Step(1, JobState.Running) with { Phase = 1 }) with
            {
                Phases =
                [
                    new JobPhaseDto { Index = 0, Label = "Vérifications", Planned = true, StartedAt = _Now.AddMinutes(-9), EndedAt = _Now.AddMinutes(-8) },
                    new JobPhaseDto { Index = 1, Label = "Évacuer", Planned = true, StartedAt = _Now.AddMinutes(-8) },
                    new JobPhaseDto { Index = 2, Label = "Récupérer" }
                ]
            };

            var now = JobRules.Interrupt(job, _Now);
            var endedBefore = JobRules.Interrupt(job with { EndedAt = _Now.AddMinutes(-2) }, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(now.Phases.Select(p => p.EndedAt), Is.EqualTo(new DateTimeOffset?[] { _Now.AddMinutes(-8), _Now, null }), "closed one unchanged, running one closed, never started one without an end");
                Assert.That(endedBefore.Phases[1].EndedAt, Is.EqualTo(_Now.AddMinutes(-2)), "the end of the job, not the time of the restart");
            });
        }

        void Interrupt_WhenTheStepHadNoTaskYet_ShouldSayItWasInterrupted()
        {
            var interrupted = JobRules.Interrupt(Job(JobState.Running, Step(0, JobState.Running), Step(1, JobState.Waiting)), _Now);

            Assert.That(interrupted.Steps.Select(s => s.Message), Is.All.EqualTo(Messages.Jobs_StepInterrupted), "aucune tâche Proxmox lancée");
        }

        void IsExpired_ShouldPurgeOnlyFinishedJobsStartedBeforeTheCutoff(JobState state, int startedDaysAgo, bool expected)
        {
            var job = Job(state) with { StartedAt = _Now.AddDays(startedDaysAgo) };

            Assert.That(JobRules.IsExpired(job, _Now.AddDays(-90)), Is.EqualTo(expected));
        }

        void VisibleReadStates_ShouldBeTheFailuresOnly() =>
            Assert.That(JobRules.VisibleReadStates, Is.EquivalentTo(new[] { JobState.Error, JobState.Warning, JobState.Interrupted }),
                "relecture en échec toujours visible ; réussie, en cours ou interrompue à la demande : masquée");

        void FinalState_WhenStepsHaveEnded_ShouldSummarizeThem(JobState[] steps, JobState expected) =>
            Assert.That(JobRules.FinalState(steps.Select((s, i) => Step(i, s)).ToList(), cancelled: false), Is.EqualTo(expected));

        void FinalState_WhenCancelled_ShouldBeCancelledWhateverTheSteps() =>
            Assert.That(JobRules.FinalState([Step(0, JobState.Error), Step(1, JobState.Skipped)], cancelled: true), Is.EqualTo(JobState.Cancelled));

        void RetentionCutoff_WhenDaysPositive_ShouldGoBackThatManyDays() =>
            Assert.That(JobRules.RetentionCutoff(_Now, 90), Is.EqualTo(_Now.AddDays(-90)));

        void RetentionCutoff_WhenAbsurdlyLong_ShouldStopAtACentury() =>
            Assert.That(JobRules.RetentionCutoff(_Now, int.MaxValue), Is.EqualTo(_Now.AddDays(-JobRules.MaxRetentionDays)));

        void Elapsed_ShouldReadLikeAClock(int seconds, string expected) =>
            Assert.That(JobRules.Elapsed(_Now, _Now.AddSeconds(seconds), _Now.AddDays(1)), Is.EqualTo(expected));

        void StepTask_WhenNoTaskWasLaunched_ShouldBeNull(string? upid) =>
            Assert.That(JobRules.StepTask(Job(JobState.Ok), Step(0, JobState.Ok, upid)), Is.Null);

        void StepTask_WhenUpidIsNotProxmoxLike_ShouldLeaveTheNodeEmpty() =>
            Assert.That(JobRules.StepTask(Job(JobState.Ok), Step(0, JobState.Ok, "pas-un-upid"))!.Node, Is.Empty);

        void SafeOrigin_WhenTooLong_ShouldBeDropped() =>
            Assert.That(JobRules.SafeOrigin("/" + new string('a', JobRules.MaxOriginLength)), Is.Null);

        void MaintenanceNotice_WhenMaintenanceJobState_ShouldNameOutcome(JobState state, string? expected) =>
            Assert.That(JobRules.MaintenanceNotice(Job(state) with { Tool = ToolIds.Maintenance, Title = "Maintenance de pve1" }), Is.EqualTo(expected));

        void MaintenanceNotice_WhenOtherTool_ShouldBeNull() =>
            Assert.That(JobRules.MaintenanceNotice(Job(JobState.Ok) with { Tool = ToolIds.Evacuate }), Is.Null);

        void HidesReads_WhenFilterOrToolChosen_ShouldShowThemOnlyOnRequest(bool includeReads, string[] tools, bool expected) =>
            Assert.That(JobRules.HidesReads(includeReads, tools), Is.EqualTo(expected));

        void PreviousRun_WhenSameTitleButOtherSteps_ShouldIgnoreItAndMatchTheSameTarget()
        {
            static JobStepDto Named(string label) => new() { Index = 0, Label = label };
            var job = Job(JobState.Running, Named("Migrer web1"), Named("Migrer web2")) with { Title = "Migrer 2 VM vers pve2" };
            var sameTarget = JobRules.Summary(Job(JobState.Ok, Named("Migrer web2"), Named("Migrer web1")) with
                { Id = "same", Title = "Migrer 2 VM vers pve3", StartedAt = _Now.AddDays(-3), EndedAt = _Now.AddDays(-3) });
            var otherVms = JobRules.Summary(Job(JobState.Ok, Named("Migrer db1"), Named("Migrer db2")) with
                { Id = "other", Title = "Migrer 2 VM vers pve2", StartedAt = _Now.AddDays(-1), EndedAt = _Now.AddDays(-1) });

            Assert.That(JobRules.PreviousRun(job, [otherVms, sameTarget])?.Id, Is.EqualTo("same"));
        }

        void PreviousRun_WhenMaintenanceChecksDifferBetweenRuns_ShouldTakeTheLatestRunOfTheSameNode()
        {
            static JobStepDto Named(string label) => new() { Index = 0, Label = label };
            // The checks depend on the node state: the recent run does not have the same steps as the current one nor the very old one.
            var job = Job(JobState.Running, Named("Console de secours"), Named("Quorum"), Named("Ceph")) with
                { Tool = ToolIds.Maintenance, Title = "Maintenance de pve-demo1 : évacuer, récupérer" };
            var old = JobRules.Summary(Job(JobState.Ok, Named("Console de secours"), Named("Quorum"), Named("Ceph")) with
                { Id = "old", Tool = ToolIds.Maintenance, Title = "Maintenance de pve-demo1 : évacuer, récupérer", StartedAt = _Now.AddDays(-4), EndedAt = _Now.AddDays(-4) });
            var recent = JobRules.Summary(Job(JobState.Ok, Named("Quorum"), Named("Ceph"), Named("Droits")) with
                { Id = "recent", Tool = ToolIds.Maintenance, Title = "Maintenance de pve-demo1 : évacuer, récupérer", StartedAt = _Now.AddDays(-1), EndedAt = _Now.AddDays(-1) });
            var otherNode = JobRules.Summary(Job(JobState.Ok, Named("Quorum")) with
                { Id = "other", Tool = ToolIds.Maintenance, Title = "Maintenance de pve-demo2 : évacuer, récupérer", StartedAt = _Now.AddHours(-5), EndedAt = _Now.AddHours(-5) });

            Assert.That(JobRules.PreviousRun(job, [old, recent, otherNode])?.Id, Is.EqualTo("recent"));
        }

        void PreviousSearch_WhenMaintenance_ShouldSearchTheTitleNotTheFirstCheck() =>
            Assert.That(JobRules.PreviousSearch(Job(JobState.Running, new JobStepDto { Index = 0, Label = "Console de secours" }) with
                { Tool = ToolIds.Maintenance, Title = "Maintenance de pve-demo1 : évacuer" }), Is.EqualTo("Maintenance de pve-demo1 : évacuer"));

        void PreviousRun_WhenNoEarlierRun_ShouldBeNull() =>
            Assert.That(JobRules.PreviousRun(Job(JobState.Running), [Summary("later", _Now.AddMinutes(5))]), Is.Null);

        void RequesterMail_ShouldKeepOnlyARealAddress(string? requestedBy, string? expected) =>
            Assert.That(JobRules.RequesterMail(requestedBy), Is.EqualTo(expected));

        void RetentionCutoff_WhenZeroOrNegative_ShouldDisableThePurge(int days) => Assert.That(JobRules.RetentionCutoff(_Now, days), Is.Null);

        void PagePath_ShouldEscapeTheJobId() => Assert.That(JobRules.PagePath("a b"), Is.EqualTo("/jobs/a%20b"));
    }

    private static readonly (string? origin, string? expected)[] SafeOrigin_ShouldKeepOnlyRelativePathsOfTheApplicationCases =
    [
        ("/tools?dc=dc1&tool=evacuate&choice=pve-node-03", "/tools?dc=dc1&tool=evacuate&choice=pve-node-03"),
        ("  /lab/environments/abc  ", "/lab/environments/abc"),
        ("https://evil.example/", null),
        ("//evil.example/", null),
        ("/\\evil.example/", null),
        ("javascript:alert(1)", null),
        ("/tools\nSet-Cookie: x", null),
        ("", null),
        (null, null),
    ];

    private static JobSummaryDto Summary(string id, DateTimeOffset started, JobState state = JobState.Ok, string title = "Vider pve-node-03", string tool = ToolIds.Evacuate) => new()
    {
        Id = id, Tool = tool, Title = title, DatacenterId = "dc1", DatacenterName = "Paris DC1", RequestedBy = "alice@example.com",
        StartedAt = started, EndedAt = started.AddMinutes(12), State = state
    };

    private static readonly (string title, string node, bool expected)[] NamesNode_ShouldMatchTheWholeNodeNameOnlyCases =
    [
        ("Maintenance de pve1 : évacuer, mettre à jour", "pve1", true),
        ("Vider pve1", "pve1", true),
        ("Ramener les VM sur PVE1.", "pve1", true),
        ("Vider pve10", "pve1", false),
        ("Vider pve1-bis", "pve1", false),
        ("Vider xpve1", "pve1", false),
        ("Rééquilibrer la RAM", "pve1", false),
    ];
}
