using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Zone by zone": groups by CRUSH location, split, order, and reasons for falling back to node by node (not read counts as no).</summary>
[TestFixture]
public sealed class ClusterZoneRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Groups_ShouldGatherTheNodesOfAPlaceCutLargeOnesAndKeepTheOrder", Groups_ShouldGatherTheNodesOfAPlaceCutLargeOnesAndKeepTheOrder),
            ("Verdict_ShouldFallBackToOneByOneAsSoonAsAnythingIsRefusedOrUnread", Verdict_ShouldFallBackToOneByOneAsSoonAsAnythingIsRefusedOrUnread),
            ("Guard_ShouldBlockTheWholeGroupUnlessQuorumCephAndEmptinessAreAllProven", Guard_ShouldBlockTheWholeGroupUnlessQuorumCephAndEmptinessAreAllProven),
            ("Changed_ShouldRefuseWithTheVerdictOfNowAsSoonAsAGroupIsNotTheOneSeen", Changed_ShouldRefuseWithTheVerdictOfNowAsSoonAsAGroupIsNotTheOneSeen));

        // The verdict redone at launch must be the one seen (preview, plan); otherwise nothing is launched and the new verdict is stated.
        void Changed_ShouldRefuseWithTheVerdictOfNowAsSoonAsAGroupIsNotTheOneSeen()
        {
            static ClusterZoneDto Zone(string name, bool together, string? reason = null, params string[] nodes) =>
                new() { Name = name, Nodes = nodes, Together = together, Reason = reason };
            ClusterZoneDto a = Zone("paris/salle-a", true, null, "a1", "a2"), b = Zone("paris/salle-b", true, null, "b1", "b2"), alone = Zone("x1", false, null, "x1");
            var aRam = a with { Together = false, Reason = "pas assez de RAM pour vider paris/salle-a d'un coup" };
            var aCeph = a with { Together = false, Reason = "Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup" };

            var unsafeNow = ClusterZoneRules.Changed([a, b, alone], [aCeph, b, alone]);
            var togetherNow = ClusterZoneRules.Changed([aRam, b], [a, b]);
            Assert.Multiple(() =>
            {
                Assert.That(ClusterZoneRules.Changed([a, b, alone], [a, b, alone]), Is.Null, "le même verdict");
                Assert.That(ClusterZoneRules.Changed([aRam, b], [aCeph, b]), Is.Null, "repli vu, repli maintenant : les gestes sont les mêmes, seule la raison change");
                Assert.That(ClusterZoneRules.Changed([a, b, alone], [a, b]), Is.Null, "un serveur seul ne fait pas un groupe");
                Assert.That(ClusterZoneRules.Changed([], [aRam, b with { Together = false }]), Is.Null, "rien vu (plan illisible), rien ensemble : les gestes d'un job sans l'option");
                Assert.That(ClusterZoneRules.Changed([], [aRam, b]), Is.Not.Null, "rien vu : jamais un groupe ensemble sans l'avoir montré");
                // Damaged input (group or server list null): an ordinary refusal, never an error.
                Assert.That(() => ClusterZoneRules.Changed([null!, a with { Nodes = null! }], [a, b]), Is.Not.Null);
                Assert.That(() => ClusterZoneRules.Changed([null!, a with { Nodes = null! }], [aRam]), Is.Null);
                Assert.That(unsafeNow, Does.StartWith("Zone par zone : le verdict a changé").And.Contain("rien n'est lancé"));
                Assert.That(unsafeNow, Does.Contain("\nparis/salle-a : nœud par nœud : Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup\nparis/salle-b : ensemble"),
                    "le verdict du moment, un groupe par ligne");
                Assert.That(togetherNow, Does.Contain("\nparis/salle-a : ensemble"), "vu nœud par nœud, ensemble maintenant : jamais lancé sans l'avoir montré");
                Assert.That(ClusterZoneRules.Changed([a, b], [b, a]), Is.Not.Null, "autre ordre de passage");
                Assert.That(ClusterZoneRules.Changed([a, b], [a with { Nodes = ["a1", "a3"] }, b]), Is.Not.Null, "autres serveurs");
                Assert.That(ClusterZoneRules.Changed([a, b], [alone]), Does.EndWith(": nœud par nœud"), "plus aucun groupe : dit aussi");
            });
        }

        void Groups_ShouldGatherTheNodesOfAPlaceCutLargeOnesAndKeepTheOrder()
        {
            var places = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["a1"] = ClusterZoneRules.Place("paris", "salle-a"), ["a2"] = ClusterZoneRules.Place("paris", "salle-a"),
                ["b1"] = ClusterZoneRules.Place("paris", "salle-b"), ["b2"] = ClusterZoneRules.Place("paris", "salle-b"),
                ["l1"] = ClusterZoneRules.Place("lyon", null), ["l2"] = ClusterZoneRules.Place("lyon", " "), ["l3"] = ClusterZoneRules.Place("lyon", null),
                ["x1"] = ClusterZoneRules.Place(null, "salle-a")
            };
            static string Show(IEnumerable<ClusterZoneGroup> groups) => string.Join(" | ", groups.Select(g => $"{g.Name}: {string.Join(",", g.Nodes)}"));

            var proposed = ClusterZoneRules.Groups(["a1", "a2", "b1", "b2", "l1", "l2", "l3", "x1"], places, 4, masterLast: "a2");
            var chosen = ClusterZoneRules.Groups(["b2", "x1", "a2", "b1", "a1"], places, 4);
            var cut = ClusterZoneRules.Groups(["l3", "l1", "l2", "a1"], places, 2);
            var unknown = ClusterZoneRules.Groups(["n1", "n2"], new Dictionary<string, string?>(), 4);

            Assert.Multiple(() =>
            {
                Assert.That(Show(proposed), Is.EqualTo("paris/salle-b: b1,b2 | lyon: l1,l2,l3 | x1: x1 | paris/salle-a: a1,a2"), "maître HA : son groupe en dernier");
                Assert.That(Show(chosen), Is.EqualTo("paris/salle-b: b1,b2 | x1: x1 | paris/salle-a: a1,a2"), "ordre choisi : celui du premier nœud de chaque groupe");
                Assert.That(Show(cut), Is.EqualTo("lyon (1/2): l1,l2 | lyon (2/2): l3 | paris/salle-a: a1"), "coupé par nom ; un nœud à traiter seul dans sa zone");
                Assert.That(Show(unknown), Is.EqualTo("n1: n1 | n2: n2"), "sans emplacement : chacun seul");
                Assert.That(ClusterZoneRules.Groups(["l1", "l2", "l3"], places, 0).Select(g => g.Nodes.Count), Is.EqualTo(new[] { 2, 1 }), "jamais moins de 2");
            });
        }

        // Zone guard, just before sending the restarts: nothing passes without proof (unknown counts as no, unlike a single node).
        void Guard_ShouldBlockTheWholeGroupUnlessQuorumCephAndEmptinessAreAllProven()
        {
            var zone = new ClusterZoneGroup("paris/salle-a", ["a1", "a2"]);
            var quorum = new QuorumDto { Nodes = 4, OnlineNodes = 4, QDevice = QDeviceState.Connected, QDeviceHost = "10.0.0.5", HasQuorum = true, NodeLossBreaksQuorum = false };
            (MaintenanceCheckStatus, string) healthy = (MaintenanceCheckStatus.Ok, "HEALTH_OK, 161 PG active+clean."), degraded = (MaintenanceCheckStatus.Blocking, "11 PG pas active+clean.");
            CephStopVerdict yes = new(CephStopAnswer.Yes, null), unread = new(CephStopAnswer.Unknown, "pas de clé SSH"), no = new(CephStopAnswer.No, "2 PGs would become offline");
            CephStopReading Stop(CephStopVerdict osds, CephStopVerdict monitors) => new(osds, monitors, yes, [1, 2, 3, 4], ["a1"], [], true);
            var empty = new Dictionary<string, int> { ["a1"] = 0, ["a2"] = 0 };
            (string Name, bool? Breaks, bool Ceph, (MaintenanceCheckStatus, string)? Precheck, CephStopReading? Stop, Dictionary<string, int> Running, bool Passes, string Says)[] cases =
            [
                ("tout est prouvé", false, true, healthy, Stop(yes, yes), empty, true, "Ceph accepte l'arrêt de paris/salle-a."),
                ("sans Ceph : quorum et nœuds vides", false, false, null, null, empty, true, "paris/salle-a"),
                ("le quorum tomberait", true, true, healthy, Stop(yes, yes), empty, false, "paris/salle-a"),
                ("quorum inconnu : non", null, true, healthy, Stop(yes, yes), empty, false, "QDevice"),
                ("Ceph illisible", false, true, null, Stop(yes, yes), empty, false, "illisible"),
                ("PG dégradés : Ceph pas interrogé, bloqué", false, true, degraded, null, empty, false, "11 PG pas active+clean."),
                ("OSD refusés ensemble", false, true, healthy, Stop(no, yes), empty, false, "2 PGs would become offline"),
                ("réponse pas lue : non", false, true, healthy, Stop(yes, unread), empty, false, "arrêt sûr non vérifié : pas de clé SSH."),
                ("réponse absente : non", false, true, healthy, null, empty, false, "arrêt sûr non vérifié"),
                ("un serveur pas vide", false, true, healthy, Stop(yes, yes), new Dictionary<string, int> { ["a1"] = 0, ["a2"] = 2 }, false, "a2 n'est pas vide : 2 VM en marche.")
            ];

            Assert.Multiple(() =>
            {
                foreach (var c in cases)
                {
                    var (status, message) = ClusterZoneRules.Guard(zone, quorum, c.Breaks, c.Ceph, c.Precheck, null, c.Stop, c.Running);

                    Assert.That(status != MaintenanceCheckStatus.Blocking, Is.EqualTo(c.Passes), $"{c.Name} : {message}");
                    Assert.That(message, Does.Contain(c.Says), c.Name);
                }
            });
        }

        void Verdict_ShouldFallBackToOneByOneAsSoonAsAnythingIsRefusedOrUnread()
        {
            var zone = new ClusterZoneGroup("paris/salle-a", ["a1", "a2"]);
            CephStopVerdict yes = new(CephStopAnswer.Yes, null), unread = new(CephStopAnswer.Unknown, "script trop ancien"), no = new(CephStopAnswer.No, "3 PGs would become offline");
            CephStopReading Stop(CephStopVerdict osds, CephStopVerdict monitors, CephStopVerdict mds) => new(osds, monitors, mds, [1, 2, 3, 4], ["a1"], [], true);
            (string Name, ClusterZoneGroup Group, bool Entry, bool? Quorum, CephStopReading? Stop, bool Ceph, bool Fits, bool Together, string? Reason)[] cases =
            [
                ("tout tient", zone, false, false, Stop(yes, yes, yes), true, true, true, null),
                ("sans Ceph : le quorum et la RAM suffisent", zone, false, false, null, false, true, true, null),
                ("MDS sans secours : ne compte pas", zone, false, false, Stop(yes, yes, no), true, true, true, null),
                ("un nœud seul : rien à dire", new ClusterZoneGroup("x1", ["x1"]), true, true, null, true, false, false, null),
                ("toutes les entrées", zone, true, true, Stop(no, no, no), true, false, false, "paris/salle-a porte toutes les entrées"),
                ("quorum perdu", zone, false, true, Stop(no, yes, yes), true, false, false, "le quorum ne tiendrait pas sans paris/salle-a"),
                ("quorum inconnu : non", zone, false, null, Stop(yes, yes, yes), true, true, false, "quorum non vérifié sans paris/salle-a"),
                ("OSD refusés ensemble", zone, false, false, Stop(no, yes, yes), true, true, false, "Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup"),
                ("moniteurs refusés ensemble", zone, false, false, Stop(yes, no, yes), true, true, false, "Ceph refuse d'arrêter toute la zone paris/salle-a d'un coup"),
                ("Ceph pas lu : non", zone, false, false, Stop(yes, unread, yes), true, true, false, "arrêt sûr non vérifié : script trop ancien"),
                ("Ceph là, pas de réponse : non", zone, false, false, null, true, true, false, "arrêt sûr non vérifié : "),
                ("RAM", zone, false, false, Stop(yes, yes, yes), true, false, false, "pas assez de RAM pour vider paris/salle-a d'un coup")
            ];

            Assert.Multiple(() =>
            {
                foreach (var c in cases)
                {
                    var (together, reason) = ClusterZoneRules.Verdict(c.Group, c.Entry, c.Quorum, c.Stop, c.Ceph, c.Fits);

                    Assert.That(together, Is.EqualTo(c.Together), c.Name);
                    // Raw Ceph response (in English): on hover only, never in the reason.
                    Assert.That(reason ?? "", Does.Not.Contain("PGs"), c.Name);
                    if (c.Stop is { } stop && (stop.Osds.Answer == CephStopAnswer.No || stop.Monitors.Answer == CephStopAnswer.No) && c.Ceph)
                        Assert.That(ClusterZoneRules.CephDetail(stop), Does.Contain("3 PGs would become offline"), c.Name);
                    if (c.Reason is null)
                        Assert.That(reason, Is.Null, c.Name);
                    else
                        Assert.That(reason, Does.Contain(c.Reason), c.Name);
                }
            });
        }
    }
}
