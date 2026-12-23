using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Fixed, try again" on a blocking subtask that failed, without database or Proxmox: failed steps replayed then the rest
///     resumes, still failed the job stays suspended, precondition replayed with the steps it had held back, nothing to replay refused.
/// </summary>
[TestFixture]
public sealed class JobRunnerReplayTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");
    private static readonly AppUser _Admin = new("user:bob", "bob@example.com", [], null, "corr-2");

    private IArmingService _Arming = null!;
    private IAuditService _Audit = null!;

    [SetUp]
    public void SetUp()
    {
        _Arming = Substitute.For<IArmingService>();
        _Arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        _Audit = Substitute.For<IAuditService>();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            null,
            ("RetryPhaseAsync_WhenTheFailedStepsNowSucceed_ShouldResumeTheJobAsIfNothingHadFailed", RetryPhaseAsync_WhenTheFailedStepsNowSucceed_ShouldResumeTheJobAsIfNothingHadFailed),
            ("RetryPhaseAsync_WhenAStepFailsAgain_ShouldKeepTheJobSuspendedWithoutRunningTheNextPhase", RetryPhaseAsync_WhenAStepFailsAgain_ShouldKeepTheJobSuspendedWithoutRunningTheNextPhase),
            ("RetryPhaseAsync_WhenAGuardFailed_ShouldReplayItThenTheStepsItHeldBack", RetryPhaseAsync_WhenAGuardFailed_ShouldReplayItThenTheStepsItHeldBack),
            ("RetryPhaseAsync_WhenOnlyAPlanFailureFailed_ShouldRefuseWithTheReason", RetryPhaseAsync_WhenOnlyAPlanFailureFailed_ShouldRefuseWithTheReason),
            ("RetryPhaseAsync_WhenNothingAwaitsADecision_ShouldRefuse", RetryPhaseAsync_WhenNothingAwaitsADecision_ShouldRefuse),
            ("RetryPhaseAsync_WhenTheLastReplayIsStillClosingItsPhase_ShouldWaitForItThenReplay",
                RetryPhaseAsync_WhenTheLastReplayIsStillClosingItsPhase_ShouldWaitForItThenReplay));

        async Task RetryPhaseAsync_WhenTheFailedStepsNowSucceed_ShouldResumeTheJobAsIfNothingHadFailed()
        {
            var runner = Runner();
            var vmStopped = false;
            var next = false;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [
                    Immediate("web-01 → pve2"),
                    new JobStep("Éteindre db-01", _ => vmStopped ? Task.FromResult<string?>(null) : throw ApiException.InvalidState("db-01 ne s'arrête pas.")),
                    new JobStep("Nœud vide ?", _ => vmStopped ? Task.FromResult<string?>(null) : throw ApiException.InvalidState("db-01 tourne encore.")) { Closing = true }
                ]),
                JobPhase.Of("Mettre à jour", [new JobStep("mise à jour", _ =>
                {
                    next = true;
                    return Task.FromResult<string?>(null);
                })])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            vmStopped = true;
            await runner.RetryPhaseAsync(started.Id, _Admin);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(next, Is.True, "la suite reprend");
                Assert.That(done.State, Is.EqualTo(JobState.Ok), "comme si rien n'avait échoué");
                Assert.That(done.Phases[0] is { State: JobState.Ok, ContinuedBy: null, Message: null }, Is.True);
                Assert.That(done.Steps.Select(s => s.State), Is.All.EqualTo(JobState.Ok));
                Assert.That(Details(), Has.Some.Contains("réessayer la sous-tâche « Évacuer » (2"), "relance auditée");
            });
        }

        async Task RetryPhaseAsync_WhenAStepFailsAgain_ShouldKeepTheJobSuspendedWithoutRunningTheNextPhase()
        {
            var runner = Runner();
            var tries = 0;
            var next = false;
            JobPhase[] phases =
            [
                JobPhase.Of("Évacuer", [new JobStep("Éteindre db-01", _ =>
                {
                    Interlocked.Increment(ref tries);
                    throw ApiException.InvalidState("db-01 ne s'arrête pas.");
                })]),
                JobPhase.Of("Redémarrer", [new JobStep("reboot", _ =>
                {
                    next = true;
                    return Task.FromResult<string?>(null);
                })])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            await runner.RetryPhaseAsync(started.Id, _Admin);
            var again = await WaitAsync(runner, started.Id, j => tries == 2 && j.Phases[0].AwaitingDecision && j.Steps[0].State == JobState.Error);
            await Task.Delay(200);
            runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(again.Phases[0].Message, Does.Contain("db-01 ne s'arrête pas."), "le bandeau revient avec la raison");
                Assert.That(next, Is.False, "jamais de suite après un nouvel échec");
                Assert.That(done.State, Is.EqualTo(JobState.Error));
            });
        }

        async Task RetryPhaseAsync_WhenAGuardFailed_ShouldReplayItThenTheStepsItHeldBack()
        {
            var runner = Runner();
            var empty = false;
            var launched = new List<string>();
            JobPhase[] phases =
            [
                JobPhase.Of("Redémarrer", [
                    new JobStep("nœud vide", _ => empty ? Task.FromResult<string?>(null) : throw ApiException.InvalidState("1 VM encore là.")) { Guard = true },
                    Recording("redémarrage", launched),
                    Recording("attente du retour", launched) with { Closing = true }
                ])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            var suspended = await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            empty = true;
            await runner.RetryPhaseAsync(started.Id, _Admin);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(suspended.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Error, JobState.Skipped, JobState.Skipped }));
                Assert.That(launched, Is.EqualTo(new[] { "redémarrage", "attente du retour" }), "les étapes retenues par la précondition, clôture en dernier");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
            });
        }

        async Task RetryPhaseAsync_WhenTheLastReplayIsStillClosingItsPhase_ShouldWaitForItThenReplay()
        {
            // Qualification R14: the previous retry has finished its steps (banner back, nothing left "to launch" or "running") but is still writing
            // the end of its subtask (audit, slow database under load). "Fixed, try again" clicked at that instant was refused
            // ("A retry is already running") and the job stayed suspended: it now waits for the end of that write, then replays.
            var runner = Runner();
            var tries = 0;
            var empty = false;
            var hold = false;
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _Audit.LogAsync(Arg.Any<AppUser>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AuditContext?>()).Returns(call =>
            {
                var detail = ((AuditContext?)call.ArgAt<AuditContext?>(4))?.CurrentDetail?.ToString() ?? "";
                if (!Volatile.Read(ref hold) || !detail.Contains("sous-tâche « Redémarrer » :", StringComparison.Ordinal))
                    return Task.FromResult<string?>(null);
                reached.TrySetResult();
                return release.Task.ContinueWith(_ => (string?)null, TaskScheduler.Default);
            });
            JobPhase[] phases =
            [
                JobPhase.Of("Redémarrer", [
                    new JobStep("nœud vide", _ =>
                    {
                        Interlocked.Increment(ref tries);
                        return Volatile.Read(ref empty) ? Task.FromResult<string?>(null) : throw ApiException.InvalidState("1 VM encore là.");
                    }) { Guard = true },
                    Immediate("redémarrage")
                ])
            ];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            Volatile.Write(ref hold, true);
            await runner.RetryPhaseAsync(started.Id, _Admin);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var shown = runner.Get(started.Id)!;
            Volatile.Write(ref hold, false);
            Volatile.Write(ref empty, true);
            var again = runner.RetryPhaseAsync(started.Id, _Admin);
            await Task.Delay(200);
            release.TrySetResult();
            ApiException? refused = null;
            try
            {
                await again.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (ApiException ex)
            {
                refused = ex;
            }

            if (refused is not null)
                runner.Cancel(started.Id);
            var done = await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.Multiple(() =>
            {
                Assert.That(shown.Phases[0].AwaitingDecision && shown.Steps.All(s => s.State is not (JobState.Pending or JobState.Running or JobState.Waiting)),
                    Is.True, "l'écran montre « C'est réglé, réessayer » actif");
                Assert.That(refused?.Message, Is.Null, "le clic n'est pas refusé");
                Assert.That(tries, Is.EqualTo(3), "rejouée après la fin de la relance précédente");
                Assert.That(done.State, Is.EqualTo(JobState.Ok));
            });
        }

        async Task RetryPhaseAsync_WhenOnlyAPlanFailureFailed_ShouldRefuseWithTheReason()
        {
            var runner = Runner();
            JobPhase[] phases = [new("Évacuer", _ => throw ApiException.InvalidState("aperçu illisible")), JobPhase.Of("Fin", [Immediate("bilan")])];

            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, phases);
            await WaitAsync(runner, started.Id, j => j.Phases.Any(p => p.AwaitingDecision));
            var refused = await Assert.ThrowsAsync<ApiException>(() => runner.RetryPhaseAsync(started.Id, _Admin));
            runner.Cancel(started.Id);
            await WaitAsync(runner, started.Id, j => j.IsFinished);

            Assert.That(refused!.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Jobs_RetryPhase_Nothing, "Évacuer")));
        }

        async Task RetryPhaseAsync_WhenNothingAwaitsADecision_ShouldRefuse()
        {
            var runner = Runner();
            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, [JobPhase.Of("Fin", [Immediate("bilan")])]);
            await WaitAsync(runner, started.Id, j => j.IsFinished);

            var refused = await Assert.ThrowsAsync<ApiException>(() => runner.RetryPhaseAsync(started.Id, _Admin));

            Assert.That(refused, Is.Not.Null);
        }
    }

    // ------------------------------------------------------------------------------------------------

    private JobRunner Runner() => new(Substitute.For<ITaskTracker>(), _Arming, Substitute.For<ITokenArmingGrants>(), _Audit, Substitute.For<IHubNotifier>(),
        Substitute.For<IJobRepository>(), Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(), CatalogSettings.With(), TimeProvider.System,
        new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);

    private static JobStep Immediate(string label) => new(label, _ => Task.FromResult<string?>(null));

    private static JobStep Recording(string label, List<string> order) => new(label, _ =>
    {
        lock (order)
            order.Add(label);
        return Task.FromResult<string?>(null);
    });

    private List<string> Details() => _Audit.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IAuditService.LogAsync))
        .Select(c => ((AuditContext)c.GetArguments()[4]!).CurrentDetail?.ToString() ?? "")
        .ToList();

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
}
