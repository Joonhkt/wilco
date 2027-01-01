using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Simulate" the whole-cluster maintenance: one line per server and the verdict.</summary>
[TestFixture]
public sealed class ClusterMaintenanceSimulationRulesTests
{
    private static ClusterUpdateNodeDto Node(string name, int packages = 2, bool online = true) => new() { Node = name, Online = online, Packages = packages };

    private static MaintenancePreviewDto Preview(string node, string? blocked = null, params MaintenanceCheckDto[] checks) =>
        new() { Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = node, Blocked = blocked, Checks = checks };

    private static MaintenanceGuestDto StuckGuest() =>
        new() { VmId = 101, Name = "db1", Status = "running", Blocker = MaintenanceBlocker.LocalDevice, BlockerDetail = "hostpci0" };

    private static MaintenanceCheckDto Check(string code, MaintenanceCheckStatus status, string message) =>
        new() { Code = code, Label = code, Status = status, Message = message };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Assemble_WhenAServerBlocks_ShouldNameTheFirstBlockedServer", Assemble_WhenAServerBlocks_ShouldNameTheFirstBlockedServer),
            ("Assemble_WhenNothingBlocks_ShouldSayItPasses", Assemble_WhenNothingBlocks_ShouldSayItPasses),
            ("Assemble_WhenAServerAsksAQuestion_ShouldSayItPassesWithTheQuestion", Assemble_WhenAServerAsksAQuestion_ShouldSayItPassesWithTheQuestion),
            ("Server_WhenAllIsWell_ShouldCountTheVmsToMove", Server_WhenAllIsWell_ShouldCountTheVmsToMove),
            ("Server_WhenUpToDateForAnUpdate_ShouldBePassed", Server_WhenUpToDateForAnUpdate_ShouldBePassed),
            ("Server_WhenItsMaintenanceIsBlocked_ShouldGiveTheReason", Server_WhenItsMaintenanceIsBlocked_ShouldGiveTheReason),
            ("Server_WhenOnlyStuckGuestsBlock_ShouldWarnTheQuestionIsAsked", Server_WhenOnlyStuckGuestsBlock_ShouldWarnTheQuestionIsAsked),
            ("Server_WhenItsPlanStepIsImpossible_ShouldBlock", Server_WhenItsPlanStepIsImpossible_ShouldBlock),
            ("Server_WhenOffline_ShouldBlock", Server_WhenOffline_ShouldBlock),
            ("Server_WhenUnreadable_ShouldBlock", Server_WhenUnreadable_ShouldBlock),
            ("Server_WhenUpToDateForAMoveOnly_ShouldNotBePassed", Server_WhenUpToDateForAMoveOnly_ShouldNotBePassed),
            ("Datacenter_WhenNotArmed_ShouldOnlyInform", Datacenter_WhenNotArmed_ShouldOnlyInform),
            ("Datacenter_WhenQuorumBlocks_ShouldBlock", Datacenter_WhenQuorumBlocks_ShouldBlock),
            ("Datacenter_WhenChecksWereReadAndAllPass_ShouldNameTheGuards", Datacenter_WhenChecksWereReadAndAllPass_ShouldNameTheGuards),
            ("Node_WhenAVmCannotMove_ShouldGiveAKoLineWithTheReason", Node_WhenAVmCannotMove_ShouldGiveAKoLineWithTheReason),
            ("Node_WhenAllIsWell_ShouldPassWithEveryCheck", Node_WhenAllIsWell_ShouldPassWithEveryCheck),
            ("Node_WhenTheLaunchWouldRefuse_ShouldBlockWithTheSameReason", Node_WhenTheLaunchWouldRefuse_ShouldBlockWithTheSameReason),
            ("Node_WhenAnotherMaintenanceRuns_ShouldBlock", Node_WhenAnotherMaintenanceRuns_ShouldBlock),
            ("Node_WhenStuckVmsAreShutDown_ShouldOnlyWarn", Node_WhenStuckVmsAreShutDown_ShouldOnlyWarn));

        void Assemble_WhenAServerBlocks_ShouldNameTheFirstBlockedServer()
        {
            var result = ClusterSimulationRules.Assemble([ClusterSimulationRules.Datacenter(armed: true, null, []),
                ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve1"), Preview("pve1"), null),
                ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve2"), Preview("pve2", "Verrou sur 101"), null),
                ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve3", online: false), null, null)]);
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.False);
                Assert.That(result.Summary, Does.Contain("pve2").And.Contain("Verrou sur 101"));
                Assert.That(result.Lines, Has.Count.EqualTo(4));
            });
        }

        void Assemble_WhenNothingBlocks_ShouldSayItPasses()
        {
            var result = ClusterSimulationRules.Assemble([ClusterSimulationRules.Datacenter(armed: false, null, []),
                ClusterSimulationRules.Server(ClusterMaintenanceAction.MoveOnly, Node("pve1"), Preview("pve1"), null)]);
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.True);
                Assert.That(result.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(result.Summary, Is.EqualTo(Messages.ClusterSimulation_Pass));
            });
        }

        void Assemble_WhenAServerAsksAQuestion_ShouldSayItPassesWithTheQuestion()
        {
            var stuck = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Blocking, "2 VM ne peuvent pas partir");
            var asking = ClusterSimulationRules.Server(ClusterMaintenanceAction.Reboot, Node("pve2"), Preview("pve2", stuck.Message, stuck), null);
            var result = ClusterSimulationRules.Assemble([ClusterSimulationRules.Datacenter(armed: true, null, []), asking]);
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.True);
                Assert.That(result.Summary, Is.EqualTo(Messages.ClusterSimulation_PassAsks_One));
            });
        }

        void Server_WhenAllIsWell_ShouldCountTheVmsToMove()
        {
            var step = new ClusterPlanStepDto { Number = 1, Node = "pve1", Verdict = ClusterPlanVerdict.Feasible, Leaving = 3 };
            var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.MoveOnly, Node("pve1"), Preview("pve1"), step);
            Assert.Multiple(() =>
            {
                Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(line.Reason, Does.Contain("3"));
            });
        }

        void Server_WhenUpToDateForAnUpdate_ShouldBePassed()
        {
            var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve1", packages: 0), null, null);
            Assert.Multiple(() =>
            {
                Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(line.Passed, Is.True);
            });
        }

        void Server_WhenItsMaintenanceIsBlocked_ShouldGiveTheReason()
        {
            var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve1"), Preview("pve1", "Verrou sur 101"), null);
            Assert.Multiple(() =>
            {
                Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
                Assert.That(line.Reason, Is.EqualTo("Verrou sur 101"));
            });
        }

        void Server_WhenOnlyStuckGuestsBlock_ShouldWarnTheQuestionIsAsked()
        {
            var stuck = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Blocking, "2 VM ne peuvent pas partir");
            var line = ClusterSimulationRules.Server(ClusterMaintenanceAction.Reboot, Node("pve1"), Preview("pve1", stuck.Message, stuck), null);
            Assert.That(line.Status, Is.EqualTo(MaintenanceCheckStatus.Warning));
        }

        void Server_WhenItsPlanStepIsImpossible_ShouldBlock()
        {
            var step = new ClusterPlanStepDto { Number = 1, Node = "pve1", Verdict = ClusterPlanVerdict.Impossible, Reason = "RAM insuffisante" };
            Assert.That(ClusterSimulationRules.Server(ClusterMaintenanceAction.MoveOnly, Node("pve1"), Preview("pve1"), step).Reason, Is.EqualTo("RAM insuffisante"));
        }

        void Server_WhenOffline_ShouldBlock() =>
            Assert.That(ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve1", online: false), null, null).Status,
                Is.EqualTo(MaintenanceCheckStatus.Blocking));

        void Server_WhenUnreadable_ShouldBlock() =>
            Assert.That(ClusterSimulationRules.Server(ClusterMaintenanceAction.Update, Node("pve1"), null, null, "délai dépassé").Status,
                Is.EqualTo(MaintenanceCheckStatus.Blocking));

        void Server_WhenUpToDateForAMoveOnly_ShouldNotBePassed() =>
            Assert.That(ClusterSimulationRules.Server(ClusterMaintenanceAction.MoveOnly, Node("pve1", packages: 0), Preview("pve1"), null).Passed, Is.False);

        void Datacenter_WhenNotArmed_ShouldOnlyInform()
        {
            var node = ClusterSimulationRules.Node("pve1", armed: false, null, Preview("pve1"), shutdownAll: false);
            Assert.Multiple(() =>
            {
                Assert.That(ClusterSimulationRules.Datacenter(armed: false, null, []).Status, Is.EqualTo(MaintenanceCheckStatus.Info));
                Assert.That(node.Lines.Select(l => l.Reason), Does.Contain(Messages.ClusterSimulation_NotArmed), "still said");
                Assert.That(node.Summary, Is.EqualTo(Messages.ClusterSimulation_Pass), "the same verdict as the header of the plan");
            });
        }

        void Datacenter_WhenChecksWereReadAndAllPass_ShouldNameTheGuards()
        {
            var read = ClusterSimulationRules.Datacenter(armed: true, null, [Check("quorum", MaintenanceCheckStatus.Ok, "Quorum")]);
            var unread = ClusterSimulationRules.Datacenter(armed: true, null, []);
            Assert.Multiple(() =>
            {
                Assert.That(read.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(read.Reason, Does.Contain("quorum").And.Contain("Ceph").And.Contain("HA").And.Contain("rien à signaler"));
                Assert.That(unread.Reason, Does.Not.Contain("quorum"), "gardes non lues : rien d'affirmé");
            });
        }

        void Datacenter_WhenQuorumBlocks_ShouldBlock() =>
            Assert.That(ClusterSimulationRules.Datacenter(armed: true, "Quorum perdu sans un serveur", []).Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));

        // "Confirm" of a single node: same core as the cluster, the verdict of "Run".
        void Node_WhenAVmCannotMove_ShouldGiveAKoLineWithTheReason()
        {
            var stuck = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Blocking, "1 VM ne peut pas partir");
            var preview = Preview("pve1", stuck.Message, stuck) with { Guests = [StuckGuest()] };
            var result = ClusterSimulationRules.Node("pve1", armed: true, null, preview, shutdownAll: false);
            var vm = result.Lines.Single(l => l.Label == "db1 (101)");
            Assert.Multiple(() =>
            {
                Assert.That(vm.Status, Is.EqualTo(MaintenanceCheckStatus.Blocking));
                Assert.That(vm.Reason, Does.Contain(MaintenanceBlockerRules.Label(MaintenanceBlocker.LocalDevice)).And.Contain("hostpci0"));
                Assert.That(vm.Reason, Does.Contain(MaintenanceBlockerRules.OutcomeText(MaintenanceBlockerOutcome.Blocks)));
            });
        }

        void Node_WhenAllIsWell_ShouldPassWithEveryCheck()
        {
            var preview = Preview("pve1", null, Check("quorum", MaintenanceCheckStatus.Ok, "Quorum garde 2 sur 3"), Check("ceph", MaintenanceCheckStatus.Ok, "Ceph sain"));
            var result = ClusterSimulationRules.Node("pve1", armed: true, null, preview, shutdownAll: false);
            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(MaintenanceCheckStatus.Ok));
                Assert.That(result.Summary, Is.EqualTo(Messages.ClusterSimulation_Pass));
                // "N checks without a problem" counts the checks, not "Datacenter" nor the node.
                Assert.That(result.Lines.Select(l => l.Label), Is.EqualTo(new[] { "quorum", "ceph" }));
            });
        }

        void Node_WhenTheLaunchWouldRefuse_ShouldBlockWithTheSameReason()
        {
            // "Run" refuses a node whose VMs cannot leave (nothing chosen): no question as for the cluster.
            var stuck = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Blocking, "1 VM ne peut pas partir");
            var preview = Preview("pve1", stuck.Message, stuck) with { Guests = [StuckGuest()] };
            var result = ClusterSimulationRules.Node("pve1", armed: false, null, preview, shutdownAll: false);
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.False);
                // The node is only said once: the reason of the refusal already names it (no more "… (pve1)" at the end).
                Assert.That(result.Summary, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ClusterSimulation_Blocked, preview.Blocked)));
                // The title states the refusal, no line repeats it.
                Assert.That(result.Lines.Count(l => l.Reason == preview.Blocked), Is.Zero, "le refus une seule fois, dans le titre");
            });
        }

        void Node_WhenAnotherMaintenanceRuns_ShouldBlock()
        {
            var result = ClusterSimulationRules.Node("pve1", armed: true, "Maintenance de pve2 en cours", Preview("pve1"), shutdownAll: false);
            Assert.That(result.Summary, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.ClusterSimulation_Blocked, "Maintenance de pve2 en cours")));
        }

        void Node_WhenStuckVmsAreShutDown_ShouldOnlyWarn()
        {
            var preview = Preview("pve1") with { Guests = [StuckGuest()] };
            var result = ClusterSimulationRules.Node("pve1", armed: true, null, preview, shutdownAll: true);
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.True);
                // "For information", like the "Shut down during the maintenance" check of the verdict.
                Assert.That(result.Lines.Single(l => l.Label == "db1 (101)").Status, Is.EqualTo(MaintenanceCheckStatus.Info));
            });
        }
    }
}
