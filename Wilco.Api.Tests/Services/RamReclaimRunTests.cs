using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using NSubstitute.ExceptionExtensions;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     "Free host RAM": a VM taken from end to end, and the invariant "balloon ALWAYS given back once an inflation has been
///     requested" (balloon failure, wait without movement, interruption); nothing is touched if the agent fails before; rights and limits
///     of the controller; fake Proxmox in the real format (memhost, monitor).
/// </summary>
[TestFixture]
public sealed class RamReclaimRunTests
{
    private const long Gib = ByteUnits.Gib;

    private static readonly RamReclaimRunOptions _Options = new(1, new RamReclaimMargins(10, 512), TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5), 80);

    private static RamReclaimFacts Facts(long? host = 30 * Gib, long? actual = 32 * Gib) =>
        new(101, "web-01", "pve1", GuestStatuses.Running, false, null, "l26", [], 32768, null, true, true, host, actual, 32 * Gib, 22 * Gib);

    private static RamReclaimVmDto Plan(RamReclaimMethod method = RamReclaimMethod.CacheThenBalloon) =>
        new(101, "web-01", "pve1", false, GuestStatuses.Running, 32768, 30 * Gib, 10 * Gib, 19 * Gib, 11264, method, null, false);

    private const string Meminfo = "MemTotal: 33554432 kB\nMemAvailable: 29360128 kB\n";

    private static IRamReclaimGuest Guest(params RamReclaimFacts[] reads)
    {
        var guest = Substitute.For<IRamReclaimGuest>();
        guest.ReadAsync(Arg.Any<CancellationToken>()).Returns(reads[0], reads.Skip(1).ToArray());
        guest.RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Meminfo);
        return guest;
    }

    private static Task<RamReclaimVmProgressDto> Run(IRamReclaimGuest guest, RamReclaimVmDto? plan = null, CancellationToken interrupted = default) =>
        RamReclaimRun.RunAsync(guest, plan ?? Plan(), _Options, _ => Task.CompletedTask, interrupted);

    [Test]
    public async Task RunAsync_WhenTheFirstReadFails_ShouldFinishInFailureWithoutTouchingTheVm()
    {
        var guest = Substitute.For<IRamReclaimGuest>();
        guest.ReadAsync(Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.NotFound("VM 101 introuvable"));
        var reports = new List<RamReclaimVmProgressDto>();

        var result = await RamReclaimRun.RunAsync(guest, Plan(), _Options, p => { reports.Add(p); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result is { Phase: RamReclaimPhase.Finished, Outcome: RamReclaimOutcome.Failed }, Is.True);
            Assert.That(reports.Last().Phase, Is.EqualTo(RamReclaimPhase.Finished), "jamais « En attente » pour toujours");
        });
        await guest.DidNotReceive().BalloonAsync(Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenTheJobWasInterruptedBeforeTheVmStarted_ShouldTouchNothing()
    {
        var guest = Guest(Facts(), Facts());

        var result = await Run(guest, interrupted: new CancellationToken(true));

        Assert.That(result.Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await guest.DidNotReceive().RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await guest.DidNotReceive().BalloonAsync(Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenTheRestoreFailsOnce_ShouldRetryItAndGiveTheBalloonBack()
    {
        var guest = Guest(Facts(), Facts(host: 5 * Gib, actual: 4608L * ByteUnits.Mib));
        guest.BalloonAsync(32768, true, Arg.Any<CancellationToken>()).Returns(_ => throw ApiException.InvalidState("595"), _ => Task.CompletedTask);

        var result = await Run(guest);

        Assert.That(result.Outcome, Is.EqualTo(RamReclaimOutcome.Done));
        await guest.Received(2).BalloonAsync(32768, true, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenTheBalloonIsGivenBack_ShouldNoteItBeforeInflatingAndForgetItAfter()
    {
        var guest = Guest(Facts(), Facts(host: 5 * Gib, actual: 4608L * ByteUnits.Mib));

        await Run(guest);

        Received.InOrder(() =>
        {
            _ = guest.MarkInflatedAsync(32768, Arg.Any<CancellationToken>());
            _ = guest.BalloonAsync(Arg.Any<long>(), false, Arg.Any<CancellationToken>());
            _ = guest.BalloonAsync(32768, true, Arg.Any<CancellationToken>());
            _ = guest.MarkRestoredAsync(Arg.Any<CancellationToken>());
        });
    }

    [Test]
    public async Task RunAsync_WhenTheProgressCannotBeWritten_ShouldStillGiveTheBalloonBack()
    {
        var guest = Guest(Facts(), Facts(host: 5 * Gib, actual: 4608L * ByteUnits.Mib));

        var result = await RamReclaimRun.RunAsync(guest, Plan(), _Options,
            p => p.Phase == RamReclaimPhase.Restore ? Task.FromException(new InvalidOperationException("base illisible")) : Task.CompletedTask, CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(RamReclaimOutcome.Done));
        await guest.Received(1).BalloonAsync(32768, true, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenTheRestoreKeepsFailing_ShouldKeepTheInflationNoteForTheHealthPage()
    {
        var guest = Guest(Facts(), Facts(host: 5 * Gib, actual: 4608L * ByteUnits.Mib));
        guest.BalloonAsync(32768, true, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.Forbidden("armement"));

        var result = await Run(guest);

        Assert.That(result.Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await guest.Received(1).MarkInflatedAsync(32768, Arg.Any<CancellationToken>());
        await guest.DidNotReceive().MarkRestoredAsync(Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_WhenScenarios_ShouldAlwaysGiveTheBalloonBack()
    {
        // Balloon reached: cache dropped (fixed command), target = 4 GiB used + 512 MB, given back to the assigned RAM, done.
        var ok = Guest(Facts(), Facts(host: 5 * Gib, actual: 4608L * ByteUnits.Mib));
        var done = await Run(ok);
        Assert.That(done.Outcome, Is.EqualTo(RamReclaimOutcome.Done));
        await ok.Received(1).RunFixedAsync(RamReclaimRules.DropCommand(1), Arg.Any<CancellationToken>());
        Received.InOrder(() =>
        {
            ok.BalloonAsync(4608, false, Arg.Any<CancellationToken>());
            ok.BalloonAsync(32768, true, Arg.Any<CancellationToken>());
        });

        // The inflation fails (timeout, cut): the balloon is given back anyway, the VM failed.
        var broken = Guest(Facts());
        broken.BalloonAsync(Arg.Any<long>(), false, Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.InvalidState("monitor timeout"));
        Assert.That((await Run(broken)).Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await broken.Received(1).BalloonAsync(32768, true, Arg.Any<CancellationToken>());

        // Balloon that does not move during the wait: failure "n'a pas répondu", balloon given back.
        var stuck = Guest(Facts(), Facts());
        var noMove = await Run(stuck);
        Assert.That(noMove.Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await stuck.Received(1).BalloonAsync(32768, true, Arg.Any<CancellationToken>());

        // Job interrupted during the wait (just after the inflation): given back anyway.
        using var cts = new CancellationTokenSource();
        var interrupted = Guest(Facts(), Facts(host: 20 * Gib));
        interrupted.BalloonAsync(Arg.Any<long>(), false, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            cts.Cancel();
            return Task.CompletedTask;
        });
        await Run(interrupted, interrupted: cts.Token);
        await interrupted.Received(1).BalloonAsync(32768, true, Arg.Any<CancellationToken>());

        // Agent failed before the balloon: no balloon touched.
        var silent = Guest(Facts());
        silent.RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).ThrowsAsync(ApiException.InvalidState("agent"));
        Assert.That((await Run(silent)).Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await silent.DidNotReceive().BalloonAsync(Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // VM that became ineligible (stopped) between the analysis and its step: nothing is touched.
        var stopped = Guest(Facts() with { Status = GuestStatuses.Stopped });
        Assert.That((await Run(stopped)).Outcome, Is.EqualTo(RamReclaimOutcome.Failed));
        await stopped.DidNotReceive().RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await stopped.DidNotReceive().BalloonAsync(Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // Agent silent just after the analysis (slow Windows): queried again, the VM is handled at the 2nd attempt.
        var retry = _Options with { AgentTries = 3, AgentPause = TimeSpan.FromMilliseconds(1) };
        var slow = Guest(Facts() with { AgentAnswers = false }, Facts(), Facts(host: 5 * Gib, actual: 4 * Gib));
        var late = await RamReclaimRun.RunAsync(slow, Plan(RamReclaimMethod.BalloonOnly), retry, _ => Task.CompletedTask, CancellationToken.None);
        Assert.That(late.Outcome, Is.EqualTo(RamReclaimOutcome.Done));
        await slow.DidNotReceive().RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        // Still silent after the attempts: not done, "agent absent ou muet", nothing reclaimed, no balloon touched.
        var mute = Guest(Facts() with { AgentAnswers = false });
        var never = await RamReclaimRun.RunAsync(mute, Plan(), retry, _ => Task.CompletedTask, CancellationToken.None);
        Assert.That((never.Outcome, never.RecoveredBytes, never.Reason), Is.EqualTo((RamReclaimOutcome.Failed, 0L, Messages.RamReclaim_Skip_NoAgent)));
        await mute.Received(3).ReadAsync(Arg.Any<CancellationToken>());
        await mute.DidNotReceive().BalloonAsync(Arg.Any<long>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // Balloon only (Windows, tag): no command in the VM.
        var windows = Guest(Facts(), Facts(host: 5 * Gib, actual: 4 * Gib));
        await Run(windows, Plan(RamReclaimMethod.BalloonOnly));
        await windows.DidNotReceive().RunFixedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await windows.Received(1).BalloonAsync(32768, true, Arg.Any<CancellationToken>());
    }

    [Test]
    public void Controller_WhenScenarios_ShouldReadWithoutArmingAndApplyWithToolRights() => Scenarios.Run(
        ("analyse : lecture de l'inventaire, limite standard", () =>
        {
            var type = typeof(RamReclaimController);
            Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.ReadInventory));
            Assert.That(type.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName, Is.EqualTo("standard"));
        }),
        ("lancement : droits des outils, limite bulk", () =>
        {
            var apply = typeof(RamReclaimController).GetMethod(nameof(RamReclaimController.ApplyAsync))!;
            Assert.That(apply.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.ApplyTools));
            Assert.That(apply.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName, Is.EqualTo("bulk"));
        }),
        ("rien à libérer à la relecture : chaque VM dit sa raison, jamais « Aucune modification » seul", () =>
        {
            var silent = Plan() with { VmId = 120, Name = "vm-windows", Windows = true, RecoverableBytes = 0, Skip = RamReclaimSkip.NoBalloonDriver };
            var text = RamReclaimRun.NothingToApplyText([silent, Plan() with { RecoverableBytes = 0 }]);
            Assert.That(text, Does.Contain("vm-windows : " + RamReclaimRun.SkipText(RamReclaimSkip.NoBalloonDriver)));
            Assert.That(text, Does.Contain("web-01 : " + Messages.RamReclaim_NothingLeft));
            Assert.That(RamReclaimRun.NothingToApplyText([]), Is.EqualTo(Messages.Validation_NothingToChange));
        }),
        ("faux Proxmox : memhost au format réel, le ballon gonflé fait baisser l'hôte, qui reste bas une fois rendu", () =>
        {
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-ram", Seed = 1, NodeCount = 1, TaskDuration = TimeSpan.Zero });
            var g = new FakeGuest { VmId = 990, Type = "qemu", Node = "pve-node-01", Status = "running", StartedAt = DateTimeOffset.UtcNow };
            g.Config["memory"] = "8192";
            g.Config["ostype"] = "l26";
            var before = (long)state.GuestStatus(g)["memhost"]!;
            Assert.That(before, Is.GreaterThan(0));
            state.Monitor(g, "balloon 2048");
            Assert.That((long)state.GuestStatus(g)["memhost"]!, Is.LessThanOrEqualTo(2048L << 20));
            state.Monitor(g, "balloon 8192");
            var status = state.GuestStatus(g);
            Assert.That((long)status["balloon"]!, Is.EqualTo(8192L << 20));
            Assert.That((long)status["memhost"]!, Is.LessThanOrEqualTo(2048L << 20));
        }));
}
