using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class QuorumRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeLossBreaksQuorum_ShouldCountOneVotePerNodePlusQDevice", NodeLossBreaksQuorum_ShouldCountOneVotePerNodePlusQDevice),
            ("Holds_ShouldAskForAStrictMajorityOfTheVotes", Holds_ShouldAskForAStrictMajorityOfTheVotes),
            ("GroupLossBreaksQuorum_ShouldCountTheVotesLeftWithoutTheWholeGroup", GroupLossBreaksQuorum_ShouldCountTheVotesLeftWithoutTheWholeGroup),
            ("HasQuorum_ShouldCountOneVotePerOnlineNodePlusTheQDevice", HasQuorum_ShouldCountOneVotePerOnlineNodePlusTheQDevice),
            ("Describe_WhenNodesHaveRealVotes_ShouldCountThemAndLoseTheHeaviestOnlineNode", Describe_WhenNodesHaveRealVotes_ShouldCountThemAndLoseTheHeaviestOnlineNode),
            ("ParseQDevice_WhenConnected_ShouldReadQnetdHost", ParseQDevice_WhenConnected_ShouldReadQnetdHost),
            ("Describe_WhenTwoNodesWithoutQDevice_ShouldFlagIt", Describe_WhenTwoNodesWithoutQDevice_ShouldFlagIt),
            ("ParseQDevice_WhenEmptyObject_ShouldBeAbsent", ParseQDevice_WhenEmptyObject_ShouldBeAbsent),
            ("Describe_WhenTwoOfThreeNodesAreOnline_ShouldKeepTheQuorumButSayALossWouldBreakIt", Describe_WhenTwoOfThreeNodesAreOnline_ShouldKeepTheQuorumButSayALossWouldBreakIt),
            ("HaRefusal_WhenSingleNodeOrUnreadableQDevice_ShouldRefuse", HaRefusal_WhenSingleNodeOrUnreadableQDevice_ShouldRefuse),
            ("HaRefusal_WhenQDeviceOrThirdNode_ShouldAllow", HaRefusal_WhenQDeviceOrThirdNode_ShouldAllow),
            ("HaRefusal_WhenTwoNodesWithoutQDevice_ShouldExplainQuorumAndGiveCliEquivalent", HaRefusal_WhenTwoNodesWithoutQDevice_ShouldExplainQuorumAndGiveCliEquivalent),
            ("ParseQDevice_WhenStateIsNotConnected_ShouldBeDisconnected", ParseQDevice_WhenStateIsNotConnected_ShouldBeDisconnected),
            ("ParseQDevice_WhenNotAnObject_ShouldBeUnknown", ParseQDevice_WhenNotAnObject_ShouldBeUnknown),
            ("""MeansNotConfigured_ShouldRecognizeTheOldVersionError ("Erreur Proxmox sur Lyon : 500 QDevice not configured", true)""", () => MeansNotConfigured_ShouldRecognizeTheOldVersionError("Erreur Proxmox sur Lyon : 500 QDevice not configured", true)),
            ("""MeansNotConfigured_ShouldRecognizeTheOldVersionError ("Droits insuffisants sur Lyon : Permission check failed (/, Sys.Audit)", false)""", () => MeansNotConfigured_ShouldRecognizeTheOldVersionError("Droits insuffisants sur Lyon : Permission check failed (/, Sys.Audit)", false)),
            ("MeansNotConfigured_ShouldRecognizeTheOldVersionError (null, false)", () => MeansNotConfigured_ShouldRecognizeTheOldVersionError(null, false)),
            ("HasQuorum_WhenItDependsOnAnUnreadableQDevice_ShouldBeUnknown", HasQuorum_WhenItDependsOnAnUnreadableQDevice_ShouldBeUnknown),
            ("NodeLossBreaksQuorum_WhenTwoNodesAndQDeviceUnreadable_ShouldBeUnknown", NodeLossBreaksQuorum_WhenTwoNodesAndQDeviceUnreadable_ShouldBeUnknown));

        // "Zone by zone": the nodes of a group stop together; quorum is counted without all of them, QDevice included, unknown if it depends on it.
        void GroupLossBreaksQuorum_ShouldCountTheVotesLeftWithoutTheWholeGroup()
        {
            (string, int, bool)[] four = [("a1", 1, true), ("a2", 1, true), ("b1", 1, true), ("b2", 1, true)];
            (string, int, bool)[] six = [("a1", 1, true), ("a2", 1, true), ("b1", 1, true), ("b2", 1, true), ("c1", 1, true), ("c2", 1, false)];
            ((string, int, bool)[] Nodes, string[] Group, QDeviceState QDevice, bool? Breaks, string Name)[] cases =
            [
                (four, ["a1", "a2"], QDeviceState.Absent, true, "2 voix sur 4 : pas de majorité stricte"),
                (four, ["a1", "a2"], QDeviceState.Connected, false, "2 voix + QDevice sur 5"),
                (four, ["a1", "a2"], QDeviceState.Disconnected, true, "QDevice attendu mais muet : 2 sur 5"),
                (four, ["a1", "a2"], QDeviceState.Unknown, null, "dépend du QDevice illisible"),
                (four, ["a1"], QDeviceState.Absent, false, "un nœud seul : 3 sur 4"),
                (six, ["a1", "a2"], QDeviceState.Absent, true, "c2 déjà hors ligne : 3 voix sur 6"),
                (six, ["c1", "c2"], QDeviceState.Absent, false, "le nœud hors ligne du groupe ne retire rien de plus : 4 sur 6"),
                (six, ["a1", "a2"], QDeviceState.Unknown, null, "3 sur 6 ou 4 sur 7 : dépend du QDevice"),
                // When unreadable, it may be configured and silent (3 votes out of 6), not only absent (3 out of 5) or connected (4 out of 6).
                ([("a1", 1, true), ("a2", 1, true), ("b1", 1, true), ("b2", 1, true), ("c1", 1, true)], ["a1", "a2"], QDeviceState.Unknown, null,
                    "5 nœuds, QDevice illisible : 3 sur 6 s'il est configuré et muet"),
                ([("a1", 1, true), ("a2", 1, true), ("b1", 1, true), ("b2", 1, true), ("c1", 1, true), ("c2", 1, true)], ["a1", "a2"], QDeviceState.Unknown, false,
                    "6 nœuds, QDevice illisible : 4 sur 6, 5 sur 7 ou 4 sur 7, le quorum tient dans tous les cas"),
                ([("a1", 3, true), ("b1", 1, true), ("c1", 1, true)], ["a1"], QDeviceState.Absent, true, "voix réelles : 2 sur 5")
            ];

            Assert.Multiple(() =>
            {
                foreach (var c in cases)
                    Assert.That(QuorumRules.GroupLossBreaksQuorum(c.Nodes, c.Group, c.QDevice), Is.EqualTo(c.Breaks), c.Name);
            });
        }

        void NodeLossBreaksQuorum_ShouldCountOneVotePerNodePlusQDevice()
        {
            (int nodes, int online, QDeviceState qdevice, bool? expected)[] table =
            [
                (2, 2, QDeviceState.Absent, true),
                (2, 2, QDeviceState.Disconnected, true),
                (2, 2, QDeviceState.Connected, false),
                (3, 3, QDeviceState.Absent, false),
                (3, 2, QDeviceState.Absent, true),
                (4, 4, QDeviceState.Absent, false),
                // When unreadable, it may be configured and silent (2 votes out of 4), not only absent (2 out of 3) or connected (3 out of 4).
                (3, 3, QDeviceState.Unknown, null),
                (3, 3, QDeviceState.Disconnected, true),
                (4, 4, QDeviceState.Unknown, false),
                (5, 4, QDeviceState.Unknown, null),
                (1, 1, QDeviceState.Absent, false),
            ];
            var fautes = new List<string>();
            foreach (var (nodes, online, qdevice, expected) in table)
                try { NodeLossBreaksQuorum_ShouldCountOneVotePerNodePlusQDeviceCas(nodes, online, qdevice, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({nodes}, {online}, {qdevice}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Holds_ShouldAskForAStrictMajorityOfTheVotes()
        {
            (int present, int expected, bool holds)[] table =
            [
                (2, 3, true),
                (1, 3, false),
                (2, 4, false),
                (3, 4, true),
                (3, 5, true),
                (1, 1, true),
                (0, 0, false),
            ];
            var fautes = new List<string>();
            foreach (var (present, expected, holds) in table)
                try { Holds_ShouldAskForAStrictMajorityOfTheVotesCas(present, expected, holds); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({present}, {expected}, {holds}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void HasQuorum_ShouldCountOneVotePerOnlineNodePlusTheQDevice()
        {
            (int nodes, int online, QDeviceState qdevice, bool expected)[] table =
            [
                (3, 2, QDeviceState.Absent, true),
                (3, 1, QDeviceState.Absent, false),
                (2, 1, QDeviceState.Absent, false),
                (2, 1, QDeviceState.Connected, true),
                (2, 1, QDeviceState.Disconnected, false),
                (4, 2, QDeviceState.Connected, true),
                (3, 2, QDeviceState.Unknown, true),
            ];
            var fautes = new List<string>();
            foreach (var (nodes, online, qdevice, expected) in table)
                try { HasQuorum_ShouldCountOneVotePerOnlineNodePlusTheQDeviceCas(nodes, online, qdevice, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({nodes}, {online}, {qdevice}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Describe_WhenNodesHaveRealVotes_ShouldCountThemAndLoseTheHeaviestOnlineNode()
        {
            // quorum_votes from /cluster/config/nodes: pve1 has 3 votes, pve2 and pve3 have 1. pve3 off: 4 out of 5, holds; losing pve1 breaks it.
            var votes = QuorumRules.ParseVotes(JsonDocument.Parse(
                """[{"name":"pve1","nodeid":"1","quorum_votes":"3"},{"name":"pve2","quorum_votes":1},{"name":"pve3"}]""").RootElement);
            var quorum = QuorumRules.Describe([(votes.GetValueOrDefault("pve1", 1), true), (votes.GetValueOrDefault("pve2", 1), true), (votes.GetValueOrDefault("pve3", 1), false)],
                QDeviceState.Absent, null, null);
            var lightOff = QuorumRules.Describe([(3, true), (1, false), (1, false)], QDeviceState.Absent, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(votes, Is.EquivalentTo(new Dictionary<string, int> { ["pve1"] = 3, ["pve2"] = 1 }));
                Assert.That((quorum.Nodes, quorum.OnlineNodes, quorum.HasQuorum, quorum.NodeLossBreaksQuorum), Is.EqualTo((3, 2, (bool?)true, (bool?)true)));
                Assert.That(lightOff.HasQuorum, Is.True, "3 voix sur 5 : une voix par nœud aurait dit quorum perdu (1 sur 3)");
                Assert.That(QuorumRules.Describe([(1, true), (1, true), (1, true)], QDeviceState.Absent, null, null), Is.EqualTo(QuorumRules.Describe(3, 3, QDeviceState.Absent, null, null)));
            });
        }

        void ParseQDevice_WhenConnected_ShouldReadQnetdHost()
        {
            var (state, host) = QuorumRules.ParseQDevice(Json("""
                {"Algorithm":"Fifty-Fifty split","Model":"Net","QNetd host":"10.0.0.5:5403","State":"Connected","Tie-breaker":"Node with lowest node ID"}
                """));

            Assert.Multiple(() =>
            {
                Assert.That(state, Is.EqualTo(QDeviceState.Connected));
                Assert.That(host, Is.EqualTo("10.0.0.5:5403"));
            });
        }

        void Describe_WhenTwoNodesWithoutQDevice_ShouldFlagIt()
        {
            var quorum = QuorumRules.Describe(2, 2, QDeviceState.Absent, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(quorum.TwoNodesWithoutQDevice, Is.True);
                Assert.That(quorum.NodeLossBreaksQuorum, Is.True);
                Assert.That(QuorumRules.HaNote(QuorumRules.Describe(3, 3, QDeviceState.Absent, null, null)), Does.Contain("le garde"));
            });
        }

        void ParseQDevice_WhenEmptyObject_ShouldBeAbsent()
        {
            // Proxmox without a QDevice: no corosync-qdevice socket, empty object.
            var (state, host) = QuorumRules.ParseQDevice(Json("{}"));

            Assert.Multiple(() =>
            {
                Assert.That(state, Is.EqualTo(QDeviceState.Absent));
                Assert.That(host, Is.Null);
            });
        }

        void Describe_WhenTwoOfThreeNodesAreOnline_ShouldKeepTheQuorumButSayALossWouldBreakIt()
        {
            var quorum = QuorumRules.Describe(3, 2, QDeviceState.Absent, null, null);
            Assert.Multiple(() =>
            {
                Assert.That(quorum.HasQuorum, Is.True);
                Assert.That(quorum.NodeLossBreaksQuorum, Is.True);
            });
        }

        void HaRefusal_WhenSingleNodeOrUnreadableQDevice_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(QuorumRules.HaRefusal(QuorumRules.Describe(1, 1, QDeviceState.Absent, null, null)), Does.Contain("seul nœud"));
                Assert.That(QuorumRules.HaRefusal(QuorumRules.Describe(2, 2, QDeviceState.Unknown, null, "Permission check failed")),
                    Does.Contain("Permission check failed"));
            });
        }

        void HaRefusal_WhenQDeviceOrThirdNode_ShouldAllow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(QuorumRules.HaRefusal(QuorumRules.Describe(2, 2, QDeviceState.Connected, "10.0.0.5:5403", null)), Is.Null);
                Assert.That(QuorumRules.HaRefusal(QuorumRules.Describe(3, 3, QDeviceState.Absent, null, null)), Is.Null);
            });
        }

        void HaRefusal_WhenTwoNodesWithoutQDevice_ShouldExplainQuorumAndGiveCliEquivalent()
        {
            var refusal = QuorumRules.HaRefusal(QuorumRules.Describe(2, 2, QDeviceState.Absent, null, null));

            Assert.That(refusal, Does.Contain("QDevice").And.Contain("quorum").And.Contain("pvecm qdevice setup"));
        }

        void ParseQDevice_WhenStateIsNotConnected_ShouldBeDisconnected() =>
            Assert.That(QuorumRules.ParseQDevice(Json("""{"Model":"Net","QNetd host":"10.0.0.5:5403","State":"Connect failed"}""")).State,
                Is.EqualTo(QDeviceState.Disconnected));

        void ParseQDevice_WhenNotAnObject_ShouldBeUnknown() =>
            Assert.That(QuorumRules.ParseQDevice(Json("[]")).State, Is.EqualTo(QDeviceState.Unknown));

        void MeansNotConfigured_ShouldRecognizeTheOldVersionError(string? message, bool expected) =>
            Assert.That(QuorumRules.MeansNotConfigured(message), Is.EqualTo(expected));

        void HasQuorum_WhenItDependsOnAnUnreadableQDevice_ShouldBeUnknown() =>
            Assert.That(QuorumRules.HasQuorum(2, 1, QDeviceState.Unknown), Is.Null);

        void NodeLossBreaksQuorum_WhenTwoNodesAndQDeviceUnreadable_ShouldBeUnknown() =>
            Assert.That(QuorumRules.NodeLossBreaksQuorum(2, 2, QDeviceState.Unknown), Is.Null);
    }

    private static void NodeLossBreaksQuorum_ShouldCountOneVotePerNodePlusQDeviceCas(int nodes, int online, QDeviceState qdevice, bool? expected) =>
        Assert.That(QuorumRules.NodeLossBreaksQuorum(nodes, online, qdevice), Is.EqualTo(expected));

    private static void Holds_ShouldAskForAStrictMajorityOfTheVotesCas(int present, int expected, bool holds) =>
        Assert.That(QuorumRules.Holds(present, expected), Is.EqualTo(holds));

    private static void HasQuorum_ShouldCountOneVotePerOnlineNodePlusTheQDeviceCas(int nodes, int online, QDeviceState qdevice, bool expected) =>
        Assert.That(QuorumRules.HasQuorum(nodes, online, qdevice), Is.EqualTo(expected));

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
