using Entities.Settings;
using JobPassKind = global::Entities.Services.JobPassKind;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>JobRunner without database or Proxmox: database writes, resume at startup, purge, read from memory then history.</summary>
[TestFixture]
public sealed class JobRunnerTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "semaphore-42");
    private static readonly DateTimeOffset _Now = new(2026, 10, 3, 10, 0, 0, TimeSpan.Zero);

    private ITaskTracker _Tracker = null!;
    private IArmingService _Arming = null!;
    private IAuditService _Audit = null!;
    private IHubNotifier _Notifier = null!;
    private IJobRepository _Store = null!;
    private ManualTimeProvider _Time = null!;

    [SetUp]
    public void SetUp()
    {
        _Tracker = Substitute.For<ITaskTracker>();
        _Arming = Substitute.For<IArmingService>();
        _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        _Audit = Substitute.For<IAuditService>();
        _Notifier = Substitute.For<IHubNotifier>();
        _Store = Substitute.For<IJobRepository>();
        _Time = new ManualTimeProvider(_Now);
    }

    [Test]
    public async Task LiaisonPasskeyRefuseeEmpecheLeDemarrage()
    {
        _Arming.BindJobScope(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<string?>(), Arg.Any<DateTimeOffset>()).Returns("non-arme");
        var runner = Runner();
        var ran = false;

        var refused = await Assert.ThrowsAsync<ApiException>(() => runner.StartAsync(ToolIds.Evacuate, "Vider pve-node-03", TestData.Datacenter(), _User,
            [new JobStep("étape", _ =>
            {
                ran = true;
                return Task.FromResult<string?>(null);
            })], 1));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "le refus remonte à l'appelant, qui défait ce qu'il a réservé");
            Assert.That(ran, Is.False, "aucune étape ne part");
            Assert.That(runner.GetRecent(), Is.Empty, "pas de job fantôme en cours");
        });
        await _Store.DidNotReceive().SaveAsync(Arg.Any<JobDto>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("PassStepAsync_WhenTheStepIsRunning_ShouldStopTheTaskThenSettleAndEndSkipped", PassStepAsync_WhenTheStepIsRunning_ShouldStopTheTaskThenSettleAndEndSkipped),
            ("PassStepAsync_WhenTheFollowedTaskIsAlreadyFinished_ShouldOnlyCutTheWait", PassStepAsync_WhenTheFollowedTaskIsAlreadyFinished_ShouldOnlyCutTheWait),
            ("RetryStepAsync_WhenTheTaskWasLostWithItsNode_ShouldRunThatStepAloneAgainAndCloseTheJob", RetryStepAsync_WhenTheTaskWasLostWithItsNode_ShouldRunThatStepAloneAgainAndCloseTheJob),
            ("PassStepAsync_WhenTheTrackerSeesTheStoppedTaskFailBeforeTheCancel_ShouldEndSkippedNotFailed", PassStepAsync_WhenTheTrackerSeesTheStoppedTaskFailBeforeTheCancel_ShouldEndSkippedNotFailed),
            ("RecoverAsync_ShouldInterruptJobsLeftRunningAndReloadRecentOnes", RecoverAsync_ShouldInterruptJobsLeftRunningAndReloadRecentOnes),
            ("PassStepAsync_WhenTheStepIsPending_ShouldMarkItSkippedWithoutRunningItAndTheJobGoesOn", PassStepAsync_WhenTheStepIsPending_ShouldMarkItSkippedWithoutRunningItAndTheJobGoesOn),
            ("RunAsync_WhenTheNodeOfTheTaskIsMute_ShouldShowTheWaitInYellowOnTheStep", RunAsync_WhenTheNodeOfTheTaskIsMute_ShouldShowTheWaitInYellowOnTheStep),
            ("CancelAsync_WhenAskedTwice_ShouldAuditTheInterruptionOnceUnderTheCaller", CancelAsync_WhenAskedTwice_ShouldAuditTheInterruptionOnceUnderTheCaller),
            ("RunReadAsync_WhenReadsSucceed_ShouldWriteAJobOfAllDatacentersWithoutArmingNorAudit", RunReadAsync_WhenReadsSucceed_ShouldWriteAJobOfAllDatacentersWithoutArmingNorAudit),
            ("StartAsync_ShouldWriteTheJobThenEachStepThenTheEnd", StartAsync_ShouldWriteTheJobThenEachStepThenTheEnd),
            ("SearchAsync_ShouldShowJobsStillInMemoryAtTheirLiveState", SearchAsync_ShouldShowJobsStillInMemoryAtTheirLiveState),
            ("StartAsync_WhenDatacenterIsLocked_ShouldRefuseAndAuditTheRefusal", StartAsync_WhenDatacenterIsLocked_ShouldRefuseAndAuditTheRefusal),
            ("RunReadAsync_WhenAReadFails_ShouldRunTheNextOneThenRethrowTheFailure", RunReadAsync_WhenAReadFails_ShouldRunTheNextOneThenRethrowTheFailure),
            ("RetryStepAsync_WhenTheFailureIsOrdinaryOrTheDatacenterIsLocked_ShouldRefuse", RetryStepAsync_WhenTheFailureIsOrdinaryOrTheDatacenterIsLocked_ShouldRefuse),
            ("RunAsync_WhenEveryStepFails_ShouldEndInErrorAndAuditTheEnd", RunAsync_WhenEveryStepFails_ShouldEndInErrorAndAuditTheEnd),
            ("RunAsync_WhenAStepOnlyWarns_ShouldNotAuditPartialFailures", RunAsync_WhenAStepOnlyWarns_ShouldNotAuditPartialFailures),
            ("PurgeAsync_ShouldDeleteOldJobsFromDatabaseAndMemory", PurgeAsync_ShouldDeleteOldJobsFromDatabaseAndMemory),
            ("StartAsync_WhenDatabaseWritesFail_ShouldStillRunTheJobToTheEnd", StartAsync_WhenDatabaseWritesFail_ShouldStillRunTheJobToTheEnd),
            ("RunReadAsync_WhenFailuresAreNotThrown_ShouldReturnEachFailureInItsStep", RunReadAsync_WhenFailuresAreNotThrown_ShouldReturnEachFailureInItsStep),
            ("GetAsync_WhenJobIsNoLongerInMemory_ShouldReadTheHistory", GetAsync_WhenJobIsNoLongerInMemory_ShouldReadTheHistory),
            ("PassStepAsync_WhenTheResolverIsNotArmed_ShouldRefuseWithALockedError", PassStepAsync_WhenTheResolverIsNotArmed_ShouldRefuseWithALockedError),
            ("RecoverAsync_WhenAJobWasCutOff_ShouldMailItsRequesterUnlessTurnedOff (true, 1)", () => RecoverAsync_WhenAJobWasCutOff_ShouldMailItsRequesterUnlessTurnedOff(true, 1)),
            ("RecoverAsync_WhenAJobWasCutOff_ShouldMailItsRequesterUnlessTurnedOff (false, 0)", () => RecoverAsync_WhenAJobWasCutOff_ShouldMailItsRequesterUnlessTurnedOff(false, 0)),
            ("StartAsync_WhenTheJobEnds_ShouldRaiseFinishedOnce", StartAsync_WhenTheJobEnds_ShouldRaiseFinishedOnce),
            ("PassStepAsync_WhenTheStepHasNoPass_ShouldRefuseIt", PassStepAsync_WhenTheStepHasNoPass_ShouldRefuseIt),
            ("RecoverAsync_WhenDatabaseIsDown_ShouldStartWithAnEmptyPanel", RecoverAsync_WhenDatabaseIsDown_ShouldStartWithAnEmptyPanel),
            ("SearchAsync_WhenPeriodIsInverted_ShouldRefuseBeforeReadingTheDatabase", SearchAsync_WhenPeriodIsInverted_ShouldRefuseBeforeReadingTheDatabase),
            ("PurgeAsync_WhenRetentionIsZero_ShouldKeepEverything", PurgeAsync_WhenRetentionIsZero_ShouldKeepEverything));

        async Task PassStepAsync_WhenTheStepIsRunning_ShouldStopTheTaskThenSettleAndEndSkipped()
        {
            var runner = Runner();
            var finished = new List<JobDto>();
            runner.Finished += finished.Add;
            string? stopped = null;
            var settled = false;
            var moving = new JobStep("web-01 → pve2", async (context, token) =>
            {
                await context.FollowAsync(Upid1);
                await Task.Delay(Timeout.Infinite, token);
                return null;
            })
            {
                Pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("web-01", "pve1")))
                {
                    Stop = (upid, _, _) =>
                    {
                        stopped = upid;
                        return Task.CompletedTask;
                    },
                    Settle = (_, _) =>
                    {
                        settled = true;
                        return Task.FromResult(new JobPassPlace("web-01", "pve1"));
                    }
                }
            };

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [moving], 1);
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == started.Id)?.Steps[0].Upid == Upid1);

            await runner.PassStepAsync(started.Id, 0, _User);
            await EventuallyAsync(() => finished.Count > 0);

            var step = finished[0].Steps[0];
            Assert.Multiple(() =>
            {
                Assert.That(stopped, Is.EqualTo(Upid1), "la tâche Proxmox en cours est arrêtée");
                Assert.That(settled, Is.True, "la VM est attendue posée sur sa source");
                Assert.That(step.State, Is.EqualTo(JobState.Skipped));
                Assert.That(step.Message, Does.Contain("alice@example.com").And.Contain("web-01").And.Contain("pve1"));
                Assert.That(finished[0].State, Is.Not.EqualTo(JobState.Error), "passer n'est pas un échec");
            });
        }

        async Task PassStepAsync_WhenTheFollowedTaskIsAlreadyFinished_ShouldOnlyCutTheWait()
        {
            var runner = Runner();
            var finished = new List<JobDto>();
            runner.Finished += finished.Add;
            // Between two attempts: the step keeps the UPID of the previous attempt, already finished.
            _Tracker.GetRecent().Returns([(await TaskOf(Upid1, TaskState.Error, lost: false))]);
            string? stopped = null;
            var waiting = new JobStep("web-01 → pve2", async (context, token) =>
            {
                await context.FollowAsync(Upid1);
                await Task.Delay(Timeout.Infinite, token);
                return null;
            })
            {
                Pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("web-01", "pve1")))
                {
                    Stop = (upid, _, _) =>
                    {
                        stopped = upid;
                        return Task.CompletedTask;
                    }
                }
            };

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [waiting], 1);
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == started.Id)?.Steps[0].Upid == Upid1);

            await runner.PassStepAsync(started.Id, 0, _User);
            await EventuallyAsync(() => finished.Count > 0);

            Assert.Multiple(() =>
            {
                Assert.That(stopped, Is.Null, "aucune tâche finie arrêtée");
                Assert.That(finished[0].Steps[0].State, Is.EqualTo(JobState.Skipped));
            });
        }

        async Task RetryStepAsync_WhenTheTaskWasLostWithItsNode_ShouldRunThatStepAloneAgainAndCloseTheJob()
        {
            _Tracker.WaitAsync(Upid1, Arg.Any<CancellationToken>()).Returns(TaskOf(Upid1, TaskState.Error, lost: true));
            _Tracker.WaitAsync(Upid2, Arg.Any<CancellationToken>()).Returns(TaskOf(Upid2, TaskState.Ok, lost: false));
            var launched = 0;
            var other = 0;
            var runner = Runner();
            var started = await runner.StartAsync(ToolIds.Onboot, "Redémarrer", TestData.Datacenter(), _User,
            [
                new JobStep("web-01", _ => Task.FromResult<string?>(++launched == 1 ? Upid1 : Upid2)),
                new JobStep("web-02", _ =>
                {
                    other++;
                    return Task.FromResult<string?>(null);
                })
            ], 1);
            var lost = await WaitFinishedAsync(runner, started.Id);

            await runner.RetryStepAsync(started.Id, 0, _User);
            await EventuallyAsync(() => runner.Get(started.Id) is { IsFinished: true } j && j.Steps[0].State == JobState.Ok);
            var retried = runner.Get(started.Id)!;

            Assert.Multiple(() =>
            {
                Assert.That(lost.Steps[0].CanRetry, Is.True, "tâche perdue avec son nœud : « Relancer la tâche »");
                Assert.That(lost.Steps[1].CanRetry, Is.False);
                Assert.That(lost.State, Is.EqualTo(JobState.Warning));
                Assert.That(launched, Is.EqualTo(2), "l'étape repart");
                Assert.That(other, Is.EqualTo(1), "les autres étapes ne repartent pas");
                Assert.That(retried.State, Is.EqualTo(JobState.Ok), "job refermé avec son nouveau bilan");
                Assert.That(retried.Steps[0].CanRetry, Is.False);
                Assert.That(retried.Steps[0].Upid, Is.EqualTo(Upid2));
            });
            _Arming.Received().IsArmed(_User.Id, Arg.Any<DatacenterRecord>());
        }

        async Task PassStepAsync_WhenTheTrackerSeesTheStoppedTaskFailBeforeTheCancel_ShouldEndSkippedNotFailed()
        {
            var runner = Runner();
            var finished = new List<JobDto>();
            runner.Finished += finished.Add;
            var end = new TaskCompletionSource<TaskDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            _Tracker.WaitAsync(Upid1, Arg.Any<CancellationToken>()).Returns(end.Task);
            var jobId = "";
            var moving = new JobStep("web-01 → pve2", (_, _) => Task.FromResult<string?>(Upid1))
            {
                Pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("web-01", "pve1")))
                {
                    Stop = async (_, _, _) =>
                    {
                        // Forced order: the follow-up reports the stopped task as failed ("interrupted by signal") before the cancellation of the step.
                        end.SetResult(await TaskOf(Upid1, TaskState.Error, lost: false));
                        await EventuallyAsync(() => runner.GetRecent().First(j => j.Id == jobId).Steps[0].State != JobState.Running);
                    }
                }
            };

            jobId = (await runner.StartAsync(ToolIds.Rebalance, "Rééquilibrer", TestData.Datacenter(), _User, [moving], 1)).Id;
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == jobId)?.Steps[0].Upid == Upid1);

            await runner.PassStepAsync(jobId, 0, _User);
            await EventuallyAsync(() => finished.Count > 0);

            Assert.Multiple(() =>
            {
                Assert.That(finished[0].Steps[0].State, Is.EqualTo(JobState.Skipped), "passée, pas en échec : l'issue de la tâche arrêtée ne compte pas");
                Assert.That(finished[0].Steps[0].Passed, Is.True, "marquée passée : comptée « passée », pas « non lancée »");
            });
            await EventuallyAsync(() => EndAudits().Count == 1);
            Assert.That(EndAudits().Single().Context.CurrentDetail?.ToString(), Does.Contain("fin du job, passée (0/1 étape(s), 0 en échec)"));
        }

        async Task RecoverAsync_ShouldInterruptJobsLeftRunningAndReloadRecentOnes()
        {
            var stale = Job("coupe", JobState.Running, _Now.AddMinutes(-30),
                new JobStepDto { Index = 0, Label = "a", State = JobState.Ok },
                new JobStepDto { Index = 1, Label = "b", State = JobState.Running, Upid = "UPID:pve-node-01:1:2:3:qmigrate:101:x:" },
                new JobStepDto { Index = 2, Label = "c", State = JobState.Pending });
            var finished = Job("fini", JobState.Ok, _Now.AddHours(-2));
            _Store.GetUnfinishedAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([stale]);
            // As in the database at read time: the line read just before the resume is still "running".
            _Store.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([stale, finished]);
            var runner = Runner();

            await runner.RecoverAsync(CancellationToken.None);

            var interrupted = runner.Get("coupe")!;
            _ = _Store.Received(1).GetUnfinishedAsync(_Now, Arg.Any<CancellationToken>());
            _ = _Store.Received(1).SaveAsync(Arg.Is<JobDto>(j => j.Id == "coupe" && j.State == JobState.Interrupted), Arg.Any<CancellationToken>());
            var end = EndAudits().Single();
            Assert.Multiple(() =>
            {
                Assert.That(interrupted.State, Is.EqualTo(JobState.Interrupted));
                Assert.That(interrupted.IsFinished, Is.True, "le labo ne doit plus croire l'environnement occupé");
                Assert.That(interrupted.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Error, JobState.Skipped }));
                Assert.That(interrupted.Steps[1].Message, Is.EqualTo(Messages.Jobs_StepInterruptedTaskLaunched), "la tâche lancée a continué");
                Assert.That(runner.GetRecent().Select(j => j.Id), Is.EqualTo(new[] { "coupe", "fini" }));
                Assert.That(end.User.Id, Is.EqualTo(stale.RequestedById));
                Assert.That(end.User.CorrelationId, Is.EqualTo(stale.CorrelationId), "la fin rejoint la chaîne du lancement");
                Assert.That(end.Context.Success, Is.False);
                Assert.That(end.Context.Datacenter!.Id, Is.EqualTo(stale.DatacenterId));
            });
        }

        async Task PassStepAsync_WhenTheStepIsPending_ShouldMarkItSkippedWithoutRunningItAndTheJobGoesOn()
        {
            var runner = Runner();
            var finished = new List<JobDto>();
            runner.Finished += finished.Add;
            var release = new TaskCompletionSource<string?>();
            var launched = 0;
            var moved = new JobStep("web-01 → pve2", _ =>
            {
                launched++;
                return Task.FromResult<string?>(null);
            }) { Pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("web-01", "pve1"))) };

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [new JobStep("long", _ => release.Task), moved], 1);
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == started.Id)?.Steps[0].State == JobState.Running);

            var after = await runner.PassStepAsync(started.Id, 1, _User);
            release.SetResult(null);
            await EventuallyAsync(() => finished.Count > 0);

            var step = finished[0].Steps[1];
            Assert.Multiple(() =>
            {
                Assert.That(after.Steps[1].State, Is.EqualTo(JobState.Skipped), "marquée tout de suite");
                Assert.That(step.State, Is.EqualTo(JobState.Skipped));
                Assert.That(step.Message, Does.Contain("alice@example.com").And.Contain("web-01").And.Contain("pve1"));
                Assert.That(launched, Is.Zero, "jamais lancée");
                Assert.That(finished[0].State, Is.EqualTo(JobState.Ok), "sans échec : le job continue et finit");
            });
        }

        async Task RunAsync_WhenTheNodeOfTheTaskIsMute_ShouldShowTheWaitInYellowOnTheStep()
        {
            // The follow-up waits for the node; the step shows it like the wait for a lock.
            Func<TaskNodeWait?, Task>? onWait = null;
            _Tracker.WatchNodeAsync(Upid1, Arg.Do<Func<TaskNodeWait?, Task>>(f => onWait = f)).Returns(Task.CompletedTask);
            var end = new TaskCompletionSource<TaskDto>();
            _Tracker.WaitAsync(Upid1, Arg.Any<CancellationToken>()).Returns(end.Task);
            var runner = Runner();

            var started = await runner.StartAsync(ToolIds.Onboot, "Redémarrer web-01", TestData.Datacenter(), _User, [new JobStep("web-01", _ => Task.FromResult<string?>(Upid1))], 1);
            await EventuallyAsync(() => onWait is not null);
            await onWait!(new TaskNodeWait("pve-node-03", _Now, _Now, _Now.AddSeconds(15), _Now.AddMinutes(240)));
            var waiting = runner.Get(started.Id)!.Steps.Single().Watch;
            await onWait(null);
            var back = runner.Get(started.Id)!.Steps.Single().Watch;
            end.SetResult(await TaskOf(Upid1, TaskState.Ok, lost: false));
            var done = await WaitFinishedAsync(runner, started.Id);

            Assert.Multiple(() =>
            {
                Assert.That(waiting?.Reason, Does.Contain("pve-node-03"), "en jaune, avec le nœud attendu");
                Assert.That(waiting?.Deadline, Is.EqualTo(_Now.AddMinutes(240)));
                Assert.That(back, Is.Null, "nœud de retour : plus d'attente");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
            });
        }

        async Task CancelAsync_WhenAskedTwice_ShouldAuditTheInterruptionOnceUnderTheCaller()
        {
            var runner = Runner();
            var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User,
                [new JobStep("long", _ => release.Task), Immediate("b")], 1);
            var bob = new AppUser("user:bob", "bob@example.com", [], null, null);

            var first = await runner.CancelAsync(started.Id, bob);
            var second = await runner.CancelAsync(started.Id, bob);
            release.SetResult(null);
            await WaitFinishedAsync(runner, started.Id);

            var interruptions = _Audit.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IAuditService.LogAsync)).Select(c => c.GetArguments())
                .Where(a => a[4] is AuditContext { CurrentDetail: { } detail } && detail.ToString().Contains("interruption demandée", StringComparison.Ordinal)).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(first, Is.True);
                Assert.That(second, Is.True, "demande toujours prise en compte");
                Assert.That(interruptions, Has.Count.EqualTo(1), "une seule entrée");
                Assert.That(((AppUser)interruptions[0][0]!).Email, Is.EqualTo("bob@example.com"), "qui a interrompu, pas le lanceur");
                Assert.That(interruptions[0][3], Is.EqualTo(started.Id));
                Assert.That(interruptions[0][1], Is.EqualTo(AuditActions.JobCancel), "« Job interrompu », pas « Outil lancé »");
            });
        }

        async Task RunReadAsync_WhenReadsSucceed_ShouldWriteAJobOfAllDatacentersWithoutArmingNorAudit()
        {
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);
            var runner = Runner();
            var read = 0;
            // No arming: a reread writes nothing.

            var done = await runner.RunReadAsync("Relecture du rapport Réseau", AppUser.System, [("Datacenters", _ => Task.FromResult(++read))], CancellationToken.None);

            var saved = CallsTo(nameof(IJobRepository.SaveAsync)).Select(c => (JobDto)c.GetArguments()[0]!).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(read, Is.EqualTo(1), "lecture menée et attendue");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Tool, Is.EqualTo(ToolIds.ReportRead));
                Assert.That(done.DatacenterId, Is.EqualTo(global::Entities.Services.JobRules.AllDatacentersId), "vu par qui lit toute l'infrastructure");
                Assert.That(global::Entities.Services.JobRules.IsSystem(done.RequestedBy), Is.True, "démarré par Système");
                Assert.That(done.EndedAt, Is.Not.Null);
                Assert.That(saved.Select(j => j.State), Is.EqualTo(new[] { JobState.Running, JobState.Ok }), "écrit au début et à la fin");
                Assert.That(runner.GetRecent(), Is.Empty, "finie, elle quitte la mémoire");
            });
            Assert.That(_Audit.ReceivedCalls(), Is.Empty, "lecture seule : ni audit, ni n°");
        }

        async Task StartAsync_ShouldWriteTheJobThenEachStepThenTheEnd()
        {
            var runner = Runner();

            var started = await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [Immediate("a"), Immediate("b")], 1);
            await EventuallyAsync(() => CallsTo(nameof(IJobRepository.SaveAsync)).Count == 2);

            var saved = CallsTo(nameof(IJobRepository.SaveAsync)).Select(c => (JobDto)c.GetArguments()[0]!).ToList();
            var steps = CallsTo(nameof(IJobRepository.SaveStepAsync)).Select(c => (JobStepDto)c.GetArguments()[1]!).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(saved[0].State, Is.EqualTo(JobState.Running), "écrit au lancement");
                Assert.That(saved[0].Steps.All(s => s.State == JobState.Pending), Is.True);
                Assert.That(saved[0].CorrelationId, Is.EqualTo("semaphore-42"), "ID de corrélation de la requête de lancement");
                Assert.That(saved[1].State, Is.EqualTo(JobState.Ok), "réécrit en entier à la fin");
                Assert.That(saved[1].EndedAt, Is.Not.Null);
                Assert.That(steps.Select(s => (s.Index, s.State)), Is.EquivalentTo(new[]
                {
                    (0, JobState.Running), (0, JobState.Ok), (1, JobState.Running), (1, JobState.Ok)
                }), "chaque changement d'étape");
                Assert.That(saved.All(j => j.Id == started.Id), Is.True);
            });
        }

        async Task SearchAsync_ShouldShowJobsStillInMemoryAtTheirLiveState()
        {
            var gate = new TaskCompletionSource<string?>();
            var runner = Runner();
            var started = await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [new JobStep("lent", _ => gate.Task)], 1);
            await EventuallyAsync(() => runner.Get(started.Id)!.Steps[0].State == JobState.Running);
            var stale = new JobSummaryDto
            {
                Id = started.Id, Tool = ToolIds.Onboot, Title = "Aligner onboot", DatacenterId = "dc1", DatacenterName = "Paris dc1", RequestedBy = _User.Email,
                State = JobState.Running, StepCount = 1
            };
            _Store.SearchAsync(Arg.Any<JobQuery>(), Arg.Any<CancellationToken>()).Returns(new JobPage { Items = [stale with { State = JobState.Pending }], Total = 1 });

            var page = await runner.SearchAsync(new JobQuery(), CancellationToken.None);
            gate.SetResult(null);

            Assert.Multiple(() =>
            {
                Assert.That(page.Total, Is.EqualTo(1));
                Assert.That(page.Items.Single().State, Is.EqualTo(JobState.Running), "la mémoire fait foi");
                Assert.That(page.Items.Single().StepCount, Is.EqualTo(1));
            });
        }

        async Task StartAsync_WhenDatacenterIsLocked_ShouldRefuseAndAuditTheRefusal()
        {
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);
            var runner = Runner();
            var datacenter = TestData.Datacenter();

            var error = await Assert.ThrowsAsync<ApiException>(() =>
                runner.StartAsync(ToolIds.Evacuate, "Vider pve-node-03", datacenter, _User, [Immediate("a")], 1));

            var refusal = _Audit.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IAuditService.LogAsync)).GetArguments();
            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(refusal[1], Is.EqualTo(AuditActions.RunTool));
                Assert.That(refusal[2], Is.EqualTo(AuditEntityTypes.Datacenter), "aucun job n'est créé");
                Assert.That(refusal[3], Is.EqualTo(datacenter.Id));
                Assert.That(((AuditContext)refusal[4]!).Success, Is.False);
                Assert.That(((AuditContext)refusal[4]!).CurrentDetail?.ToString(), Does.Contain("Vider pve-node-03"));
                Assert.That(runner.GetRecent(), Is.Empty);
            });
            _ = _Store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
        }

        async Task RunReadAsync_WhenAReadFails_ShouldRunTheNextOneThenRethrowTheFailure()
        {
            var runner = Runner();
            var second = false;

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunReadAsync("Relecture des rapports", AppUser.System,
            [
                ("PRA", _ => throw new InvalidOperationException("dc1 injoignable")),
                ("Sauvegardes", _ => Task.FromResult(second = true))
            ], CancellationToken.None));
            await EventuallyAsync(() => CallsTo(nameof(IJobRepository.SaveAsync)).Count == 2);

            var final = (JobDto)CallsTo(nameof(IJobRepository.SaveAsync))[1].GetArguments()[0]!;
            Assert.Multiple(() =>
            {
                Assert.That(error!.Message, Is.EqualTo("dc1 injoignable"));
                Assert.That(second, Is.True, "une lecture en échec n'arrête pas les suivantes");
                Assert.That(final.State, Is.EqualTo(JobState.Warning));
                Assert.That(final.Steps[0].Message, Is.EqualTo("dc1 injoignable"), "la raison reste dans l'étape");
            });
        }

        async Task RetryStepAsync_WhenTheFailureIsOrdinaryOrTheDatacenterIsLocked_ShouldRefuse()
        {
            _Tracker.WaitAsync(Upid1, Arg.Any<CancellationToken>()).Returns(TaskOf(Upid1, TaskState.Error, lost: false));
            _Tracker.WaitAsync(Upid2, Arg.Any<CancellationToken>()).Returns(TaskOf(Upid2, TaskState.Error, lost: true));
            var runner = Runner();
            var started = await runner.StartAsync(ToolIds.Onboot, "Redémarrer", TestData.Datacenter(), _User,
                [new JobStep("web-01", _ => Task.FromResult<string?>(Upid1)), new JobStep("web-02", _ => Task.FromResult<string?>(Upid2))], 1);
            await WaitFinishedAsync(runner, started.Id);

            var ordinary = await Assert.ThrowsAsync<ApiException>(() => runner.RetryStepAsync(started.Id, 0, _User));
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);
            var locked = await Assert.ThrowsAsync<ApiException>(() => runner.RetryStepAsync(started.Id, 1, _User));

            Assert.Multiple(() =>
            {
                Assert.That(ordinary!.Message, Is.EqualTo(Messages.Jobs_Retry_NotPossible));
                Assert.That(locked!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "armement exigé");
                Assert.That(runner.Get(started.Id)!.Steps[1].State, Is.EqualTo(JobState.Error), "rien ne repart");
            });
        }

        async Task RunAsync_WhenAStepOnlyWarns_ShouldNotAuditPartialFailures()
        {
            var runner = Runner();

            await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [new JobStep("a", (context, _) =>
            {
                context.Warn("à revoir");
                return Task.FromResult<string?>(null);
            })], 1);
            await EventuallyAsync(() => EndAudits().Count == 1);

            Assert.That(EndAudits().Single().Context.CurrentDetail?.ToString(), Does.Contain("fin du job, avec avertissements (1/1").And.Contain("0 en échec").And.Not.Contain("échecs partiels"));
        }

        async Task RunAsync_WhenEveryStepFails_ShouldEndInErrorAndAuditTheEnd()
        {
            var runner = Runner();

            var started = await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [Failing("a"), Failing("b")], 1);
            var done = await WaitFinishedAsync(runner, started.Id);
            await EventuallyAsync(() => EndAudits().Count == 1);

            var end = EndAudits().Single();
            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.EqualTo(JobState.Error), "aucune étape n'a abouti");
                Assert.That(done.Failed, Is.EqualTo(2));
                Assert.That(end.User, Is.EqualTo(_User), "même identité, donc même ID de corrélation, que le lancement");
                Assert.That(end.Context.Success, Is.False);
                Assert.That(end.Context.CurrentDetail?.ToString(), Does.Contain("en erreur").And.Contain("2 en échec"));
            });
        }

        async Task PurgeAsync_ShouldDeleteOldJobsFromDatabaseAndMemory()
        {
            _Store.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns([Job("recent", JobState.Ok, _Now.AddDays(-1)), Job("vieux", JobState.Warning, _Now.AddDays(-120))]);
            _Store.PurgeAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(1);
            var runner = Runner(retentionDays: 90);
            await runner.RecoverAsync(CancellationToken.None);

            var purged = await runner.PurgeAsync(CancellationToken.None);

            _ = _Store.Received(1).PurgeAsync(_Now.AddDays(-90), Arg.Any<CancellationToken>());
            Assert.Multiple(() =>
            {
                Assert.That(purged, Is.EqualTo(1));
                Assert.That(runner.Get("vieux"), Is.Null);
                Assert.That(runner.Get("recent"), Is.Not.Null);
            });
        }

        async Task StartAsync_WhenDatabaseWritesFail_ShouldStillRunTheJobToTheEnd()
        {
            _Store.SaveAsync(Arg.Any<JobDto>(), Arg.Any<CancellationToken>()).Returns(_ => Task.FromException(new InvalidOperationException("base indisponible")));
            _Store.SaveStepAsync(Arg.Any<string>(), Arg.Any<JobStepDto>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException(new InvalidOperationException("base indisponible")));
            var runner = Runner();

            var started = await runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [Immediate("a"), Immediate("b")], 2);
            var done = await WaitFinishedAsync(runner, started.Id);

            Assert.Multiple(() =>
            {
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
                Assert.That(done.Steps.All(s => s.State == JobState.Ok), Is.True);
                Assert.That(runner.GetRecent().Single().Id, Is.EqualTo(started.Id), "la mémoire reste la référence");
            });
        }

        async Task RunReadAsync_WhenFailuresAreNotThrown_ShouldReturnEachFailureInItsStep()
        {
            var runner = Runner();
            var user = new AppUser("user:alice", "alice@example.com", [], null, null);

            var done = await runner.RunReadAsync("Relecture du rapport PRA", user,
                [("dc1", _ => throw new InvalidOperationException("dc1 injoignable")), ("dc2", _ => Task.CompletedTask)], CancellationToken.None, throwOnFailure: false);

            Assert.Multiple(() =>
            {
                Assert.That(done.RequestedBy, Is.EqualTo("alice@example.com"), "démarré par la personne qui clique");
                Assert.That(done.Steps.Select(s => (s.Label, s.State)), Is.EqualTo(new[] { ("dc1", JobState.Error), ("dc2", JobState.Ok) }));
                Assert.That(done.Steps[0].Message, Is.EqualTo("dc1 injoignable"));
            });
        }

        async Task GetAsync_WhenJobIsNoLongerInMemory_ShouldReadTheHistory()
        {
            var old = Job("ancien", JobState.Ok, _Now.AddDays(-3));
            _Store.GetAsync("ancien", Arg.Any<CancellationToken>()).Returns(old);
            var runner = Runner();

            await Assert.MultipleAsync(async () =>
            {
                Assert.That(runner.Get("ancien"), Is.Null, "lecture synchrone : mémoire seulement");
                Assert.That(await runner.GetAsync("ancien", CancellationToken.None), Is.EqualTo(old));
                Assert.That(await runner.GetAsync("inconnu", CancellationToken.None), Is.Null);
            });
        }

        async Task PassStepAsync_WhenTheResolverIsNotArmed_ShouldRefuseWithALockedError()
        {
            var runner = Runner();
            var release = new TaskCompletionSource<string?>();
            var step = new JobStep("web-01 → pve2", _ => release.Task) { Pass = new JobStepPass(JobPassKind.Guest, _ => Task.FromResult(new JobPassPlace("web-01", "pve1"))) };
            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [step], 1);
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == started.Id)?.Steps[0].State == JobState.Running);
            _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(false);

            await Assert.ThrowsAsync<ApiException>(() => runner.PassStepAsync(started.Id, 0, _User));
            release.SetResult(null);
        }

        // <summary>Job cut off by a restart: its requester receives an e-mail ("jobs.coupe.notifier", on by default), nothing more if it is
        // off.</summary>
        async Task RecoverAsync_WhenAJobWasCutOff_ShouldMailItsRequesterUnlessTurnedOff(bool notify, int expected)
        {
            _Store.GetUnfinishedAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns([Job("coupe", JobState.Running, _Now.AddMinutes(-30))]);
            _Store.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
            var notifications = Substitute.For<INotificationService>();
            var runner = Runner(notifications: notifications,
                settings: CatalogSettings.With((MaintenanceSettings.RetentionDays, 90), (MaintenanceSettings.NotifyInterrupted, notify)));

            await runner.RecoverAsync(CancellationToken.None);

            await notifications.Received(expected).SendToUserAsync("bob@example.com", Arg.Is<Func<NotificationText>>(f => f().Subject.Contains("Vider pve-node-03")),
                Arg.Is<NotificationLink?>(l => l != null && l.EntityId == "coupe"), Arg.Any<AppUser>(), Arg.Any<string?>());
        }

        async Task StartAsync_WhenTheJobEnds_ShouldRaiseFinishedOnce()
        {
            var runner = Runner();
            var finished = new List<JobDto>();
            runner.Finished += finished.Add;

            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [Immediate("a"), Immediate("b")], 1);
            await EventuallyAsync(() => finished.Count > 0);

            Assert.That(finished.Select(j => (j.Id, j.State)), Is.EqualTo(new[] { (started.Id, JobState.Ok) }), "une fois, à la fin seulement");
        }

        async Task PassStepAsync_WhenTheStepHasNoPass_ShouldRefuseIt()
        {
            var runner = Runner();
            var release = new TaskCompletionSource<string?>();
            var started = await runner.StartAsync(ToolIds.Maintenance, "Maintenance de pve1", TestData.Datacenter(), _User, [new JobStep("long", _ => release.Task)], 1);
            await EventuallyAsync(() => runner.GetRecent().FirstOrDefault(j => j.Id == started.Id)?.Steps[0].State == JobState.Running);

            await Assert.ThrowsAsync<ApiException>(() => runner.PassStepAsync(started.Id, 0, _User));
            release.SetResult(null);
        }

        async Task RecoverAsync_WhenDatabaseIsDown_ShouldStartWithAnEmptyPanel()
        {
            _Store.GetUnfinishedAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException<IReadOnlyList<JobDto>>(new InvalidOperationException("base indisponible")));
            var runner = Runner();

            await runner.RecoverAsync(CancellationToken.None);

            Assert.That(runner.GetRecent(), Is.Empty);
        }

        async Task SearchAsync_WhenPeriodIsInverted_ShouldRefuseBeforeReadingTheDatabase()
        {
            var runner = Runner();

            var error = await Assert.ThrowsAsync<ApiException>(() => runner.SearchAsync(new JobQuery { From = _Now, To = _Now.AddDays(-1) }, CancellationToken.None));

            Assert.That(error!.Message, Is.EqualTo(Messages.Jobs_Validation_Period));
            _ = _Store.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
        }

        async Task PurgeAsync_WhenRetentionIsZero_ShouldKeepEverything()
        {
            var runner = Runner(retentionDays: 0);

            Assert.That(await runner.PurgeAsync(CancellationToken.None), Is.Zero);
            _ = _Store.DidNotReceiveWithAnyArgs().PurgeAsync(default, default);
        }
    }

    // ------------------------------------------------------------------------------------------------

    private const string Upid1 = "UPID:pve-node-03:00000001:00000001:6718A000:qmreboot:101:root@pam:";
    private const string Upid2 = "UPID:pve-node-03:00000002:00000002:6718A001:qmreboot:101:root@pam:";

    private static Task<TaskDto> TaskOf(string upid, TaskState state, bool lost) => Task.FromResult(new TaskDto
    {
        Upid = upid, DatacenterId = "dc1", DatacenterName = "Paris dc1", Node = "pve-node-03", State = state, Lost = lost,
        ExitStatus = state == TaskState.Ok ? "OK" : "Nœud pve-node-03 sans réponse depuis 240 min : issue inconnue."
    });

    private JobRunner Runner(int retentionDays = 90, INotificationService? notifications = null, ISettingsService? settings = null) => new(_Tracker, _Arming,
        Substitute.For<ITokenArmingGrants>(), _Audit, _Notifier, _Store, notifications ?? Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(),
        settings ?? Settings(retentionDays), _Time, new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);

    /// <summary>Settings at their default, except the history retention.</summary>
    private static ISettingsService Settings(int retentionDays) => CatalogSettings.With((MaintenanceSettings.RetentionDays, retentionDays));

    private static JobStep Immediate(string label) => new(label, _ => Task.FromResult<string?>(null));

    private static JobStep Failing(string label) => new(label, _ => throw new InvalidOperationException("échec de " + label));

    private static JobDto Job(string id, JobState state, DateTimeOffset startedAt, params JobStepDto[] steps) => new()
    {
        Id = id,
        Tool = ToolIds.Evacuate,
        Title = "Vider pve-node-03",
        DatacenterId = "dc1",
        DatacenterName = "Paris DC1",
        RequestedBy = "bob@example.com",
        RequestedById = "user:bob",
        CorrelationId = "corr-" + id,
        StartedAt = startedAt,
        EndedAt = state is JobState.Running or JobState.Pending ? null : startedAt.AddMinutes(5),
        State = state,
        Steps = steps.Length == 0 ? [new JobStepDto { Index = 0, Label = "a", State = JobState.Ok }] : steps
    };

    private List<NSubstitute.Core.ICall> CallsTo(string method) => _Store.ReceivedCalls().Where(c => c.GetMethodInfo().Name == method).ToList();

    /// <summary>End-of-job audit entries (RunTool whose detail says "fin du job").</summary>
    private List<(AppUser User, AuditContext Context)> EndAudits() => _Audit.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IAuditService.LogAsync))
        .Select(c => c.GetArguments())
        .Where(a => (string)a[1]! == AuditActions.RunTool && a[4] is AuditContext { CurrentDetail: { } detail } && detail.ToString().Contains("fin du job", StringComparison.Ordinal))
        .Select(a => ((AppUser)a[0]!, (AuditContext)a[4]!))
        .ToList();

    private static async Task<JobDto> WaitFinishedAsync(JobRunner runner, string id)
    {
        await EventuallyAsync(() => runner.Get(id) is { IsFinished: true });
        return runner.Get(id)!;
    }

    [Test]
    public void Linked_WhenTheStepWasPassedAndProxmoxSaysError_ShouldBeInterruptedNotAFailure()
    {
        // "Skip" stops the task, Proxmox answers "unexpected status" (Error); a real error remains an error.
        var task = new TaskDto { Upid = "UPID:n1:1", DatacenterId = "dc", DatacenterName = "Metz", Node = "n1", State = TaskState.Error, ExitStatus = "unexpected status" };

        var passed = JobRunner.Linked(task, "job1", "Déplacer", passed: true);
        var failed = JobRunner.Linked(task, "job1", "Déplacer", passed: false);

        Assert.Multiple(() =>
        {
            Assert.That((passed.State, passed.ExitStatus, passed.JobId), Is.EqualTo((TaskState.Warning, global::Entities.Services.TaskExitRules.InterruptedBySignal, "job1")));
            Assert.That(failed.State, Is.EqualTo(TaskState.Error));
        });
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition non atteinte à temps");
            await Task.Delay(20);
        }
    }
}
