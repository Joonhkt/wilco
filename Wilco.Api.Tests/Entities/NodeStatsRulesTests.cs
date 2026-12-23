using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Nodes with unreadable statistics (Sys.Audit right): which ones, all or not, and the fix stated with the right token.</summary>
[TestFixture]
public sealed class NodeStatsRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Unreadable_WhenPartialOrAllOrNone_ShouldOnlyFlagTheBlindOnlineNodes", Unreadable_WhenPartialOrAllOrNone_ShouldOnlyFlagTheBlindOnlineNodes),
            ("AllUnreadable_WhenEveryOnlineNodeLacksStats_ShouldBeTrue", AllUnreadable_WhenEveryOnlineNodeLacksStats_ShouldBeTrue),
            ("Detail_ShouldGiveTheCauseAndTheCommandsForThisToken", Detail_ShouldGiveTheCauseAndTheCommandsForThisToken),
            ("PartialCount_ShouldCountUnreadableNodesOnlyWhenSomeOthersAreReadable", PartialCount_ShouldCountUnreadableNodesOnlyWhenSomeOthersAreReadable),
            ("Unreadable_ShouldListOnlineNodesWithoutStatsByName", Unreadable_ShouldListOnlineNodesWithoutStatsByName),
            ("""SplitToken_ShouldGiveTheUserAndTheTokenName ("wilco@pve!wilco", "wilco@pve", "wilco")""", () => SplitToken_ShouldGiveTheUserAndTheTokenName("wilco@pve!wilco", "wilco@pve", "wilco")),
            ("""SplitToken_ShouldGiveTheUserAndTheTokenName (" wilco@pve!wilco ", "wilco@pve", "wilco")""", () => SplitToken_ShouldGiveTheUserAndTheTokenName(" wilco@pve!wilco ", "wilco@pve", "wilco")),
            ("""SplitToken_ShouldGiveTheUserAndTheTokenName ("root@pam", "root@pam", "<jeton>")""", () => SplitToken_ShouldGiveTheUserAndTheTokenName("root@pam", "root@pam", "<jeton>")),
            ("""SplitToken_ShouldGiveTheUserAndTheTokenName ("", "<utilisateur>", "<jeton>")""", () => SplitToken_ShouldGiveTheUserAndTheTokenName("", "<utilisateur>", "<jeton>")),
            ("""SplitToken_ShouldGiveTheUserAndTheTokenName (null, "<utilisateur>", "<jeton>")""", () => SplitToken_ShouldGiveTheUserAndTheTokenName(null, "<utilisateur>", "<jeton>")));

        void Unreadable_WhenPartialOrAllOrNone_ShouldOnlyFlagTheBlindOnlineNodes()
        {
            // Home card: "Unreadable" per block if at least one node is blind, on the rings only if they all are.
            NodeSummary[] readable = [Node("a"), Node("b")];
            NodeSummary[] partial = [Node("a"), Node("b", stats: false)];
            NodeSummary[] all = [Node("a", stats: false), Node("b", stats: false), Node("c", online: false)];

            Assert.Multiple(() =>
            {
                Assert.That(NodeStatsRules.Unreadable(readable), Is.Empty);
                Assert.That(NodeStatsRules.Unreadable(partial).Select(n => n.Name), Is.EqualTo(new[] { "b" }));
                Assert.That(NodeStatsRules.AllUnreadable(partial), Is.False);
                Assert.That(NodeStatsRules.Unreadable(all), Has.Count.EqualTo(2));
                Assert.That(NodeStatsRules.AllUnreadable(all), Is.True);
            });
        }

        void AllUnreadable_WhenEveryOnlineNodeLacksStats_ShouldBeTrue()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeStatsRules.AllUnreadable([Node("a", stats: false), Node("b", stats: false), Node("down", online: false)]), Is.True,
                    "un nœud hors ligne ne compte pas");
                Assert.That(NodeStatsRules.AllUnreadable([Node("a", stats: false), Node("b")]), Is.False);
                Assert.That(NodeStatsRules.AllUnreadable([Node("down", online: false)]), Is.False, "aucun nœud en ligne : rien à expliquer");
                Assert.That(NodeStatsRules.AllUnreadable([]), Is.False);
            });
        }

        void Detail_ShouldGiveTheCauseAndTheCommandsForThisToken()
        {
            var detail = NodeStatsRules.Detail("wilco@pve!wilco", "metzh8");

            Assert.Multiple(() =>
            {
                Assert.That(detail, Does.Contain("Sys.Audit").And.Contain("/nodes"));
                Assert.That(detail, Does.Contain("pveum acl delete /nodes --users wilco@pve"));
                Assert.That(detail, Does.Contain("pveum user token permissions wilco@pve wilco --path /nodes/metzh8"));
                Assert.That(detail, Does.StartWith(Messages.Sante_NodeStatsUnreadableDetail[..20]));
            });
        }

        void PartialCount_ShouldCountUnreadableNodesOnlyWhenSomeOthersAreReadable()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeStatsRules.PartialCount([Node("a", stats: false), Node("b", stats: false), Node("c")]), Is.EqualTo(2));
                Assert.That(NodeStatsRules.PartialCount([Node("a", stats: false), Node("down", online: false)]), Is.Zero, "tous les nœuds en ligne illisibles : « Illisible », pas de mention");
                Assert.That(NodeStatsRules.PartialCount([Node("a"), Node("b")]), Is.Zero);
                Assert.That(NodeStatsRules.PartialCount([]), Is.Zero);
            });
        }

        void Unreadable_ShouldListOnlineNodesWithoutStatsByName()
        {
            NodeSummary[] nodes = [Node("pve3", stats: false), Node("pve1", stats: false), Node("pve2"), Node("down", online: false, stats: false)];

            Assert.That(NodeStatsRules.Unreadable(nodes).Select(n => n.Name), Is.EqualTo(new[] { "pve1", "pve3" }));
        }

        void SplitToken_ShouldGiveTheUserAndTheTokenName(string? tokenId, string user, string token) =>
            Assert.That(NodeStatsRules.SplitToken(tokenId), Is.EqualTo((user, token)));
    }

    private static NodeSummary Node(string name, bool online = true, bool stats = true) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", Name = name, Status = online ? "online" : "offline", StatsUnavailable = online && !stats,
        CpuCores = stats ? 16 : 0, MemTotal = stats ? 64L << 30 : 0
    };
}
