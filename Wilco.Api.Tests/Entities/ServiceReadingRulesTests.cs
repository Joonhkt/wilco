using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Reading" view of the VMs (Reports › Services): state, "to do" and install command, based on the last reading.</summary>
[TestFixture]
public sealed class ServiceReadingRulesTests
{
    private static GuestServicesDto Read(string? error = null, GuestType type = GuestType.Qemu) => new() { VmId = 100, Name = "web", Error = error, Type = type };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("InstallCommand_ShouldFollowTheSystem", InstallCommand_ShouldFollowTheSystem),
            ("Matches_ShouldKeepTodoOkAndStoppedRowsApart", Matches_ShouldKeepTodoOkAndStoppedRowsApart),
            ("LastRead_ShouldBeTheNewestReadOrNull", LastRead_ShouldBeTheNewestReadOrNull),
            ("Of_WhenGuestExecIsBlocked_ShouldAskToCopyTheUnblockCommandAndKeepTheAgentAnswering", Of_WhenGuestExecIsBlocked_ShouldAskToCopyTheUnblockCommandAndKeepTheAgentAnswering),
            ("Of_WhenTheVmWasRead_ShouldBeOkWithNothingToDo", Of_WhenTheVmWasRead_ShouldBeOkWithNothingToDo),
            ("Of_WhenTheAgentIsMissing_ShouldAskToInstallIt", Of_WhenTheAgentIsMissing_ShouldAskToInstallIt),
            ("Of_WhenAnotherReasonBlocksTheRead_ShouldSendToTheVmSheet", Of_WhenAnotherReasonBlocksTheRead_ShouldSendToTheVmSheet),
            ("Of_WhenAContainerWasRead_ShouldShowPctInsteadOfAnAgent", Of_WhenAContainerWasRead_ShouldShowPctInsteadOfAnAgent),
            ("IsStaleNoAgent_WhenTheAgentAnswersButTheKeptReadSaysAbsent_ShouldAskForOneNewRead", IsStaleNoAgent_WhenTheAgentAnswersButTheKeptReadSaysAbsent_ShouldAskForOneNewRead));

        void IsStaleNoAgent_WhenTheAgentAnswersButTheKeptReadSaysAbsent_ShouldAskForOneNewRead()
        {
            var absent = Read(Messages.Services_NoAgent);

            Assert.That(ServiceReadingRules.IsStaleNoAgent(absent, running: true, agentAnswers: true, alreadyRetried: false), Is.True);
            Assert.That(ServiceReadingRules.IsStaleNoAgent(absent, running: true, agentAnswers: true, alreadyRetried: true), Is.False);
            Assert.That(ServiceReadingRules.IsStaleNoAgent(absent, running: true, agentAnswers: false, alreadyRetried: false), Is.False);
            Assert.That(ServiceReadingRules.IsStaleNoAgent(absent, running: false, agentAnswers: true, alreadyRetried: false), Is.False);
            Assert.That(ServiceReadingRules.IsStaleNoAgent(Read(Messages.Services_ExecBlocked), running: true, agentAnswers: true, alreadyRetried: false), Is.False);
            Assert.That(ServiceReadingRules.IsStaleNoAgent(null, running: true, agentAnswers: true, alreadyRetried: false), Is.False);
        }

        void InstallCommand_ShouldFollowTheSystem()
        {
            (OsFamily family, string expected)[] table =
            [
                (OsFamily.Debian, "apt-get"),
                (OsFamily.Ubuntu, "apt-get"),
                (OsFamily.Alma, "dnf"),
                (OsFamily.Rocky, "dnf"),
                (OsFamily.Rhel, "dnf"),
                (OsFamily.Alpine, "apk add"),
                (OsFamily.Windows, "msiexec"),
                (OsFamily.Unknown, "command -v apt-get"),
            ];
            var fautes = new List<string>();
            foreach (var (family, expected) in table)
                try { InstallCommand_ShouldFollowTheSystemCas(family, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({family}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Matches_ShouldKeepTodoOkAndStoppedRowsApart()
        {
            var ok = ServiceReadingRules.Of(Read());
            var blocked = ServiceReadingRules.Of(Read(Messages.Services_ExecBlocked));
            var stopped = ServiceReadingRules.OfStopped();

            Assert.Multiple(() =>
            {
                Assert.That(new[] { ok, blocked, stopped }.Select(r => ServiceReadingRules.Matches(r, ReadingFilter.All)), Is.All.True);
                Assert.That(new[] { ok, blocked, stopped }.Select(r => ServiceReadingRules.Matches(r, ReadingFilter.Todo)), Is.EqualTo(new[] { false, true, false }));
                Assert.That(new[] { ok, blocked, stopped }.Select(r => ServiceReadingRules.Matches(r, ReadingFilter.Ok)), Is.EqualTo(new[] { true, false, false }));
                Assert.That(new[] { ok, blocked, stopped }.Select(r => ServiceReadingRules.Matches(r, ReadingFilter.Stopped)), Is.EqualTo(new[] { false, false, true }));
            });
        }

        void LastRead_ShouldBeTheNewestReadOrNull()
        {
            var older = Read() with { ReadAt = new DateTimeOffset(2026, 10, 24, 8, 0, 0, TimeSpan.Zero) };
            var newer = Read() with { ReadAt = new DateTimeOffset(2026, 10, 24, 9, 30, 0, TimeSpan.Zero) };

            Assert.Multiple(() =>
            {
                Assert.That(ServiceReadingRules.LastRead([older, newer]), Is.EqualTo(newer.ReadAt));
                Assert.That(ServiceReadingRules.LastRead([]), Is.Null);
            });
        }

        void Of_WhenGuestExecIsBlocked_ShouldAskToCopyTheUnblockCommandAndKeepTheAgentAnswering()
        {
            var reading = ServiceReadingRules.Of(Read(Messages.Services_ExecBlocked));

            Assert.Multiple(() =>
            {
                Assert.That((reading.State, reading.Agent, reading.Todo), Is.EqualTo((ReadingState.Blocked, ReadingAgent.Responds, ReadingTodo.CopyUnblock)));
                Assert.That(reading.Reason, Does.Not.EndWith("."));
            });
        }

        void Of_WhenTheVmWasRead_ShouldBeOkWithNothingToDo()
        {
            var reading = ServiceReadingRules.Of(Read());

            Assert.That(reading, Is.EqualTo(new GuestReading(ReadingState.Ok, ReadingAgent.Responds, ReadingTodo.None, "")));
        }

        void Of_WhenTheAgentIsMissing_ShouldAskToInstallIt()
        {
            var reading = ServiceReadingRules.Of(Read(Messages.Services_NoAgent));

            Assert.That((reading.State, reading.Agent, reading.Todo), Is.EqualTo((ReadingState.Unreadable, ReadingAgent.Absent, ReadingTodo.InstallAgent)));
        }

        void Of_WhenAnotherReasonBlocksTheRead_ShouldSendToTheVmSheet()
        {
            var reading = ServiceReadingRules.Of(Read("Nœud pve-02 non joint."));

            Assert.That((reading.State, reading.Agent, reading.Todo, reading.Reason), Is.EqualTo((ReadingState.Unreadable, ReadingAgent.Unknown, ReadingTodo.OpenGuest, "Nœud pve-02 non joint")));
        }

        void Of_WhenAContainerWasRead_ShouldShowPctInsteadOfAnAgent()
        {
            Assert.That(ServiceReadingRules.Of(Read(type: GuestType.Lxc)).Agent, Is.EqualTo(ReadingAgent.Container));
        }
    }

    private static void InstallCommand_ShouldFollowTheSystemCas(OsFamily family, string expected)
    {
        Assert.That(ServiceReadingRules.InstallCommand(family), Does.Contain(expected));
    }
}
