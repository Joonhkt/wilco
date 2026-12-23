using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class GuestMoveRulesTests
{
    private static GuestSummary Guest(string node, string? haState = null, string? lockName = null) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = 105, Name = "web-01", Node = node, Status = "running", HaState = haState, Lock = lockName
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Responds_ShouldNeedAVmSeenRunningByProxmoxAndQemu", Responds_ShouldNeedAVmSeenRunningByProxmoxAndQemu),
            ("""Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait ("migrate", null)""", () => Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait("migrate", null)),
            ("""Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait ("relocate", null)""", () => Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait("relocate", null)),
            ("""Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait ("started", "migrate")""", () => Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait("started", "migrate")),
            ("Decide_WhenEvacuatingAGuestAlreadyGone_ShouldNotMigrateItTwice", Decide_WhenEvacuatingAGuestAlreadyGone_ShouldNotMigrateItTwice),
            ("Decide_WhenEvacuatingAGuestStillOnTheNode_ShouldMigrateIt", Decide_WhenEvacuatingAGuestStillOnTheNode_ShouldMigrateIt),
            ("Decide_WhenReturningAGuestHaAlreadyBroughtBack_ShouldNotMigrateItTwice", Decide_WhenReturningAGuestHaAlreadyBroughtBack_ShouldNotMigrateItTwice),
            ("Decide_WhenReturningAGuestStillAway_ShouldMigrateIt", Decide_WhenReturningAGuestStillAway_ShouldMigrateIt),
            ("RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved (TaskState.Error, false)", () => RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved(TaskState.Error, false)),
            ("RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved (TaskState.Ok, true)", () => RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved(TaskState.Ok, true)),
            ("RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved (TaskState.Warning, true)", () => RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved(TaskState.Warning, true)),
            ("RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved (null, true)", () => RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved(null, true)),
            ("""Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide ("pve2", "pve1", true, true)""", () => Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide("pve2", "pve1", true, true)),
            ("""Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide ("pve1", "pve1", true, false)""", () => Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide("pve1", "pve1", true, false)),
            ("""Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide ("pve1", "pve1", false, true)""", () => Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide("pve1", "pve1", false, true)),
            ("""Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide ("pve2", "pve1", false, false)""", () => Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide("pve2", "pve1", false, false)));

        void Responds_ShouldNeedAVmSeenRunningByProxmoxAndQemu()
        {
            var fautes = new List<string>();
            foreach (var (status, qmpStatus, expected) in Responds_ShouldNeedAVmSeenRunningByProxmoxAndQemuCases)
            {
                try { Check(status, qmpStatus, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({status}, {qmpStatus}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? status, string? qmpStatus, bool expected)
            {
                Assert.That(GuestMoveRules.Responds(status, qmpStatus), Is.EqualTo(expected));
            }
        }

        void Decide_WhenHaOrAMigrationIsMovingTheGuest_ShouldWait(string haState, string? lockName)
        {
            Assert.That(GuestMoveRules.Decide(Guest("pve-node-03", haState, lockName), "pve-node-03", evacuate: true), Is.EqualTo(GuestMoveDecision.Wait));
        }

        void Decide_WhenEvacuatingAGuestAlreadyGone_ShouldNotMigrateItTwice()
        {
            Assert.That(GuestMoveRules.Decide(Guest("pve-node-01", "started"), "pve-node-03", evacuate: true), Is.EqualTo(GuestMoveDecision.AlreadyDone));
        }

        void Decide_WhenEvacuatingAGuestStillOnTheNode_ShouldMigrateIt()
        {
            Assert.That(GuestMoveRules.Decide(Guest("pve-node-03"), "pve-node-03", evacuate: true), Is.EqualTo(GuestMoveDecision.Move));
        }

        void Decide_WhenReturningAGuestHaAlreadyBroughtBack_ShouldNotMigrateItTwice()
        {
            Assert.That(GuestMoveRules.Decide(Guest("pve-node-03", "started"), "pve-node-03", evacuate: false), Is.EqualTo(GuestMoveDecision.AlreadyDone));
        }

        void Decide_WhenReturningAGuestStillAway_ShouldMigrateIt()
        {
            Assert.That(GuestMoveRules.Decide(Guest("pve-node-01"), "pve-node-03", evacuate: false), Is.EqualTo(GuestMoveDecision.Move));
        }

        void RetryMoved_WhenTheReturnedTaskEnds_ShouldCountOnlyANonFailedTaskAsMoved(TaskState? state, bool moved)
        {
            Assert.That(GuestMoveRules.RetryMoved(state), Is.EqualTo(moved));
        }

        void Arrived_WhenAPassedMigrationSettles_ShouldSayIfTheVmReachedItsSide(string where, string node, bool evacuate, bool expected) =>
            Assert.That(GuestMoveRules.Arrived(where, node, evacuate), Is.EqualTo(expected));
    }

    private static readonly (string? status, string? qmpStatus, bool expected)[] Responds_ShouldNeedAVmSeenRunningByProxmoxAndQemuCases =
    [
        ("running", "running", true),
        ("running", null, true),
        ("running", "paused", false),
        ("running", "io-error", false),
        ("stopped", "stopped", false),
        (null, null, false),
    ];
}
