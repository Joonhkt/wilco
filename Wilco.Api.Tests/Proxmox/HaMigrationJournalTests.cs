using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Log of a VM migration under HA: the log of the request (hamigrate), then that of the real migration (qmigrate).</summary>
[TestFixture]
public sealed class HaMigrationJournalTests
{
    /// <summary>5 janv. 2026 10 h 00 UTC.</summary>
    private static readonly DateTimeOffset _Requested = DateTimeOffset.FromUnixTimeSeconds(1_767_607_200);

    private static readonly string[] _RequestLog = ["Requesting HA migration for VM 5013 to node pve-node-03", "TASK OK"];

    private static readonly string[] _MigrationLog =
    [
        "2026-01-05 10:00:12 starting migration of VM 5013 to node 'pve-node-03' (198.51.100.13)",
        "2026-01-05 10:00:12 starting VM 5013 on remote node 'pve-node-03'",
        "2026-01-05 10:00:15 start remote tunnel",
        "2026-01-05 10:00:16 migration active, transferred 256.0 MiB of 4.0 GiB VM-state, 256.0 MiB/s",
        "2026-01-05 10:00:30 migration status: completed",
        "2026-01-05 10:00:32 migration finished successfully (duration 00:00:20)",
        "TASK OK"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FindMigration_ShouldPickTheClosestMigrationOfThisVmStartedAfterTheRequest", FindMigration_ShouldPickTheClosestMigrationOfThisVmStartedAfterTheRequest),
            ("FindMigration_WhenAMigrationStartsInTheSameSecond_ShouldTakeIt", FindMigration_WhenAMigrationStartsInTheSameSecond_ShouldTakeIt),
            ("FindMigration_WhenNothingFollows_ShouldGiveNull", FindMigration_WhenNothingFollows_ShouldGiveNull),
            ("FindMigration_WhenTheMigrationIsOutsideTheWindow_ShouldGiveNull", FindMigration_WhenTheMigrationIsOutsideTheWindow_ShouldGiveNull),
            ("FindMigration_WhenAnotherHaRequestFollows_ShouldLeaveItsMigrationToIt", FindMigration_WhenAnotherHaRequestFollows_ShouldLeaveItsMigrationToIt),
            ("FindMigration_WhenTheGuestIsAContainer_ShouldTakeTheVzmigrateTask", FindMigration_WhenTheGuestIsAContainer_ShouldTakeTheVzmigrateTask),
            ("FindMigration_WhenTheRequestIsParsedFromARealUpid_ShouldUseItsStartAndVmId", FindMigration_WhenTheRequestIsParsedFromARealUpid_ShouldUseItsStartAndVmId),
            ("Phase_WhenTheRequestIsNotFromTheHa_ShouldNotApply", Phase_WhenTheRequestIsNotFromTheHa_ShouldNotApply),
            ("Phase_WhenTheRequestFailed_ShouldNotApply", Phase_WhenTheRequestFailed_ShouldNotApply),
            ("Phase_WhenTheMigrationIsNotThereYet_ShouldWait", Phase_WhenTheMigrationIsNotThereYet_ShouldWait),
            ("Phase_WhenNothingAppearsAfterTheDelay_ShouldSayItDidNotStart", Phase_WhenNothingAppearsAfterTheDelay_ShouldSayItDidNotStart),
            ("Phase_WhenTheMigrationIsFound_ShouldFollowIt", Phase_WhenTheMigrationIsFound_ShouldFollowIt),
            ("Compose_WhenFollowed_ShouldChainBothLogsWithASeparator", Compose_WhenFollowed_ShouldChainBothLogsWithASeparator),
            ("Compose_WhenWaiting_ShouldSayWaitingForTheHaManager", Compose_WhenWaiting_ShouldSayWaitingForTheHaManager),
            ("Compose_WhenNotStarted_ShouldSayItWithTheDelay", Compose_WhenNotStarted_ShouldSayItWithTheDelay),
            ("State_ShouldFollowTheRealMigrationOnceFound", State_ShouldFollowTheRealMigrationOnceFound),
            ("RealMigrationLog_ShouldGiveTheStageAndPercentOfTheRealMigration", RealMigrationLog_ShouldGiveTheStageAndPercentOfTheRealMigration));

