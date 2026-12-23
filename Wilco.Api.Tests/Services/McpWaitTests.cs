using Entities.Models;
using Entities.Services;
using Wilco.Api.Mcp;

namespace Wilco.Api.Tests.Services;

/// <summary>MCP tools wait_task, get_guest_updates and get_guest_audit: shared wait and text responses.</summary>
[TestFixture]
public sealed class McpWaitTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("GuestUpdates_WhenRebootAndSecurityPending_ShouldGiveCountsReasonAndTheGesture", () => { GuestUpdates_WhenRebootAndSecurityPending_ShouldGiveCountsReasonAndTheGesture(); return Task.CompletedTask; }),
            ("GuestAudit_WhenAFailedLine_ShouldShowWhoWhatAndTheFailure", () => { GuestAudit_WhenAFailedLine_ShouldShowWhoWhatAndTheFailure(); return Task.CompletedTask; }),
            ("TaskWait_WhenStillRunning_ShouldEndWithTheWaitedSecondsAndWaitTask", () => { TaskWait_WhenStillRunning_ShouldEndWithTheWaitedSecondsAndWaitTask(); return Task.CompletedTask; }),
            ("GuestUpdates_WhenReadingFailedAndBlocked_ShouldSayItAndNeverClaimUpToDate", () => { GuestUpdates_WhenReadingFailedAndBlocked_ShouldSayItAndNeverClaimUpToDate(); return Task.CompletedTask; }),
            ("UntilDone_WhenTheTaskEndsBeforeTheLimit_ShouldReturnTrueAfterReadingAgain", UntilDone_WhenTheTaskEndsBeforeTheLimit_ShouldReturnTrueAfterReadingAgain),
            ("UntilDone_WhenTheLimitIsZero_ShouldReadOnceWithoutWaiting", UntilDone_WhenTheLimitIsZero_ShouldReadOnceWithoutWaiting),
            ("GuestAudit_WhenLimited_ShouldKeepTheMostRecentFirst", () => { GuestAudit_WhenLimited_ShouldKeepTheMostRecentFirst(); return Task.CompletedTask; }),
            ("UntilDone_WhenTheTaskNeverEnds_ShouldReturnFalseAtTheLimit", UntilDone_WhenTheTaskNeverEnds_ShouldReturnFalseAtTheLimit),
            ("TaskWait_WhenFinished_ShouldBeTheTaskLogAlone", () => { TaskWait_WhenFinished_ShouldBeTheTaskLogAlone(); return Task.CompletedTask; }),
            ("GuestUpdates_WhenNeverRead_ShouldSayNotReadYet", () => { GuestUpdates_WhenNeverRead_ShouldSayNotReadYet(); return Task.CompletedTask; }));

        void GuestUpdates_WhenRebootAndSecurityPending_ShouldGiveCountsReasonAndTheGesture()
        {
            var text = InfraMcpRules.GuestUpdates(new GuestPackagesStateDto
            {
                Pending = 12, PendingSecurity = 3, PendingAt = DateTimeOffset.UtcNow, RebootRequired = true, RebootReason = "linux-image-6.1"
            });
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("12").And.Contain("3"));
                Assert.That(text, Does.Contain("oui (linux-image-6.1)"));
                Assert.That(text, Does.Contain("possible"));
            });
        }

        void GuestAudit_WhenAFailedLine_ShouldShowWhoWhatAndTheFailure()
        {
            var text = InfraMcpRules.GuestAudit(
            [
                new AuditEntryDto { Timestamp = DateTimeOffset.UtcNow, UserEmail = "ana@example.org", Action = "Stop", Success = false, Details = "refusé" },
                new AuditEntryDto { Timestamp = DateTimeOffset.UtcNow, UserEmail = "bob@example.org", Action = "Start", Success = true }
            ], 10);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("ana@example.org").And.Contain("échec ou refus").And.Contain("refusé"));
                Assert.That(text, Does.Contain("bob@example.org").And.Contain("réussi"));
            });
        }

        void TaskWait_WhenStillRunning_ShouldEndWithTheWaitedSecondsAndWaitTask()
        {
            var log = new TaskLogDto { State = TaskState.Running, Lines = ["un"] };
            var text = InfraMcpRules.TaskWait("UPID:pve1:1", log, 10, false, 90);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("UPID:pve1:1"));
                Assert.That(text, Does.Contain("90 s"));
                Assert.That(text, Does.Contain("wait_task"));
            });
        }

        void GuestUpdates_WhenReadingFailedAndBlocked_ShouldSayItAndNeverClaimUpToDate()
        {
            var text = InfraMcpRules.GuestUpdates(new GuestPackagesStateDto { PendingFailed = true, Pending = 0, Blocked = "agent absent" });
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("échec"));
                Assert.That(text, Does.Contain("impossible, agent absent"));
                Assert.That(text, Does.Not.Contain("dont"));
            });
        }

        async Task UntilDone_WhenTheTaskEndsBeforeTheLimit_ShouldReturnTrueAfterReadingAgain()
        {
            var reads = 0;
            var done = await McpWait.UntilDoneAsync(() => Task.FromResult(++reads < 3), TimeProvider.System, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(5), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(done, Is.True);
                Assert.That(reads, Is.EqualTo(3));
            });
        }

        async Task UntilDone_WhenTheLimitIsZero_ShouldReadOnceWithoutWaiting()
        {
            var reads = 0;
            var done = await McpWait.UntilDoneAsync(() => Task.FromResult(++reads > 0), TimeProvider.System, TimeSpan.Zero, TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Multiple(() =>
            {
                Assert.That(done, Is.False);
                Assert.That(reads, Is.EqualTo(1));
            });
        }

        void GuestAudit_WhenLimited_ShouldKeepTheMostRecentFirst()
        {
            var entries = Enumerable.Range(1, 5).Select(i => new AuditEntryDto { Timestamp = DateTimeOffset.UtcNow, UserEmail = $"u{i}@x.example", Action = "Start", Success = true }).ToList();
            var text = InfraMcpRules.GuestAudit(entries, 2);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain("u1@x.example").And.Contain("u2@x.example"));
                Assert.That(text, Does.Not.Contain("u3@x.example"));
            });
        }

        async Task UntilDone_WhenTheTaskNeverEnds_ShouldReturnFalseAtTheLimit()
        {
            var done = await McpWait.UntilDoneAsync(() => Task.FromResult(true), TimeProvider.System, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(10), CancellationToken.None);
            Assert.That(done, Is.False);
        }

        void TaskWait_WhenFinished_ShouldBeTheTaskLogAlone()
        {
            var log = new TaskLogDto { State = TaskState.Ok, ExitStatus = "OK", Lines = ["un", "deux"] };
            Assert.That(InfraMcpRules.TaskWait("UPID:pve1:1", log, 10, true, 90), Is.EqualTo(InfraMcpRules.TaskLog("UPID:pve1:1", log, 10)));
        }

        void GuestUpdates_WhenNeverRead_ShouldSayNotReadYet() =>
            Assert.That(InfraMcpRules.GuestUpdates(new GuestPackagesStateDto()), Does.Contain("pas encore lues"));
    }
}
