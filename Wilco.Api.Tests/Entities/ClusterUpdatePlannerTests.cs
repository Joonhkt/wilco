using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Update of the whole cluster: order of servers, refusals.</summary>
[TestFixture]
public sealed class ClusterUpdatePlannerTests
{
    private static ClusterUpdateNodeDto Node(string name, int packages = 3, bool online = true, bool reboot = false) =>
        new() { Node = name, Online = online, Packages = packages, RebootRequired = reboot };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RebootSince_ShouldGoBackToTheFirstOfTheFailedAttemptsInARow", RebootSince_ShouldGoBackToTheFirstOfTheFailedAttemptsInARow),
            ("RebootedSince_ShouldCompareTheBootTimeWithTheFirstAttempt", RebootedSince_ShouldCompareTheBootTimeWithTheFirstAttempt),
            ("Arrange_WhenNoOrderIsGiven_ShouldKeepTheProposedOne", Arrange_WhenNoOrderIsGiven_ShouldKeepTheProposedOne),
            ("Blocked_WhenEverythingIsUpToDateButOnlyARebootIsAsked_ShouldAllow", Blocked_WhenEverythingIsUpToDateButOnlyARebootIsAsked_ShouldAllow),
            ("Order_WhenAnHaMasterIsKnown_ShouldPutItLastAndMarkIt", Order_WhenAnHaMasterIsKnown_ShouldPutItLastAndMarkIt),
            ("Arrange_WhenEveryNodeIsGivenOnce_ShouldFollowThatOrder", Arrange_WhenEveryNodeIsGivenOnce_ShouldFollowThatOrder),
            ("ToDo_ShouldCountOnlyTheNodesTheJobWillTreat", ToDo_ShouldCountOnlyTheNodesTheJobWillTreat),
            ("Blocked_WhenACheckBlocks_ShouldGiveItsMessage", Blocked_WhenACheckBlocks_ShouldGiveItsMessage),
            ("RebootSince_WhenTheLastAttemptEndedWithWarnings_ShouldRebootEveryNode", RebootSince_WhenTheLastAttemptEndedWithWarnings_ShouldRebootEveryNode),
            ("Arrange_WhenANodeIsTwice_ShouldRefuse", () => Arrange_WhenTheOrderIsNotEveryNodeOnce_ShouldRefuseAndNameTheNodes("pve1", "pve1")),
            ("Arrange_WhenANodeIsUnknown_ShouldRefuse", () => Arrange_WhenTheOrderIsNotEveryNodeOnce_ShouldRefuseAndNameTheNodes("pve1", "pve9")),
            ("Arrange_WhenANodeIsMissing_ShouldRefuse", () => Arrange_WhenTheOrderIsNotEveryNodeOnce_ShouldRefuseAndNameTheNodes("pve1", null)),
            ("QuorumCheck_WhenLosingANodeBreaksQuorum_ShouldBlock", QuorumCheck_WhenLosingANodeBreaksQuorum_ShouldBlock),
            ("QuorumCheck_WhenKept_ShouldPass", QuorumCheck_WhenKept_ShouldPass),
            ("Blocked_WhenChecksOnlyWarn_ShouldAllow", Blocked_WhenChecksOnlyWarn_ShouldAllow),
            ("Order_ShouldSortByName", Order_ShouldSortByName),
            ("Blocked_WhenEveryNodeIsOnlineWithUpdates_ShouldAllow", Blocked_WhenEveryNodeIsOnlineWithUpdates_ShouldAllow),
            ("Blocked_WhenOnlyARebootIsPending_ShouldAllow", Blocked_WhenOnlyARebootIsPending_ShouldAllow),
            ("Blocked_WhenSingleNode_ShouldRefuse", Blocked_WhenSingleNode_ShouldRefuse),
            ("Blocked_WhenANodeIsOffline_ShouldNameIt", Blocked_WhenANodeIsOffline_ShouldNameIt),
            ("Blocked_WhenAMaintenanceRuns_ShouldNameTheNode", Blocked_WhenAMaintenanceRuns_ShouldNameTheNode),
            ("Blocked_WhenEverythingIsUpToDate_ShouldRefuse", Blocked_WhenEverythingIsUpToDate_ShouldRefuse),
            ("Order_WhenTheHaMasterIsUnknown_ShouldSortByName", Order_WhenTheHaMasterIsUnknown_ShouldSortByName),
            ("QuorumCheck_WhenUnknown_ShouldWarn", QuorumCheck_WhenUnknown_ShouldWarn),
            ("UpToDate_WhenOffline_ShouldBeFalse", UpToDate_WhenOffline_ShouldBeFalse));

        void RebootSince_ShouldGoBackToTheFirstOfTheFailedAttemptsInARow()
        {
            var t = new DateTimeOffset(2026, 10, 16, 1, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(ClusterUpdatePlanner.RebootSince([(t, JobState.Ok, true), (t.AddHours(1), JobState.Error, true), (t.AddHours(2), JobState.Cancelled, true)]),
                    Is.EqualTo(t.AddHours(1)), "depuis le premier échec qui suit le dernier succès");
                Assert.That(ClusterUpdatePlanner.RebootSince([(t, JobState.Error, true), (t.AddHours(1), JobState.Ok, true)]), Is.Null, "dernier essai réussi");
                Assert.That(ClusterUpdatePlanner.RebootSince([]), Is.Null);
            });
        }

        void RebootedSince_ShouldCompareTheBootTimeWithTheFirstAttempt()
        {
            var now = new DateTimeOffset(2026, 10, 16, 2, 0, 0, TimeSpan.Zero);

            Assert.Multiple(() =>
            {
                Assert.That(ClusterUpdatePlanner.RebootedSince(600, now, now.AddHours(-1)), Is.True, "démarré il y a 10 min, essai il y a 1 h");
                Assert.That(ClusterUpdatePlanner.RebootedSince(7200 + 60, now, now.AddHours(-1)), Is.False, "démarré avant l'essai");
                Assert.That(ClusterUpdatePlanner.RebootedSince(600, now, null), Is.False, "pas d'essai précédent");
            });
        }

        void Arrange_WhenNoOrderIsGiven_ShouldKeepTheProposedOne()
        {
            IReadOnlyList<ClusterUpdateNodeDto> proposed = [Node("pve1"), Node("pve2")];

            var (nodes, error) = ClusterUpdatePlanner.Arrange(proposed, []);

            Assert.Multiple(() =>
            {
                Assert.That(nodes, Is.SameAs(proposed));
                Assert.That(error, Is.Null);
            });
        }

        void Blocked_WhenEverythingIsUpToDateButOnlyARebootIsAsked_ShouldAllow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1", packages: 0), Node("pve2", packages: 0)], [], rebootOnly: true), Is.Null);
                Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1", packages: 0), Node("pve2", packages: 0, online: false)], [], rebootOnly: true),
                    Does.Contain("pve2"), "un nœud hors ligne refuse toujours");
            });
        }

        void Order_WhenAnHaMasterIsKnown_ShouldPutItLastAndMarkIt()
        {
            var order = ClusterUpdatePlanner.Order([Node("pve2"), Node("pve1"), Node("pve3")], "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(order.Select(n => n.Node), Is.EqualTo(new[] { "pve2", "pve3", "pve1" }));
                Assert.That(order.Select(n => n.HaMaster), Is.EqualTo(new[] { false, false, true }));
                // Node page › Updates: the names in the same order; without an HA master, by name.
                Assert.That(ClusterUpdatePlanner.OrderNames(["pve-demo1", "pve-demo2", "pve-demo3"], "pve-demo1"), Is.EqualTo(new[] { "pve-demo2", "pve-demo3", "pve-demo1" }));
                Assert.That(ClusterUpdatePlanner.OrderNames(["pve3", "pve1"], null), Is.EqualTo(new[] { "pve1", "pve3" }));
            });
        }

        void Arrange_WhenEveryNodeIsGivenOnce_ShouldFollowThatOrder()
        {
            var (nodes, error) = ClusterUpdatePlanner.Arrange([Node("pve1"), Node("pve2"), Node("pve3")], ["pve3", "pve1", "pve2"]);

            Assert.Multiple(() =>
            {
                Assert.That(nodes.Select(n => n.Node), Is.EqualTo(new[] { "pve3", "pve1", "pve2" }));
                Assert.That(error, Is.Null);
            });
        }

        void ToDo_ShouldCountOnlyTheNodesTheJobWillTreat()
        {
            ClusterUpdateNodeDto[] nodes = [Node("pve1"), Node("pve2", online: false), Node("pve3", packages: 0), Node("pve4") with { Rebooted = true }];

            Assert.Multiple(() =>
            {
                Assert.That(ClusterUpdatePlanner.ToDo(nodes, rebootOnly: true), Is.EqualTo(2), "hors ligne et déjà redémarré exclus");
                Assert.That(ClusterUpdatePlanner.ToDo(nodes, rebootOnly: false), Is.EqualTo(3), "à jour exclu");
            });
        }

        void Blocked_WhenACheckBlocks_ShouldGiveItsMessage()
        {
            MaintenanceCheckDto[] checks =
            [
                new() { Code = "quorum", Label = "Quorum", Status = MaintenanceCheckStatus.Ok, Message = "ok" },
                new() { Code = "ceph", Label = "Ceph", Status = MaintenanceCheckStatus.Blocking, Message = "1 OSD arrêté" }
            ];

            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1"), Node("pve2")], [], checks), Is.EqualTo("1 OSD arrêté"));
        }

        void RebootSince_WhenTheLastAttemptEndedWithWarnings_ShouldRebootEveryNode()
        {
            var t = new DateTimeOffset(2026, 10, 16, 1, 0, 0, TimeSpan.Zero);

            Assert.That(ClusterUpdatePlanner.RebootSince([(t, JobState.Error, true), (t.AddHours(1), JobState.Warning, true)]), Is.Null,
                "un essai fini avec des avertissements a redémarré tous les serveurs : rien n'est à passer à la relance suivante");
        }

        void Arrange_WhenTheOrderIsNotEveryNodeOnce_ShouldRefuseAndNameTheNodes(string first, string? second)
        {
            var (_, error) = ClusterUpdatePlanner.Arrange([Node("pve1"), Node("pve2")], second is null ? [first] : [first, second]);

            Assert.That(error, Does.Contain("pve1\npve2"));
        }

        void QuorumCheck_WhenLosingANodeBreaksQuorum_ShouldBlock() =>
            Assert.That(ClusterUpdatePlanner.QuorumCheck(new QuorumDto { Nodes = 2, OnlineNodes = 2, NodeLossBreaksQuorum = true }).Status,
                Is.EqualTo(MaintenanceCheckStatus.Blocking));

        void QuorumCheck_WhenKept_ShouldPass() =>
            Assert.That(ClusterUpdatePlanner.QuorumCheck(new QuorumDto { Nodes = 3, OnlineNodes = 3, NodeLossBreaksQuorum = false }).Status,
                Is.EqualTo(MaintenanceCheckStatus.Ok));

        void Blocked_WhenChecksOnlyWarn_ShouldAllow() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1"), Node("pve2")], [],
                [new MaintenanceCheckDto { Code = "ceph", Label = "Ceph", Status = MaintenanceCheckStatus.Warning, Message = "HEALTH_WARN" }]), Is.Null);

        void Order_ShouldSortByName() =>
            Assert.That(ClusterUpdatePlanner.Order([Node("pve3"), Node("pve1"), Node("pve2")]).Select(n => n.Node), Is.EqualTo(new[] { "pve1", "pve2", "pve3" }));

        void Blocked_WhenEveryNodeIsOnlineWithUpdates_ShouldAllow() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1"), Node("pve2", packages: 0)], []), Is.Null);

        void Blocked_WhenOnlyARebootIsPending_ShouldAllow() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1", packages: 0, reboot: true), Node("pve2", packages: 0)], []), Is.Null);

        void Blocked_WhenSingleNode_ShouldRefuse() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1")], []), Does.StartWith("Un seul serveur : rien où vider ses VM. Utilisez la maintenan"));

        void Blocked_WhenANodeIsOffline_ShouldNameIt() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1"), Node("pve2", online: false)], []), Does.Contain("pve2"));

        void Blocked_WhenAMaintenanceRuns_ShouldNameTheNode() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1"), Node("pve2")], ["pve2"]), Does.Contain("pve2"));

        void Blocked_WhenEverythingIsUpToDate_ShouldRefuse() =>
            Assert.That(ClusterUpdatePlanner.Blocked([Node("pve1", packages: 0), Node("pve2", packages: 0)], []), Is.EqualTo("Tous les serveurs sont à jour."));

        void Order_WhenTheHaMasterIsUnknown_ShouldSortByName() =>
            Assert.That(ClusterUpdatePlanner.Order([Node("pve2"), Node("pve1")], "ailleurs").Select(n => n.Node), Is.EqualTo(new[] { "pve1", "pve2" }));

        void QuorumCheck_WhenUnknown_ShouldWarn() =>
            Assert.That(ClusterUpdatePlanner.QuorumCheck(new QuorumDto { Nodes = 3, OnlineNodes = 3 }).Status, Is.EqualTo(MaintenanceCheckStatus.Warning));

        void UpToDate_WhenOffline_ShouldBeFalse() =>
            Assert.That(Node("pve1", packages: 0, online: false).UpToDate, Is.False);
    }
}
