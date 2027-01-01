using Entities.Constants;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Job engine with subtasks, without database or Proxmox: order and planning at the start of each subtask, manual action
///     ("Done", "Skip"), decision after a blocking failure ("continue anyway", interruption), refusal of an unarmed person.
/// </summary>
[TestFixture]
[Category("Slow")]
public sealed class JobRunnerPhasesTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");
    private static readonly AppUser _Admin = new("user:bob", "bob@example.com", [], null, "corr-2");

    private IArmingService _Arming = null!;
    private IAuditService _Audit = null!;
    private IJobRepository _Store = null!;
    private INotificationService _Notifications = null!;

    [SetUp]
    public void SetUp()
    {
        _Arming = Substitute.For<IArmingService>();
        _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        _Audit = Substitute.For<IAuditService>();
        _Store = Substitute.For<IJobRepository>();
        _Notifications = Substitute.For<INotificationService>();
    }

    /// <summary>Answered "Done", then stopped while its check goes on: it was no longer waiting for the action.</summary>
    [Test]
    public async Task Cancel_WhenTheManualActionWasAlreadyAnswered_ShouldNotSayItWasStillWaiting()
    {
        var runner = Runner();
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        JobPhase[] phases = [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"), async _ =>
        {
            checking.SetResult();
            await stopped.Task;
            throw new OperationCanceledException();
        })])];
        var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
        await WaitAsync(runner, started.Id, j => j.IsWaiting);

        await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _User);
        await checking.Task;
        runner.Cancel(started.Id);
        stopped.SetResult();
        var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

        Assert.That((done.Steps[0].State, done.Steps[0].Message), Is.EqualTo((JobState.Cancelled, Messages.SousTaches_Manual_CancelledAfter)));
    }

    [Test]
    public async Task ChoixManuelRefuseSiRoleSeulementSurAutreDatacenter()
    {
        var runner = Runner();
        var haOperator = new AppUser("user:carol", "carol@example.com", [UserRoles.HaVm.Split(',')[^1]], null, "corr-3");
        string? answer = null;
        JobStep[] steps =
        [
            new JobStep("db (102) pve1 → pve2", async (context, _) =>
            {
                answer = await context.AskAsync(new JobManualAction("Service HA de db en erreur.")
                {
                    Choices = HaRepairRules.Choices(withUpdate: true),
                    ChoiceRoles = new Dictionary<string, string>(StringComparer.Ordinal) { [HaRepairRules.LeaveAndMove] = UserRoles.HaVm }
                });
                return null;
            })
        ];
        var asked = new List<string>();

        var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, steps, 1);
        await WaitAsync(runner, started.Id, j => j.IsWaiting);
        // The role is held, but on another datacenter: the scope check refuses.
        var refused = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, haOperator, HaRepairRules.LeaveAndMove,
            (function, _) =>
            {
                asked.Add(function);
                throw ApiException.Forbidden("hors périmètre");
            }));
        var still = await WaitAsync(runner, started.Id, j => j.IsWaiting);
        // Without a scope check provided, a reserved choice is refused (never opened by omission).
        var unchecked_ = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, haOperator, HaRepairRules.LeaveAndMove));
        await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, haOperator, HaRepairRules.LeaveAndMove, (function, _) => asked.Add(function));
        await WaitAsync(runner, started.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(refused!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(still.Steps[0].Manual!.Choice, Is.Null, "la question reste posée");
            Assert.That(unchecked_!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(asked, Is.All.EqualTo(Capabilities.VmHa), "la fonction réservée est contrôlée sur le datacenter du job");
            Assert.That(answer, Is.EqualTo(HaRepairRules.LeaveAndMove));
        });
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("RunManualAsync_WhenDetectTurnsTrue_ShouldEndOkDetectedWithoutAnAnswer", RunManualAsync_WhenDetectTurnsTrue_ShouldEndOkDetectedWithoutAnAnswer),
            ("StartPhasesAsync_WhenAPhaseIsSkippedAtItsTurn_ShouldNeitherPlanNorRunItAndKeepTheGroups", StartPhasesAsync_WhenAPhaseIsSkippedAtItsTurn_ShouldNeitherPlanNorRunItAndKeepTheGroups),
            ("AskAsync_WhenAStepAsksAQuestion_ShouldWaitWithItsChoicesThenResumeWithTheChosenOne", AskAsync_WhenAStepAsksAQuestion_ShouldWaitWithItsChoicesThenResumeWithTheChosenOne),
            ("ResolveManualAsync_WhenTheHaChoiceIsMadeWithoutTheHaRight_ShouldRefuse403AndKeepTheQuestion", ResolveManualAsync_WhenTheHaChoiceIsMadeWithoutTheHaRight_ShouldRefuse403AndKeepTheQuestion),
            ("AlwaysClosing_WhenTheJobIsInterruptedDuringAWait_ShouldRunWhileTheRestIsNotLaunched", AlwaysClosing_WhenTheJobIsInterruptedDuringAWait_ShouldRunWhileTheRestIsNotLaunched),
            ("WithPrevious_WhenTheJobIsInterruptedDuringTheStepBefore_ShouldStillRunTheBoundStep", WithPrevious_WhenTheJobIsInterruptedDuringTheStepBefore_ShouldStillRunTheBoundStep),
            ("ManualAction_WhenConfirmedDone_ShouldResumeTheJobAndKeepWhoConfirmed", ManualAction_WhenConfirmedDone_ShouldResumeTheJobAndKeepWhoConfirmed),
            ("BlockingFailure_ShouldSuspendTheNextPhasesUntilAnAdminMakesTheJobContinue", BlockingFailure_ShouldSuspendTheNextPhasesUntilAnAdminMakesTheJobContinue),
            ("RunManualAsync_WhenDetectThrows_ShouldKeepWaitingUntilSomeoneAnswers", RunManualAsync_WhenDetectThrows_ShouldKeepWaitingUntilSomeoneAnswers),
            ("StartPhasesAsync_ShouldRunThePhasesInOrderAndPlanEachOneWhenItStarts", StartPhasesAsync_ShouldRunThePhasesInOrderAndPlanEachOneWhenItStarts),
            ("AlwaysClosing_WhenAnHttpTimeoutCancelsItAfterAnInterruption_ShouldFailRatherThanSayInterrupted", AlwaysClosing_WhenAnHttpTimeoutCancelsItAfterAnInterruption_ShouldFailRatherThanSayInterrupted),
            ("BlockingFailure_WhenTheJobIsInterrupted_ShouldEndInErrorWithoutRunningTheNextPhase", BlockingFailure_WhenTheJobIsInterrupted_ShouldEndInErrorWithoutRunningTheNextPhase),
            ("GuardStep_WhenItFails_ShouldNotLaunchTheNextStepsOfItsPhase", GuardStep_WhenItFails_ShouldNotLaunchTheNextStepsOfItsPhase),
            ("StepContext_ShouldKeepTheOutputAndTurnAWarningIntoAPartialFailure", StepContext_ShouldKeepTheOutputAndTurnAWarningIntoAPartialFailure),
            ("RunningStep_ShouldHoldTheArmingForTheJobOnlyAndReleaseItAtTheEnd", RunningStep_ShouldHoldTheArmingForTheJobOnlyAndReleaseItAtTheEnd),
            ("ResolveManualAsync_WhenSkipIsNotAllowedOrNothingWaits_ShouldRefuse", ResolveManualAsync_WhenSkipIsNotAllowedOrNothingWaits_ShouldRefuse),
            ("ManualAction_WhenNobodyAnswersWithinTheMaximumWait_ShouldInterruptTheJob", ManualAction_WhenNobodyAnswersWithinTheMaximumWait_ShouldInterruptTheJob),
            ("AskAsync_WhenNobodyAnswersAQuestionWithADefault_ShouldTakeTheDefaultAuditItAndGoOn", AskAsync_WhenNobodyAnswersAQuestionWithADefault_ShouldTakeTheDefaultAuditItAndGoOn),
            ("AlwaysClosing_WhenAGuardFails_ShouldRunWhileOtherClosingStepsDoNot", AlwaysClosing_WhenAGuardFails_ShouldRunWhileOtherClosingStepsDoNot),
            ("MaxDuration_WhenAStepWaitsLongerThanItsOwnLimit_ShouldFailWithAClearMessage", MaxDuration_WhenAStepWaitsLongerThanItsOwnLimit_ShouldFailWithAClearMessage),
            ("MaxDuration_WhenAQuestionIsAnsweredAfterTheLimit_ShouldNotCountTheWaitAndLetTheStepGoOn", MaxDuration_WhenAQuestionIsAnsweredAfterTheLimit_ShouldNotCountTheWaitAndLetTheStepGoOn),
            ("ResolveManualAsync_WhenTheResponderIsNotArmed_ShouldRefuseAndAuditTheRefusal", ResolveManualAsync_WhenTheResponderIsNotArmed_ShouldRefuseAndAuditTheRefusal),
            ("ResolveManualAsync_WhenTheLauncherArmingExpiredButTheJobHoldsIt_ShouldAnswerWithoutArmingButNotForAnotherPerson", ResolveManualAsync_WhenTheLauncherArmingExpiredButTheJobHoldsIt_ShouldAnswerWithoutArmingButNotForAnotherPerson),
            ("ResumePhasesAsync_WhenInterruptedByARestart_ShouldResumeWithoutArmingAndHoldTheJob", ResumePhasesAsync_WhenInterruptedByARestart_ShouldResumeWithoutArmingAndHoldTheJob),
            ("ResumePhasesAsync_WhenTheKeptArmingIsOver_ShouldAskForArming", ResumePhasesAsync_WhenTheKeptArmingIsOver_ShouldAskForArming),
            ("ResumePhasesAsync_WhenStoppedByThePerson_ShouldAskForArming", ResumePhasesAsync_WhenStoppedByThePerson_ShouldAskForArming),
            ("PlanFailure_ShouldFailThePhaseWithItsReason", PlanFailure_ShouldFailThePhaseWithItsReason),
            ("ManualAction_WhenSkipped_ShouldEndTheStepNotRunAndGoOn", ManualAction_WhenSkipped_ShouldEndTheStepNotRunAndGoOn),
            ("GuardStep_WhenItSucceeds_ShouldLetTheNextStepsRun", GuardStep_WhenItSucceeds_ShouldLetTheNextStepsRun),
            ("NonBlockingPhase_WhenAStepFails_ShouldGoOnWithoutWaiting", NonBlockingPhase_WhenAStepFails_ShouldGoOnWithoutWaiting),
            ("ResolveManualAsync_WhenAPersonAnswersDetected_ShouldRefuse", ResolveManualAsync_WhenAPersonAnswersDetected_ShouldRefuse));

        async Task RunManualAsync_WhenDetectTurnsTrue_ShouldEndOkDetectedWithoutAnAnswer()
        {
            var runner = Runner(Settings((MaintenanceSettings.PollSeconds, 1)));
            var done = false;
            var checkedAfter = false;
            var action = new JobManualAction("Passez le nœud en maintenance HA", "ha-manager crm-command node-maintenance enable n1")
            {
                Detect = _ => Task.FromResult(Volatile.Read(ref done))
            };
            JobPhase[] phases =
            [
                JobPhase.Of("Mettre en maintenance", [JobStep.ManualAction("Maintenance HA de n1", action, _ =>
                {
                    checkedAfter = true;
                    return Task.CompletedTask;
                })]),
                JobPhase.Of("Évacuer", [Immediate("suite")])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var waiting = await WaitAsync(runner, started.Id, j => j.IsWaiting);
            Volatile.Write(ref done, true);
            var finished = await WaitAsync(runner, started.Id, j => j.IsFinished);

            var step = finished.Steps[0];
            Assert.Multiple(() =>
            {
                Assert.That(waiting.Steps[0].Manual!.Detects, Is.True, "l'étape dit qu'elle se valide seule");
                Assert.That(finished.State, Is.EqualTo(JobState.Ok));
                Assert.That(step.State, Is.EqualTo(JobState.Ok));
                Assert.That(step.Manual!.Resolution, Is.EqualTo(JobManualResolution.Detected));
                Assert.That(step.Manual.ResolvedBy, Is.Null, "personne n'a répondu");
                Assert.That(step.Message, Is.EqualTo(Messages.SousTaches_Manual_Detected));
                Assert.That(checkedAfter, Is.True, "suite de l'étape après le constat");
                Assert.That(Details(), Has.Some.Contains("action manuelle « Maintenance HA de n1 » : constatée par l'application"), "constat audité");
            });
        }

        async Task StartPhasesAsync_WhenAPhaseIsSkippedAtItsTurn_ShouldNeitherPlanNorRunItAndKeepTheGroups()
        {
            // Cluster maintenance: pve2 up to date, its actions skipped in their turn; each subtask filed under its server.
            var runner = Runner();
            var planned = new List<string>();
            var upToDate = false;
            JobPhase Gesture(string node, string gesture) => new($"{node} : {gesture}", _ =>
            {
                planned.Add($"{node} : {gesture}");
                return Task.FromResult<IReadOnlyList<JobStep>>([Immediate(gesture)]);
            }) { Group = node, SkipIf = _ => node == "pve2" && upToDate };
            JobPhase[] phases =
            [
                Gesture("pve1", "Évacuer"),
                new("pve2 : Vérifications", _ =>
                {
                    upToDate = true;
                    return Task.FromResult<IReadOnlyList<JobStep>>([Immediate("à jour")]);
                }) { Group = "pve2" },
                Gesture("pve2", "Évacuer"),
                Gesture("pve3", "Évacuer")
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance du cluster", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(started.Phases.Select(p => p.Group), Is.EqualTo(new[] { "pve1", "pve2", "pve2", "pve3" }));
                Assert.That(planned, Is.EqualTo(new[] { "pve1 : Évacuer", "pve3 : Évacuer" }), "geste passé jamais calculé");
                Assert.That(done.Phases[2].State, Is.EqualTo(JobState.Skipped));
                Assert.That(done.Steps.Where(s => s.Phase == 2), Is.Empty);
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(JobPhases.Progress(done), Is.EqualTo((4, 4)));
            });
        }

        async Task AskAsync_WhenAStepAsksAQuestion_ShouldWaitWithItsChoicesThenResumeWithTheChosenOne()
        {
            var runner = Runner();
            string? answer = null;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [new JobStep("web (101) pve1 → pve2", async (context, _) =>
                {
                    answer = await context.AskAsync(new JobManualAction("web ne peut pas quitter pve1.") { Choices = MaintenanceStuckRules.Choices("pve2") });
                    await context.ReportAsync("choix : " + answer);
                    return null;
                })])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var waiting = await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var wrong = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin, "inconnu"));
            var skipped = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Skipped, _Admin));
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin, MaintenanceStuckRules.Shutdown);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(waiting.Steps[0].Manual!.Choices.Select(c => c.Id), Is.EqualTo(new[] { MaintenanceStuckRules.Move, MaintenanceStuckRules.Shutdown, MaintenanceStuckRules.Ignore, MaintenanceStuckRules.Stop }));
                Assert.That(waiting.Steps[0].Manual!.CanSkip, Is.False, "une question à choix ne se passe pas");
                Assert.That(wrong!.Message, Is.EqualTo(Messages.SousTaches_Manual_InvalidChoice));
                Assert.That(skipped!.Message, Is.EqualTo(Messages.SousTaches_Manual_InvalidChoice));
                Assert.That(answer, Is.EqualTo(MaintenanceStuckRules.Shutdown));
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Steps[0].Manual!.Choice, Is.EqualTo(MaintenanceStuckRules.Shutdown));
                Assert.That(done.Steps[0].Manual!.ResolvedBy, Is.EqualTo("bob@example.com"));
                Assert.That(Details(), Has.Some.Contains("Continuer et l'éteindre pendant la mise à jour"), "la réponse est auditée avec le choix");
                // The answer stays in the step log as ONE line (who, which option), without "done".
                var answered = JobJournal.OfStep(done.Steps[0], [], [], labelled: false).Select(l => l.Text)
                    .Where(t => t.Contains("bob@example.com", StringComparison.Ordinal)).ToList();
                Assert.That(answered, Has.Count.EqualTo(1));
                Assert.That(answered[0], Does.Contain("Continuer et l'éteindre pendant la mise à jour").And.Not.Contain("c'est fait"));
            });
        }

        async Task ResolveManualAsync_WhenTheHaChoiceIsMadeWithoutTheHaRight_ShouldRefuse403AndKeepTheQuestion()
        {
            var runner = Runner();
            var haOperator = new AppUser("user:carol", "carol@example.com", [UserRoles.HaVm.Split(',')[^1]], null, "corr-3");
            string? answer = null;
            JobStep[] steps =
            [
                new JobStep("db (102) pve1 → pve2", async (context, _) =>
                {
                    answer = await context.AskAsync(new JobManualAction("Service HA de db en erreur.")
                    {
                        Choices = HaRepairRules.Choices(withUpdate: true),
                        ChoiceRoles = new Dictionary<string, string>(StringComparer.Ordinal) { [HaRepairRules.LeaveAndMove] = UserRoles.HaVm }
                    });
                    return null;
                })
            ];

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, steps, 1);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var refused = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin, HaRepairRules.LeaveAndMove));
            var still = await WaitAsync(runner, started.Id, j => j.IsWaiting);
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, haOperator, HaRepairRules.LeaveAndMove, (_, _) => { });
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(refused!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
                Assert.That(refused.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_NoRight, "bob@example.com")));
                Assert.That(still.Steps[0].Manual!.Choice, Is.Null, "la question reste posée");
                Assert.That(answer, Is.EqualTo(HaRepairRules.LeaveAndMove), "le droit HA répond");
                Assert.That(done.Steps[0].Manual!.ResolvedBy, Is.EqualTo("carol@example.com"));
            });
        }

        async Task AlwaysClosing_WhenTheJobIsInterruptedDuringAWait_ShouldRunWhileTheRestIsNotLaunched()
        {
            var runner = Runner();
            var launched = new List<string>();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            JobStep[] steps =
            [
                new JobStep("attente du vidage", async (context, _) =>
                {
                    waiting.TrySetResult();
                    await Task.Delay(Timeout.Infinite, context.Interrupted);
                    return null;
                }) { Guard = true },
                Recording("arrêt", launched) with { Guard = true },
                Recording("contrôle", launched) with { Closing = true },
                Recording("remise in", launched) with { Closing = true, Always = true }
            ];

            var started = await runner.StartAsync(ToolIds.CephOsd, "Recréer osd.5", TestData.Datacenter(), _User, steps, 1);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.EqualTo(new[] { "remise in" }), "clôture « toujours » après l'interruption, rien d'autre");
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Cancelled));
                Assert.That(done.Steps[0].Message, Is.EqualTo(Messages.SousTaches_WaitInterrupted));
                Assert.That(done.Steps[3].State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Steps[1].State, Is.Not.EqualTo(JobState.Ok));
                Assert.That(done.Steps[2].State, Is.Not.EqualTo(JobState.Ok));
            });
        }

        async Task WithPrevious_WhenTheJobIsInterruptedDuringTheStepBefore_ShouldStillRunTheBoundStep()
        {
            // Deletion of an OSD in progress when interrupting: the creation follows anyway (never one without the other), the rest does not.
            var runner = Runner();
            var launched = new List<string>();
            var destroying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            JobStep[] steps =
            [
                new JobStep("suppression", async _ =>
                {
                    destroying.TrySetResult();
                    await release.Task;
                    return null;
                }) { Guard = true },
                Recording("création", launched) with { Guard = true, WithPrevious = true },
                Recording("autre", launched) with { Guard = true },
                Recording("démarrage", launched) with { Closing = true, Always = true }
            ];

            var started = await runner.StartAsync(ToolIds.CephOsd, "Recréer osd.5", TestData.Datacenter(), _User, steps, 1);
            await destroying.Task.WaitAsync(TimeSpan.FromSeconds(10));
            runner.Cancel(started.Id);
            release.SetResult();
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.EqualTo(new[] { "création", "démarrage" }));
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Ok), "une écriture va à son terme");
            });
        }

        async Task ManualAction_WhenConfirmedDone_ShouldResumeTheJobAndKeepWhoConfirmed()
        {
            var runner = Runner();
            var checkedAfter = false;
            string? shownMeanwhile = null;
            var jobId = "";
            JobPhase[] phases =
            [
                JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour pve-node-01", new JobManualAction("Mettez à jour", "apt full-upgrade"), _ =>
                {
                    checkedAfter = true;
                    shownMeanwhile = runner.Get(jobId)?.Steps[0].Message;
                    return Task.CompletedTask;
                })]),
                JobPhase.Of("Contrôler", [Immediate("contrôle")])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var waiting = await WaitAsync(runner, started.Id, j => j.IsWaiting);
            jobId = started.Id;
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(waiting.State, Is.EqualTo(JobState.Waiting));
                Assert.That(waiting.Steps[0].Manual!.Command, Is.EqualTo("apt full-upgrade"));
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Steps[0].Manual!.Resolution, Is.EqualTo(JobManualResolution.Done));
                Assert.That(done.Steps[0].Manual!.ResolvedBy, Is.EqualTo("bob@example.com"));
                Assert.That(checkedAfter, Is.True, "vérification après « C'est fait »");
                Assert.That(shownMeanwhile, Does.Contain("bob@example.com").And.Not.Contain("Mettez à jour"), "the instruction already followed is no longer shown");
                Assert.That(Details(), Has.Some.Contains("action manuelle « Mettre à jour pve-node-01 » : c'est fait"), "réponse auditée");
            });
            _ = _Notifications.ReceivedWithAnyArgs().SendToUserAsync(default, default(Func<NotificationText>)!, default, default!);
        }

        async Task BlockingFailure_ShouldSuspendTheNextPhasesUntilAnAdminMakesTheJobContinue()
        {
            var runner = Runner();
            var updated = false;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [Failing("contrôle du nœud vide")]),
                JobPhase.Of("Mettre à jour", [new JobStep("mise à jour", _ =>
                {
                    updated = true;
                    return Task.FromResult<string?>(null);
                })])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var suspended = await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            var updatedBefore = updated;
            await runner.ContinueAsync(started.Id, _Admin);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(updatedBefore, Is.False, "rien n'est lancé tant que personne n'a décidé");
                Assert.That(suspended.State, Is.EqualTo(JobState.Waiting));
                Assert.That(suspended.Phases[0].Message, Does.Contain("contrôle du nœud vide"));
                Assert.That(updated, Is.True);
                Assert.That(done.Phases[0].ContinuedBy, Is.EqualTo("bob@example.com"));
                Assert.That(done.State, Is.EqualTo(JobState.Warning));
                Assert.That(Details(), Has.Some.Contains("continuer quand même"), "décision auditée");
            });
        }

        async Task RunManualAsync_WhenDetectThrows_ShouldKeepWaitingUntilSomeoneAnswers()
        {
            var runner = Runner(Settings((MaintenanceSettings.PollSeconds, 1)));
            var reads = 0;
            var action = new JobManualAction("Sortez le nœud de la maintenance HA")
            {
                Detect = _ =>
                {
                    Interlocked.Increment(ref reads);
                    throw ApiException.InvalidState("HA illisible");
                }
            };
            JobPhase[] phases = [JobPhase.Of("Sortir de maintenance", [JobStep.ManualAction("Fin de la maintenance HA de n1", action)])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Volatile.Read(ref reads) < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            var stillWaiting = runner.Get(started.Id)!;
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin);
            var finished = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(Volatile.Read(ref reads), Is.GreaterThanOrEqualTo(2), "relu à chaque intervalle malgré l'échec");
                Assert.That(stillWaiting.IsWaiting, Is.True, "une lecture en échec n'est pas un constat");
                Assert.That(finished.Steps[0].Manual!.Resolution, Is.EqualTo(JobManualResolution.Done));
                Assert.That(finished.Steps[0].Manual!.ResolvedBy, Is.EqualTo("bob@example.com"));
            });
        }

        async Task StartPhasesAsync_ShouldRunThePhasesInOrderAndPlanEachOneWhenItStarts()
        {
            var runner = Runner();
            var order = new List<string>();
            JobPhase[] phases =
            [
                JobPhase.Of("Vérifier", [Recording("a", order)]),
                new("Évacuer", _ =>
                {
                    order.Add("plan Évacuer");
                    return Task.FromResult<IReadOnlyList<JobStep>>([Recording("b", order), Recording("c", order)]);
                }, Parallelism: 2)
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases, "/tools?tool=maintenance");
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(started.Phases.Select(p => p.Label), Is.EqualTo(new[] { "Vérifier", "Évacuer" }));
                Assert.That(started.Origin, Is.EqualTo("/tools?tool=maintenance"));
                Assert.That(order[0..2], Is.EqualTo(new[] { "a", "plan Évacuer" }), "étapes calculées au démarrage de leur sous-tâche");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Phases.Select(p => p.State), Is.All.EqualTo(JobState.Ok));
                Assert.That(done.Steps.Select(s => (s.Label, s.Phase)), Is.EqualTo(new[] { ("a", 0), ("b", 1), ("c", 1) }));
                Assert.That(done.Phases[1].Parallelism, Is.EqualTo(2));
            });
            _ = _Store.ReceivedWithAnyArgs().SavePhaseAsync(default!, default!, default);
        }

        async Task AlwaysClosing_WhenAnHttpTimeoutCancelsItAfterAnInterruption_ShouldFailRatherThanSayInterrupted()
        {
            var runner = Runner();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            JobStep[] steps =
            [
                new JobStep("attente", async (context, _) =>
                {
                    waiting.TrySetResult();
                    await Task.Delay(Timeout.Infinite, context.Interrupted);
                    return null;
                }) { Guard = true },
                new JobStep("reprise du rééquilibrage", _ => throw new TaskCanceledException("HttpClient.Timeout", new TimeoutException()))
                {
                    Closing = true, Always = true
                }
            ];

            var started = await runner.StartAsync(ToolIds.CephOsd, "Redémarrer osd.5", TestData.Datacenter(), _User, steps, 1);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.Steps[1].State, Is.EqualTo(JobState.Error), "délai HTTP : un échec");
                Assert.That(done.Steps[1].Message, Is.Not.EqualTo(Messages.SousTaches_WaitInterrupted));
            });
        }

        async Task BlockingFailure_WhenTheJobIsInterrupted_ShouldEndInErrorWithoutRunningTheNextPhase()
        {
            var runner = Runner();
            var planned = false;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [Failing("contrôle du nœud vide")]),
                new("Redémarrer", _ =>
                {
                    planned = true;
                    return Task.FromResult<IReadOnlyList<JobStep>>([Immediate("reboot")]);
                })
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            Assert.That(runner.Cancel(started.Id), Is.True);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);
            var continued = await Assert.ThrowsAsync<ApiException>(() => runner.ContinueAsync(started.Id, _Admin));

            Assert.Multiple(() =>
            {
                Assert.That(planned, Is.False, "jamais de redémarrage après une évacuation incomplète");
                Assert.That(done.State, Is.EqualTo(JobState.Error));
                Assert.That(done.Phases[1].State, Is.EqualTo(JobState.Skipped));
                Assert.That(continued!.Message, Is.EqualTo(Messages.SousTaches_NotRunning));
            });
        }

        async Task GuardStep_WhenItFails_ShouldNotLaunchTheNextStepsOfItsPhase()
        {
            // Node still busy at the time of the update: neither update nor reboot, even with several steps at once.
            var runner = Runner();
            var launched = new List<string>();
            JobPhase[] phases =
            [
                JobPhase.Of("Redémarrer", [
                    Recording("avant", launched),
                    Failing("nœud vide") with { Guard = true },
                    Recording("redémarrage", launched),
                    Recording("attente du retour", launched) with { Closing = true }
                ], parallelism: 3)
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.EqualTo(new[] { "avant" }), "rien après la précondition en échec, clôture comprise");
                Assert.That(done.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error, JobState.Skipped, JobState.Skipped }));
                Assert.That(done.Steps[2].Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.SousTaches_GuardFailed, "nœud vide")));
                Assert.That(done.State, Is.EqualTo(JobState.Error));
            });
        }

        async Task StepContext_ShouldKeepTheOutputAndTurnAWarningIntoAPartialFailure()
        {
            var runner = Runner();
            JobPhase[] phases =
            [
                JobPhase.Of("Mettre à jour", [new JobStep("pveupgrade", async (context, _) =>
                {
                    await context.AppendOutputAsync(["Reading package lists... Done", "starting shell"]);
                    await context.ReportAsync("Mise à jour faite.");
                    context.Warn("2 paquets encore en attente");
                    return null;
                })])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);
            var output = await runner.GetStepOutputAsync(started.Id, 0, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Warning));
                Assert.That(done.Steps[0].Message, Is.EqualTo("2 paquets encore en attente"));
                Assert.That(done.Steps[0].HasOutput, Is.True);
                Assert.That(output.Lines, Is.EqualTo(new[] { "Reading package lists... Done", "starting shell" }));
            });
            _ = _Store.Received().SaveStepOutputAsync(started.Id, 0, Arg.Is<IReadOnlyList<string>>(l => l.Count == 2), Arg.Any<CancellationToken>());
        }

        async Task RunningStep_ShouldHoldTheArmingForTheJobOnlyAndReleaseItAtTheEnd()
        {
            // Long wait in a step (return of a node, Ceph): the next step still writes, under the arming kept for this job only;
            // the requester's personal arming is no longer extended.
            var runner = Runner(time: new AcceleratedTimeProvider(36_000));
            var release = new TaskCompletionSource();
            JobPhase[] phases = [JobPhase.Of("Redémarrer", [new JobStep("attente du retour", async (_, _) =>
            {
                await release.Task;
                return null;
            })])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Steps.Any(s => s.State == JobState.Running));
            _Arming.Received().HoldForJob(started.Id, _User.Id, Arg.Any<DatacenterRecord>());
            _Arming.Received().EnterJob(started.Id);
            _Arming.DidNotReceive().ReleaseJob(started.Id);
            release.SetResult();
            await WaitAsync(runner, started.Id, j => j.IsFinished);
            var releaseLimit = DateTime.UtcNow.AddSeconds(10);
            while (!_Arming.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IArmingService.ReleaseJob)) && DateTime.UtcNow < releaseLimit)
                await Task.Delay(10);

            _Arming.Received().ReleaseJob(started.Id);
            _Arming.DidNotReceive().KeepArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>());
        }

        async Task ResolveManualAsync_WhenSkipIsNotAllowedOrNothingWaits_ShouldRefuse()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour", CanSkip: false))])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var skip = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Skipped, _User));
            var unknownStep = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 9, JobManualResolution.Done, _User));
            var unknownJob = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync("inconnu", 0, JobManualResolution.Done, _User));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(skip!.Message, Is.EqualTo(Messages.SousTaches_Manual_CannotSkip));
                Assert.That(unknownStep!.Message, Is.EqualTo(Messages.SousTaches_StepNotFound));
                Assert.That(unknownJob!.Message, Is.EqualTo(Messages.Jobs_NotFound));
                Assert.That(done.State, Is.EqualTo(JobState.Cancelled));
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Cancelled));
                Assert.That(done.Steps[0].Message, Is.EqualTo(Messages.SousTaches_Manual_Cancelled));
            });
        }

        async Task AskAsync_WhenNobodyAnswersAQuestionWithADefault_ShouldTakeTheDefaultAuditItAndGoOn()
        {
            // Without an answer, "Leave it to HA" at the end of the question's wait (15 min), well before the maximum wait (24 h);
            // accelerated clock, the 15 min pass in a few tens of milliseconds.
            var runner = Runner(Settings((MaintenanceSettings.WaitMaxHours, 24)), new AcceleratedTimeProvider(36_000));
            string? answer = null;
            var defaulted = false;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [new JobStep("VM sans place", async (context, _) =>
                {
                    answer = await context.AskAsync(new JobManualAction("Pas de place.")
                    {
                        Choices = EvacuationReeval.Choices(true, "pve2", 96.3), DefaultChoice = EvacuationReeval.Default(true),
                        DefaultAfter = TimeSpan.FromMinutes(15), OnDefaulted = () => defaulted = true
                    });
                    return null;
                })]),
                JobPhase.Of("Redémarrer", [Immediate("redémarrage")])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(answer, Is.EqualTo(EvacuationReeval.LeaveToHa));
                Assert.That(done.State, Is.EqualTo(JobState.Ok), "le job continue");
                Assert.That(done.Steps[0].Manual!.Choice, Is.EqualTo(EvacuationReeval.LeaveToHa));
                Assert.That(done.Steps[0].Manual!.ResolvedBy, Is.Null, "personne n'a répondu");
                Assert.That(defaulted, Is.True, "l'étape sait que personne n'a répondu");
                Assert.That(done.Steps[0].Manual!.DefaultChoice, Is.EqualTo(EvacuationReeval.LeaveToHa), "le choix par défaut est dit à la page");
                Assert.That(done.Steps[0].Manual!.DefaultAt - done.Steps[0].Manual!.RequestedAt, Is.EqualTo(TimeSpan.FromMinutes(15)), "compte à rebours de la question");
                Assert.That(done.Phases[1].State, Is.EqualTo(JobState.Ok));
                Assert.That(Details(), Has.Some.Contains(Messages.Maintenance_Reeval_LeaveToHa), "le choix par défaut est audité");
            });
        }

        async Task ManualAction_WhenNobodyAnswersWithinTheMaximumWait_ShouldInterruptTheJob()
        {
            // Accelerated clock: the maximum wait (1 h) passes in a few tens of milliseconds.
            var runner = Runner(Settings((MaintenanceSettings.WaitMaxHours, 1)), new AcceleratedTimeProvider(36_000));
            JobPhase[] phases =
            [
                JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"))]),
                JobPhase.Of("Redémarrer", [Immediate("redémarrage")])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.EqualTo(JobState.Cancelled));
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Cancelled));
                Assert.That(done.Steps[0].Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.SousTaches_Wait_TimedOut, 1)));
                Assert.That(done.Phases[1].State, Is.EqualTo(JobState.Skipped), "rien d'autre n'est lancé");
            });
            _Arming.Received().HoldForJob(started.Id, _User.Id, Arg.Any<DatacenterRecord>());
        }

        async Task AlwaysClosing_WhenAGuardFails_ShouldRunWhileOtherClosingStepsDoNot()
        {
            // Recreating an OSD: wait for the drain failed; "set back in" and "start" always attempted, an ordinary check is not.
            var runner = Runner();
            var launched = new List<string>();
            JobStep[] steps =
            [
                Failing("attente du vidage") with { Guard = true },
                Recording("arrêt", launched) with { Guard = true },
                Recording("contrôle", launched) with { Closing = true },
                Recording("remise in", launched) with { Closing = true, Always = true }
            ];

            var started = await runner.StartAsync(ToolIds.CephOsd, "Recréer osd.5", TestData.Datacenter(), _User, steps, 1);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.EqualTo(new[] { "remise in" }));
                Assert.That(done.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Error, JobState.Skipped, JobState.Skipped, JobState.Ok }));
            });
        }

        async Task MaxDuration_WhenAStepWaitsLongerThanItsOwnLimit_ShouldFailWithAClearMessage()
        {
            var runner = Runner();
            JobStep[] steps =
            [
                new JobStep("attente du vidage", async (_, token) =>
                {
                    await Task.Delay(Timeout.Infinite, token);
                    return null;
                }) { MaxDuration = TimeSpan.FromMilliseconds(100) }
            ];

            var started = await runner.StartAsync(ToolIds.CephOsd, "Recréer osd.5", TestData.Datacenter(), _User, steps, 1);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Error));
                Assert.That(done.Steps[0].Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.SousTaches_StepTimedOut, 1)),
                    "jamais « The operation was canceled »");
            });
        }

        async Task MaxDuration_WhenAQuestionIsAnsweredAfterTheLimit_ShouldNotCountTheWaitAndLetTheStepGoOn()
        {
            var runner = Runner();
            JobStep[] steps =
            [
                new JobStep("web (101) pve1 → pve2", async (context, token) =>
                {
                    await context.AskAsync(new JobManualAction("web ne peut pas quitter pve1.") { Choices = MaintenanceStuckRules.Choices("pve2") });
                    // The rest of the step (new migration, read) goes with the step's token: it must not be expired by the wait.
                    await Task.Delay(50, token);
                    return null;
                }) { MaxDuration = TimeSpan.FromMilliseconds(400) }
            ];

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, steps, 1);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            await Task.Delay(900);
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _User, MaintenanceStuckRules.Shutdown);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Ok), done.Steps[0].Message);
        }

        async Task ResolveManualAsync_WhenTheLauncherArmingExpiredButTheJobHoldsIt_ShouldAnswerWithoutArmingButNotForAnotherPerson()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"))])];

            _Arming.JobArmedUntil(Arg.Any<string>(), _User.Id, Arg.Any<DatacenterRecord>()).Returns(DateTimeOffset.UtcNow.AddHours(1));
            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            // Personal arming expired halfway; the job keeps its own.
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var other = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin));
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _User);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(other!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "une autre personne s'arme elle-même");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.ArmedUntil, Is.Not.Null, "l'interface sait que le job est armé");
            });
        }

        async Task ResumePhasesAsync_WhenInterruptedByARestart_ShouldResumeWithoutArmingAndHoldTheJob()
        {
            var (stored, phases) = await StoppedAsync();
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);

            var kept = DateTimeOffset.UtcNow.AddHours(1);
            var resumed = await Runner().ResumePhasesAsync(stored with { State = JobState.Interrupted, ArmedUntil = kept },
                TestData.Datacenter(), _User, phases);

            Assert.That(resumed.State, Is.EqualTo(JobState.Running));
            _Arming.Received().HoldForResumedJob(stored.Id, _User.Id, Arg.Any<DatacenterRecord>(), kept);
        }

        async Task ResumePhasesAsync_WhenTheKeptArmingIsOver_ShouldAskForArming()
        {
            var (stored, phases) = await StoppedAsync();
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);

            // Disarmed before the restart, or never armed (datacenter in test at the launch): nothing kept.
            var error = await Assert.ThrowsAsync<ApiException>(() => Runner().ResumePhasesAsync(stored with { State = JobState.Interrupted, ArmedUntil = null },
                TestData.Datacenter(), _User, phases));

            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            _Arming.DidNotReceive().HoldForResumedJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<DateTimeOffset>());
        }

        async Task ResumePhasesAsync_WhenStoppedByThePerson_ShouldAskForArming()
        {
            var (stored, phases) = await StoppedAsync();
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);

            var error = await Assert.ThrowsAsync<ApiException>(() => Runner().ResumePhasesAsync(stored, TestData.Datacenter(), _User, phases));

            Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            _Arming.DidNotReceive().HoldForResumedJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<DateTimeOffset>());
        }

        // Maintenance stopped by its person on a question: the database keeps it "cancelled", resumable.
        async Task<(JobDto Stored, JobPhase[] Phases)> StoppedAsync()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"))])];
            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            runner.Cancel(started.Id);
            return (await WaitAsync(runner, started.Id, j => j.IsFinished), phases);
        }

        async Task ResolveManualAsync_WhenTheResponderIsNotArmed_ShouldRefuseAndAuditTheRefusal()
        {
            _Arming.IsArmed(_Admin.Id, Arg.Any<DatacenterRecord>()).Returns(false);
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"))])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var error = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _Admin));
            runner.Cancel(started.Id);
            await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(Audits().Any(a => a.User == _Admin && a.Context.Success == false), Is.True);
            });
        }

        async Task PlanFailure_ShouldFailThePhaseWithItsReason()
        {
            var runner = Runner();
            JobPhase[] phases = [new("Évacuer", _ => throw ApiException.InvalidState("nœud introuvable"))];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.Steps.Single().Label, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.SousTaches_PlanFailed, "Évacuer")));
                Assert.That(done.Steps.Single().Message, Is.EqualTo("nœud introuvable"));
                Assert.That(done.State, Is.EqualTo(JobState.Error));
            });
        }

        async Task ManualAction_WhenSkipped_ShouldEndTheStepNotRunAndGoOn()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Préparer", [JobStep.ManualAction("Maintenance HA", new JobManualAction("ha-manager…"))]), JobPhase.Of("Suite", [Immediate("suite")])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Skipped, _User);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Skipped, JobState.Ok }));
                Assert.That(done.State, Is.EqualTo(JobState.Ok), "une étape passée n'est pas un échec");
                Assert.That(Details(), Has.Some.Contains("Préparer › Maintenance HA : passée"));
                Assert.That(Details(), Has.Some.Contains("sous-tâche « Préparer » : passée"));
                Assert.That(Details(), Has.None.Contains("non lancée"));
            });
        }

        async Task GuardStep_WhenItSucceeds_ShouldLetTheNextStepsRun()
        {
            var runner = Runner();
            var launched = new List<string>();
            JobPhase[] phases =
                [JobPhase.Of("Redémarrer", [Recording("nœud vide", launched) with { Guard = true }, Recording("redémarrage", launched)], parallelism: 2)];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(launched, Is.EqualTo(new[] { "nœud vide", "redémarrage" }));
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
            });
        }

        async Task NonBlockingPhase_WhenAStepFails_ShouldGoOnWithoutWaiting()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Récupérer", [Failing("web-01"), Immediate("db-01")], blocking: false), JobPhase.Of("Fin", [Immediate("bilan")])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.EqualTo(JobState.Warning));
                Assert.That(done.Phases.Select(p => p.State), Is.EqualTo(new[] { JobState.Warning, JobState.Ok }));
            });
        }

        async Task ResolveManualAsync_WhenAPersonAnswersDetected_ShouldRefuse()
        {
            var runner = Runner();
            JobPhase[] phases = [JobPhase.Of("Mettre en maintenance", [JobStep.ManualAction("Maintenance HA", new JobManualAction("ha-manager…"))])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.IsWaiting);
            var error = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Detected, _User));
            runner.Cancel(started.Id);
            await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.That(error!.Message, Is.EqualTo(Messages.SousTaches_Manual_InvalidResolution), "seule l'application constate");
        }
    }

    // ------------------------------------------------------------------------------------------------

    private JobRunner Runner(ISettingsService? settings = null, TimeProvider? time = null) => new(Substitute.For<ITaskTracker>(), _Arming, Substitute.For<ITokenArmingGrants>(), _Audit,
        Substitute.For<IHubNotifier>(), _Store, _Notifications, Substitute.For<INotificationEvents>(), settings ?? Settings(), time ?? TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()),
        NullLogger<JobRunner>.Instance);

    /// <summary>Settings at their default, except the integer values given.</summary>
    private static ISettingsService Settings(params (SettingDefinition Setting, long Value)[] overrides) =>
        CatalogSettings.With(overrides.Select(o => (o.Setting, (object)o.Value)).ToArray());

    private static JobStep Immediate(string label) => new(label, _ => Task.FromResult<string?>(null));

    private static JobStep Failing(string label) => new(label, _ => throw ApiException.InvalidState("échec de " + label));

    private static JobStep Recording(string label, List<string> order) => new(label, _ =>
    {
        lock (order)
            order.Add(label);
        return Task.FromResult<string?>(null);
    });

    private List<(AppUser User, AuditContext Context)> Audits() => _Audit.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IAuditService.LogAsync))
        .Select(c => c.GetArguments())
        .Select(a => ((AppUser)a[0]!, (AuditContext)a[4]!))
        .ToList();

    private List<string> Details() => Audits().Select(a => a.Context.CurrentDetail?.ToString() ?? "").ToList();

    private static async Task<JobDto> WaitAsync(JobRunner runner, string id, Func<JobDto, bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (runner.Get(id) is not { } job || !condition(job))
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition non atteinte à temps");
            await Task.Delay(20);
        }

        return runner.Get(id)!;
    }


    [Test]
    public async Task ResolveManualAsync_WhenTheFollowedWorkStillRuns_ShouldRefuseDoneThenAcceptIt()
    {
        var runner = Runner();
        string? running = "apt tourne encore";
        var action = new JobManualAction("Attendez la fin d'apt", CanSkip: false) { NotYet = () => Volatile.Read(ref running) };
        var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User,
            [JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Paquets", action)])]);
        var waiting = await WaitAsync(runner, started.Id, j => j.IsWaiting);

        var refused = await Assert.ThrowsAsync<ApiException>(() => runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _User));
        Volatile.Write(ref running, null);
        await Task.Delay(100);
        var still = runner.Get(started.Id);
        await runner.ResolveManualAsync(started.Id, 0, JobManualResolution.Done, _User);
        var finished = await WaitAsync(runner, started.Id, j => j.IsFinished);

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("apt tourne encore"));
            Assert.That(waiting.Steps[0].Manual!.Detects, Is.False);
            Assert.That(still!.IsWaiting, Is.True, "la fin du travail ne répond jamais à la place de la personne");
            Assert.That(finished.State, Is.EqualTo(JobState.Ok));
        });
    }
}