        void FindMigration_ShouldPickTheClosestMigrationOfThisVmStartedAfterTheRequest()
        {
            var found = HaMigrationJournal.FindMigration(Request("hamigrate", 5013), Tasks(
                Item("qmigrate", 5013, -3600, "old"), Item("qmigrate", 5014, 8, "other-vm"), Item("hamigrate", 5013, 0, "request"),
                Item("qmigrate", 5013, 60, "later"), Item("qmigrate", 5013, 11, "closest"), Item("qmstart", 5013, 5, "start")), TimeSpan.FromHours(1));

            Assert.That(found?.Upid, Is.EqualTo(UpidOf("qmigrate", 5013, 11)));
        }

        void FindMigration_WhenAMigrationStartsInTheSameSecond_ShouldTakeIt() =>
            Assert.That(HaMigrationJournal.FindMigration(Request("hamigrate", 101), Tasks(Item("qmigrate", 101, 0, "same")), TimeSpan.FromHours(1))?.Upid,
                Is.EqualTo(UpidOf("qmigrate", 101, 0)));

        void FindMigration_WhenNothingFollows_ShouldGiveNull() =>
            Assert.That(HaMigrationJournal.FindMigration(Request("hamigrate", 101), Tasks(Item("hamigrate", 101, 0, "request"), Item("qmigrate", 101, -30, "before")),
                TimeSpan.FromHours(1)), Is.Null);

        void FindMigration_WhenTheMigrationIsOutsideTheWindow_ShouldGiveNull() =>
            Assert.That(HaMigrationJournal.FindMigration(Request("hamigrate", 101), Tasks(Item("qmigrate", 101, 7200, "manual-later")), TimeSpan.FromHours(1)), Is.Null);

        void FindMigration_WhenAnotherHaRequestFollows_ShouldLeaveItsMigrationToIt() =>
            Assert.That(HaMigrationJournal.FindMigration(Request("hamigrate", 101),
                Tasks(Item("hamigrate", 101, 300, "second-request"), Item("qmigrate", 101, 312, "second-migration")), TimeSpan.FromHours(1)), Is.Null);

        void FindMigration_WhenTheGuestIsAContainer_ShouldTakeTheVzmigrateTask() =>
            Assert.That(HaMigrationJournal.FindMigration(Request("hamigrate", 4001), Tasks(Item("vzmigrate", 4001, 9, "ct")), TimeSpan.FromHours(1))?.Type, Is.EqualTo("vzmigrate"));

