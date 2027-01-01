using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Follow-up of a VM migration under HA: "hamigrate" is only a request, the real migration follows (or not).</summary>
[TestFixture]
public sealed class HaMigrationRulesTests
{
    private static readonly DateTimeOffset _Requested = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("FailureReason_WhenTheLogHasAnErrorLine_ShouldGiveTheProxmoxReason", FailureReason_WhenTheLogHasAnErrorLine_ShouldGiveTheProxmoxReason),
            ("Decide_WhenLimitsAreShorter_ShouldFollowTheSettings", Decide_WhenLimitsAreShorter_ShouldFollowTheSettings),
            ("FindMigrationTask_ShouldPickTheFirstMigrationOfThisVmAfterTheRequest", FindMigrationTask_ShouldPickTheFirstMigrationOfThisVmAfterTheRequest),
            ("Decide_WhenMigrationTaskFailed_ShouldFailWithItsExitStatus", Decide_WhenMigrationTaskFailed_ShouldFailWithItsExitStatus),
            ("Decide_WhenStillMovingAfterTheTimeout_ShouldGiveUp", Decide_WhenStillMovingAfterTheTimeout_ShouldGiveUp),
            ("""Decide_WhenHaPutsTheVmInError_ShouldFail ("error")""", () => Decide_WhenHaPutsTheVmInError_ShouldFail("error")),
            ("""Decide_WhenHaPutsTheVmInError_ShouldFail ("fence")""", () => Decide_WhenHaPutsTheVmInError_ShouldFail("fence")),
            ("Decide_WhenNoMigrationStartsWithinGrace_ShouldReportTheRefusal", Decide_WhenNoMigrationStartsWithinGrace_ShouldReportTheRefusal),
            ("""TaskTypes_ShouldTellTheRequestFromTheRealMigration ("hamigrate", true, false)""", () => TaskTypes_ShouldTellTheRequestFromTheRealMigration("hamigrate", true, false)),
            ("""TaskTypes_ShouldTellTheRequestFromTheRealMigration ("harelocate", true, false)""", () => TaskTypes_ShouldTellTheRequestFromTheRealMigration("harelocate", true, false)),
            ("""TaskTypes_ShouldTellTheRequestFromTheRealMigration ("qmigrate", false, true)""", () => TaskTypes_ShouldTellTheRequestFromTheRealMigration("qmigrate", false, true)),
            ("""TaskTypes_ShouldTellTheRequestFromTheRealMigration ("vzmigrate", false, true)""", () => TaskTypes_ShouldTellTheRequestFromTheRealMigration("vzmigrate", false, true)),
            ("""TaskTypes_ShouldTellTheRequestFromTheRealMigration ("qmstart", false, false)""", () => TaskTypes_ShouldTellTheRequestFromTheRealMigration("qmstart", false, false)),
            ("Decide_WhenTheHaPutTheGuestOnAnotherNodeAndTheTaskWasNotFound_ShouldEndTakenBack", Decide_WhenTheHaPutTheGuestOnAnotherNodeAndTheTaskWasNotFound_ShouldEndTakenBack),
            ("Decide_WhenMigrationDoneButInventoryNotRefreshedYet_ShouldWait", Decide_WhenMigrationDoneButInventoryNotRefreshedYet_ShouldWait),
            ("Decide_WhenTheMigrationTaskEndedOkOnAnotherNode_ShouldEndTakenBack", Decide_WhenTheMigrationTaskEndedOkOnAnotherNode_ShouldEndTakenBack),
            ("Decide_WhenTheHaSendsTheVmBackToItsSourceAfterASuccessfulMigration_ShouldEndTakenBackAtOnce", Decide_WhenTheHaSendsTheVmBackToItsSourceAfterASuccessfulMigration_ShouldEndTakenBackAtOnce),
            ("Decide_WhenTheHaIsStillSendingTheVmBack_ShouldWait", Decide_WhenTheHaIsStillSendingTheVmBack_ShouldWait),
            ("Decide_WhenBackOnSourceButTheHaStillSeesItOnTheTarget_ShouldWait", Decide_WhenBackOnSourceButTheHaStillSeesItOnTheTarget_ShouldWait),
            ("TakenBackMessage_WhenARuleSendsTheVmAwayFromTheTarget_ShouldNameTheRule", TakenBackMessage_WhenARuleSendsTheVmAwayFromTheTarget_ShouldNameTheRule),
            ("TakenBackMessage_WhenNoRuleExplainsTheMove_ShouldOnlyGiveTheNodes", TakenBackMessage_WhenNoRuleExplainsTheMove_ShouldOnlyGiveTheNodes),
            ("Decide_WhenTheHaStillMovesTheGuestToTheTarget_ShouldWait", Decide_WhenTheHaStillMovesTheGuestToTheTarget_ShouldWait),
            ("Decide_WhenNothingHappenedYet_ShouldWait", Decide_WhenNothingHappenedYet_ShouldWait),
            ("Decide_WhenMigrationRunning_ShouldWait", Decide_WhenMigrationRunning_ShouldWait),
            ("Decide_WhenGuestRunsOnTarget_ShouldSucceed", Decide_WhenGuestRunsOnTarget_ShouldSucceed),
            ("Decide_WhenMigrationStartedThenVmIsBackOnSource_ShouldFail", Decide_WhenMigrationStartedThenVmIsBackOnSource_ShouldFail));

        void FailureReason_WhenTheLogHasAnErrorLine_ShouldGiveTheProxmoxReason()
        {
            string[] log =
            [
                "2026-01-05 10:00:02 starting migration of VM 5012 to node 'pve-node-01'",
                "2026-01-05 10:00:03 ERROR: storage migration for 'zfs_local:vm-5012-disk-0' to storage 'nas-iso' failed - cannot migrate from storage type 'zfspool' to 'nfs'",
                "2026-01-05 10:00:03 ERROR: migration aborted (duration 00:00:01): storage migration for 'zfs_local:vm-5012-disk-0' to storage 'nas-iso' failed - cannot migrate from storage type 'zfspool' to 'nfs'",
                "TASK ERROR: migration aborted"
            ];

            Assert.Multiple(() =>
            {
                Assert.That(HaMigrationRules.FailureReason(log, "migration aborted"), Does.EndWith("cannot migrate from storage type 'zfspool' to 'nfs'")
                    .And.StartWith("storage migration"));
                Assert.That(HaMigrationRules.FailureReason(["starting migration"], "migration problems"), Is.EqualTo("migration problems"));
                Assert.That(HaMigrationRules.FailureReason([
                    "2026-01-05 10:00:02 can't migrate local disk 'local-lvm:vm-5012-disk-0': online storage migration not possible if non-replicated snapshot exists",
                    "2026-01-05 10:00:02 ERROR: migration aborted (duration 00:00:00): Problem found while scanning volumes - can't migrate VM - check log",
                    "TASK ERROR: migration aborted"
                ], "migration aborted"), Is.EqualTo("can't migrate local disk 'local-lvm:vm-5012-disk-0': online storage migration not possible if non-replicated snapshot exists"));
            });
        }

        void Decide_WhenLimitsAreShorter_ShouldFollowTheSettings()
        {
            var limits = new HaMigrationLimits(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1));

            var refused = Decide(TimeSpan.FromSeconds(61), seen: false, task: null, ha: "started", haNode: "pve1", guestNode: "pve1", limits: limits);
            var timedOut = Decide(TimeSpan.FromMinutes(11), seen: true, task: null, ha: "migrate", haNode: "pve1", guestNode: "pve1", limits: limits);

            Assert.Multiple(() =>
            {
                Assert.That(refused.Outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(refused.Message, Does.Contain("1 min"));
                Assert.That(timedOut.Outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(timedOut.Message, Does.Contain("10 min"));
            });
        }

        void FindMigrationTask_ShouldPickTheFirstMigrationOfThisVmAfterTheRequest()
        {
            PveTaskListItem Task(string upid, string type, string id, long offset) =>
                new() { Upid = upid, Type = type, Id = id, StartTime = _Requested.ToUnixTimeSeconds() + offset };

            var found = HaMigrationRules.FindMigrationTask(
            [
                Task("old", "qmigrate", "101", -600), Task("other-vm", "qmigrate", "102", 5), Task("request", "hamigrate", "101", 0),
                Task("second", "qmigrate", "101", 40), Task("first", "qmigrate", "101", 12)
            ], 101, _Requested);

            Assert.That(found?.Upid, Is.EqualTo("first"));
        }

        void Decide_WhenMigrationTaskFailed_ShouldFailWithItsExitStatus()
        {
            var (outcome, message) = Decide(TimeSpan.FromSeconds(30), seen: true, task: TaskState.Error, ha: "started", haNode: "pve1", guestNode: "pve1",
                exit: "can't migrate VM which uses local devices: hostpci0");

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(message, Does.Contain("hostpci0"));
            });
        }

        void Decide_WhenStillMovingAfterTheTimeout_ShouldGiveUp()
        {
            var (outcome, message) = Decide(_Limits.Timeout + TimeSpan.FromSeconds(1), seen: true, task: null, ha: "migrate", haNode: "pve1",
                guestNode: "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(message, Does.Contain("60 min"));
            });
        }

        void Decide_WhenHaPutsTheVmInError_ShouldFail(string state)
        {
            var (outcome, message) = Decide(TimeSpan.FromSeconds(30), seen: true, task: null, ha: state, haNode: "pve1", guestNode: "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(message, Does.Contain(state));
            });
        }

        void Decide_WhenNoMigrationStartsWithinGrace_ShouldReportTheRefusal()
        {
            var (outcome, message) = Decide(_Limits.Grace + TimeSpan.FromSeconds(1), seen: false, task: null, ha: "started", haNode: "pve1", guestNode: "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.Failed));
                Assert.That(message, Does.Contain("n'a pas lancé la migration vers pve2"));
            });
        }

        void TaskTypes_ShouldTellTheRequestFromTheRealMigration(string type, bool request, bool migration)
        {
            Assert.Multiple(() =>
            {
                Assert.That(GuestSheetRules.IsHaRequest(type), Is.EqualTo(request));
                Assert.That(HaMigrationRules.IsMigrationTask(type), Is.EqualTo(migration));
            });
        }

        void Decide_WhenTheHaPutTheGuestOnAnotherNodeAndTheTaskWasNotFound_ShouldEndTakenBack()
        {
            // Migration finished, VM placed by HA somewhere other than the target, step never finished.
            var (outcome, _) = Decide(TimeSpan.FromMinutes(6), seen: true, task: null, ha: "started", haNode: "pve3", guestNode: "pve3");

            Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.TakenBack));
        }

        void Decide_WhenMigrationDoneButInventoryNotRefreshedYet_ShouldWait() =>
            // Task finished, HA sees the VM on the target, the cached inventory still believes it is on the source: we wait for it to be read again.
            Assert.That(Decide(TimeSpan.FromSeconds(50), seen: true, task: TaskState.Ok, ha: "started", haNode: "pve2", guestNode: "pve1").Outcome,
                Is.EqualTo(HaMigrationOutcome.Waiting));

        void Decide_WhenTheMigrationTaskEndedOkOnAnotherNode_ShouldEndTakenBack()
        {
            var (outcome, _) = Decide(TimeSpan.FromMinutes(2), seen: true, task: TaskState.Ok, ha: "started", haNode: "pve3", guestNode: "pve3");

            Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.TakenBack));
        }

        void Decide_WhenTheHaSendsTheVmBackToItsSourceAfterASuccessfulMigration_ShouldEndTakenBackAtOnce()
        {
            // Successful migration, then HA (non-strict rule, return to the preferred node) gives the VM back to pve1: finished right away, not after 1 h.
            var (outcome, message) = Decide(TimeSpan.FromSeconds(40), seen: true, task: TaskState.Ok, ha: "started", haNode: "pve1", guestNode: "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.TakenBack));
                Assert.That(message, Is.Null, "le message (avec la règle) est fait par TakenBackMessage");
            });
        }

        void Decide_WhenTheHaIsStillSendingTheVmBack_ShouldWait() =>
            // Second migration (that of HA) under way: nothing is placed yet.
            Assert.That(Decide(TimeSpan.FromSeconds(30), seen: true, task: TaskState.Ok, ha: "migrate", haNode: "pve2", guestNode: "pve2").Outcome,
                Is.EqualTo(HaMigrationOutcome.Waiting));

        void Decide_WhenBackOnSourceButTheHaStillSeesItOnTheTarget_ShouldWait() =>
            // The inventory and HA must both see the VM on the source before concluding.
            Assert.That(Decide(TimeSpan.FromSeconds(30), seen: true, task: TaskState.Ok, ha: "started", haNode: "pve2", guestNode: "pve1").Outcome,
                Is.EqualTo(HaMigrationOutcome.Waiting));

        void TakenBackMessage_WhenARuleSendsTheVmAwayFromTheTarget_ShouldNameTheRule()
        {
            var rule = new HaAffinity("règle HA « prefere-pve1 »", new Dictionary<string, int> { ["pve1"] = 2, ["pve2"] = 1 }, false, true);

            Assert.That(HaMigrationRules.TakenBackMessage("pve2", "pve1", rule),
                Is.EqualTo("Migration vers pve2 faite, puis la HA a renvoyé la VM sur pve1 (règle HA « prefere-pve1 »)."));
        }

        void TakenBackMessage_WhenNoRuleExplainsTheMove_ShouldOnlyGiveTheNodes()
        {
            // Rule without automatic failback: it does not send the VM back, it is not named; nor without a rule.
            var noFailback = new HaAffinity("règle HA « x »", new Dictionary<string, int> { ["pve1"] = 2, ["pve2"] = 1 }, false, false);

            Assert.Multiple(() =>
            {
                Assert.That(HaMigrationRules.TakenBackMessage("pve2", "pve3", noFailback), Is.EqualTo("Migration vers pve2 faite, puis la HA a déplacé la VM sur pve3."));
                Assert.That(HaMigrationRules.TakenBackMessage("pve2", "pve3", null), Is.EqualTo("Migration vers pve2 faite, puis la HA a déplacé la VM sur pve3."));
            });
        }

        void Decide_WhenTheHaStillMovesTheGuestToTheTarget_ShouldWait()
        {
            var (outcome, _) = Decide(TimeSpan.FromMinutes(1), seen: true, task: null, ha: "migrate", haNode: "pve2", guestNode: "pve1");

            Assert.That(outcome, Is.EqualTo(HaMigrationOutcome.Waiting));
        }

        void Decide_WhenNothingHappenedYet_ShouldWait() =>
            Assert.That(Decide(TimeSpan.FromSeconds(5), seen: false, task: null, ha: "started", haNode: "pve1", guestNode: "pve1").Outcome,
                Is.EqualTo(HaMigrationOutcome.Waiting));

        void Decide_WhenMigrationRunning_ShouldWait() =>
            Assert.That(Decide(TimeSpan.FromMinutes(20), seen: true, task: TaskState.Running, ha: "migrate", haNode: "pve1", guestNode: "pve1").Outcome,
                Is.EqualTo(HaMigrationOutcome.Waiting));

        void Decide_WhenGuestRunsOnTarget_ShouldSucceed() =>
            Assert.That(Decide(TimeSpan.FromSeconds(40), seen: true, task: TaskState.Ok, ha: "started", haNode: "pve2", guestNode: "pve2").Outcome,
                Is.EqualTo(HaMigrationOutcome.Succeeded));

        void Decide_WhenMigrationStartedThenVmIsBackOnSource_ShouldFail() =>
            Assert.That(Decide(TimeSpan.FromSeconds(50), seen: true, task: null, ha: "started", haNode: "pve1", guestNode: "pve1").Outcome,
                Is.EqualTo(HaMigrationOutcome.Failed));
    }

    /// <summary>Defaults of the "HA migration" settings (taches.ha.duree-max, taches.ha.refus).</summary>
    private static readonly HaMigrationLimits _Limits = new(TimeSpan.FromHours(1), TimeSpan.FromMinutes(3));

    private static (HaMigrationOutcome Outcome, string? Message) Decide(TimeSpan elapsed, bool seen, TaskState? task, string? ha, string? haNode,
        string? guestNode, string? exit = null, HaMigrationLimits? limits = null) =>
        HaMigrationRules.Decide(new HaMigrationObservation("pve1", "pve2", elapsed, seen, task, exit, ha, haNode, guestNode), limits ?? _Limits);
}
