using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Corosync links of a cluster (GET /cluster/config/nodes): a single declared link = Health warning.</summary>
[TestFixture]
public sealed class CorosyncRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SingleLink_WhenEveryNodeHasOnlyRing0_ShouldWarn", SingleLink_WhenEveryNodeHasOnlyRing0_ShouldWarn),
            ("SingleLink_WhenNodesDeclareTwoLinks_ShouldNotWarn", SingleLink_WhenNodesDeclareTwoLinks_ShouldNotWarn),
            ("DownLinks_WhenAPeerIsOffline_ShouldIgnoreIt", DownLinks_WhenAPeerIsOffline_ShouldIgnoreIt),
            ("NodeNames_WhenNodesDeclareNodeIds_ShouldMapThem", NodeNames_WhenNodesDeclareNodeIds_ShouldMapThem),
            ("SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn (\"\"\"[{\"name\":\"pve1\",\"nodeid\":\"1\",\"ring0_addr\":\"10.0.0.1\"}]\"\"\")", () => SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn("""[{"name":"pve1","nodeid":"1","ring0_addr":"10.0.0.1"}]""")),
            ("SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn (\"\"\"[{\"name\":\"pve1\",\"nodeid\":\"1\"},{\"name\":\"pve2\",\"nodeid\":\"2\"}]\"\"\")", () => SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn("""[{"name":"pve1","nodeid":"1"},{"name":"pve2","nodeid":"2"}]""")),
            ("SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn (\"\"\"[{\"name\":\"pve1\",\"ring0_addr\":\"\"},{\"name\":\"pve2\",\"ring0_addr\":\"\"}]\"\"\")", () => SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn("""[{"name":"pve1","ring0_addr":""},{"name":"pve2","ring0_addr":""}]""")),
            ("SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn (\"\"\"{}\"\"\")", () => SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn("""{}""")),
            ("SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn (\"\"\"[]\"\"\")", () => SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn("""[]""")),
            ("DisconnectedPeers_WhenALinkIsCut_ShouldGiveLinkAndPeer", DisconnectedPeers_WhenALinkIsCut_ShouldGiveLinkAndPeer),
            ("DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty (null)", () => DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty(null)),
            ("""DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty ("")""", () => DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty("")),
            ("""DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty ("LINK ID 0 udp\n\t\tnodeid:          2:\tconnected\n")""", () => DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty("LINK ID 0 udp\n\t\tnodeid:          2:\tconnected\n")));

        void SingleLink_WhenEveryNodeHasOnlyRing0_ShouldWarn()
        {
            var nodes = Json("""
                [{"name":"pve1","node":"pve1","nodeid":"1","quorum_votes":"1","ring0_addr":"10.0.0.1"},
                 {"name":"pve2","node":"pve2","nodeid":"2","quorum_votes":"1","ring0_addr":"10.0.0.2"}]
                """);

            Assert.Multiple(() =>
            {
                Assert.That(CorosyncRules.LinkCount(nodes), Is.EqualTo(1));
                Assert.That(CorosyncRules.SingleLink(nodes), Is.True);
            });
        }

        void SingleLink_WhenNodesDeclareTwoLinks_ShouldNotWarn()
        {
            var nodes = Json("""
                [{"name":"pve1","nodeid":"1","ring0_addr":"10.0.0.1","ring1_addr":"172.27.0.1"},
                 {"name":"pve2","nodeid":"2","ring0_addr":"10.0.0.2","link1_addr":"172.27.0.2"}]
                """);

            Assert.Multiple(() =>
            {
                Assert.That(CorosyncRules.LinkCount(nodes), Is.EqualTo(2), "ringN_addr et linkN_addr comptent pour le même lien N");
                Assert.That(CorosyncRules.SingleLink(nodes), Is.False);
            });
        }

        void DownLinks_WhenAPeerIsOffline_ShouldIgnoreIt()
        {
            var names = new Dictionary<int, string> { [2] = "pve2", [3] = "pve3" };
            var result = CorosyncRules.DownLinks(new Dictionary<string, string> { ["pve1"] = CfgtoolOutput }, names, new HashSet<string> { "pve1", "pve2" });
            Assert.That(result.Select(r => (r.Node, r.Link, string.Join(",", r.Peers))), Is.EqualTo(new[] { ("pve1", 1, "pve2") }));
        }

        void NodeNames_WhenNodesDeclareNodeIds_ShouldMapThem() =>
            Assert.That(CorosyncRules.NodeNames(Json("""[{"name":"pve1","nodeid":"1"},{"name":"pve2","nodeid":2}]""")),
                Is.EqualTo(new Dictionary<int, string> { [1] = "pve1", [2] = "pve2" }));

        void SingleLink_WhenSingleNodeOrNoLinkRead_ShouldNotWarn(string json) =>
            Assert.That(CorosyncRules.SingleLink(Json(json)), Is.False);

        void DisconnectedPeers_WhenALinkIsCut_ShouldGiveLinkAndPeer() =>
            Assert.That(CorosyncRules.DisconnectedPeers(CfgtoolOutput), Is.EqualTo(new[] { (1, 2), (1, 3) }));

        void DisconnectedPeers_WhenNothingIsCut_ShouldBeEmpty(string? output) =>
            Assert.That(CorosyncRules.DisconnectedPeers(output), Is.Empty);
    }

    private const string CfgtoolOutput = "Local node ID 1, transport knet\nLINK ID 0 udp\n\taddr\t= 10.0.0.1\n\tstatus:\n\t\tnodeid:          1:\tlocalhost\n\t\tnodeid:          2:\tconnected\n\t\tnodeid:          3:\tconnected\nLINK ID 1 udp\n\taddr\t= 10.0.100.1\n\tstatus:\n\t\tnodeid:          1:\tlocalhost\n\t\tnodeid:          2:\tdisconnected\n\t\tnodeid:          3:\tdisconnected\n";

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    [TestCase("LINK ID 99999999999 udp\n\t\tnodeid:          2:\tdisconnected\n")]
    [TestCase("LINK ID 0 udp\n\t\tnodeid:          99999999999:\tdisconnected\n")]
    [TestCase("LINK ID \u0661 udp\n\t\tnodeid:          \u0662:\tdisconnected\n")]
    public void DisconnectedPeers_WhenANumberIsUnreadable_ShouldIgnoreTheLine(string output) =>
        Assert.That(CorosyncRules.DisconnectedPeers(output), Is.Empty);
}