        void FindMigration_WhenTheRequestIsParsedFromARealUpid_ShouldUseItsStartAndVmId()
        {
            Assert.That(Upid.TryParse(UpidOf("hamigrate", 5013, 0), out var parsed), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(parsed!.Type, Is.EqualTo("hamigrate"));
                Assert.That(parsed.Id, Is.EqualTo("5013"));
                Assert.That(parsed.Node, Is.EqualTo("pve-node-02"));
                Assert.That(parsed.StartTime, Is.EqualTo(_Requested));
            });
        }

        void Phase_WhenTheRequestIsNotFromTheHa_ShouldNotApply() =>
            Assert.That(HaMigrationJournal.Phase(Request("qmigrate", 101), TaskState.Ok, null, _Requested.AddMinutes(10), TimeSpan.FromMinutes(2)), Is.EqualTo(HaJournalPhase.NotApplicable));

        void Phase_WhenTheRequestFailed_ShouldNotApply() =>
            Assert.That(HaMigrationJournal.Phase(Request("hamigrate", 101), TaskState.Error, null, _Requested.AddMinutes(10), TimeSpan.FromMinutes(2)), Is.EqualTo(HaJournalPhase.NotApplicable));

        void Phase_WhenTheMigrationIsNotThereYet_ShouldWait() =>
            Assert.That(HaMigrationJournal.Phase(Request("hamigrate", 101), TaskState.Ok, null, _Requested.AddSeconds(30), TimeSpan.FromMinutes(2)), Is.EqualTo(HaJournalPhase.Waiting));

        void Phase_WhenNothingAppearsAfterTheDelay_ShouldSayItDidNotStart() =>
            Assert.That(HaMigrationJournal.Phase(Request("harelocate", 101), TaskState.Ok, null, _Requested.AddMinutes(2), TimeSpan.FromMinutes(2)), Is.EqualTo(HaJournalPhase.NotStarted));

        void Phase_WhenTheMigrationIsFound_ShouldFollowIt() =>
            Assert.That(HaMigrationJournal.Phase(Request("hamigrate", 101), TaskState.Ok, Item("qmigrate", 101, 11, "found"), _Requested.AddHours(1), TimeSpan.FromMinutes(2)),
                Is.EqualTo(HaJournalPhase.Followed));

        void Compose_WhenFollowed_ShouldChainBothLogsWithASeparator()
        {
            var lines = HaMigrationJournal.Compose(_RequestLog, HaJournalPhase.Followed, _MigrationLog, TimeSpan.FromMinutes(2));

            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Count.EqualTo(_RequestLog.Length + 1 + _MigrationLog.Length));
                Assert.That(lines.Take(2), Is.EqualTo(_RequestLog));
                Assert.That(lines[2], Is.EqualTo(Messages.Task_HaJournal_Separator));
                Assert.That(lines.Skip(3), Is.EqualTo(_MigrationLog));
            });
        }

        void Compose_WhenWaiting_ShouldSayWaitingForTheHaManager() =>
            Assert.That(HaMigrationJournal.Compose(_RequestLog, HaJournalPhase.Waiting, null, TimeSpan.FromMinutes(2)),
                Is.EqualTo(_RequestLog.Append(Messages.Task_HaJournal_Waiting).ToArray()));

        void Compose_WhenNotStarted_ShouldSayItWithTheDelay()
        {
            var lines = HaMigrationJournal.Compose(_RequestLog, HaJournalPhase.NotStarted, null, TimeSpan.FromMinutes(2));

            Assert.That(lines[^1], Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Task_HaJournal_NotStarted, 2)));
        }

        void State_ShouldFollowTheRealMigrationOnceFound() =>
            Assert.Multiple(() =>
            {
                Assert.That(HaMigrationJournal.State(HaJournalPhase.Waiting, TaskState.Ok, null), Is.EqualTo(TaskState.Running));
                Assert.That(HaMigrationJournal.State(HaJournalPhase.NotStarted, TaskState.Ok, null), Is.EqualTo(TaskState.Ok));
                Assert.That(HaMigrationJournal.State(HaJournalPhase.Followed, TaskState.Ok, TaskState.Running), Is.EqualTo(TaskState.Running));
                Assert.That(HaMigrationJournal.State(HaJournalPhase.Followed, TaskState.Ok, TaskState.Error), Is.EqualTo(TaskState.Error));
            });

        void RealMigrationLog_ShouldGiveTheStageAndPercentOfTheRealMigration()
        {
            // The chained log reads like that of the real migration: neither the step nor the percentage is lost behind the request.
            var chained = HaMigrationJournal.Compose(_RequestLog, HaJournalPhase.Followed, _MigrationLog[..4], TimeSpan.FromMinutes(2));

            Assert.Multiple(() =>
            {
                Assert.That(MigrationStages.Read(_RequestLog), Is.Null, "la demande seule n'a pas d'étape");
                Assert.That(MigrationStages.Read(chained), Is.Not.Null);
                Assert.That(TaskProgressParser.Parse(chained, TimeSpan.FromSeconds(20)).Fraction, Is.Not.Null);
            });
        }
    }

    private static Upid Request(string type, int vmId) => Upid.TryParse(UpidOf(type, vmId, 0), out var upid) ? upid : throw new InvalidOperationException();

    private static IEnumerable<PveTaskListItem> Tasks(params PveTaskListItem[] items) => items;

    private static PveTaskListItem Item(string type, int vmId, int offsetSeconds, string tag) =>
        new() { Upid = UpidOf(type, vmId, offsetSeconds), Type = type, Id = vmId.ToString(CultureInfo.InvariantCulture), Node = "pve-node-02", StartTime = _Requested.ToUnixTimeSeconds() + offsetSeconds, Status = tag };

    /// <summary>Real UPID: UPID:node:pid:pstart:start:type:id:user: (values in hexadecimal).</summary>
    private static string UpidOf(string type, int vmId, int offsetSeconds) =>
        $"UPID:pve-node-02:{0x1A2B3C + offsetSeconds:X8}:{0x0F0A1B2C:X8}:{_Requested.ToUnixTimeSeconds() + offsetSeconds:X8}:{type}:{vmId}:manager@pve!wilco:";
}
