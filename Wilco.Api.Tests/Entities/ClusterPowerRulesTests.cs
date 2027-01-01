using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Full cluster shutdown and restart: boot order, groups, entry node last, refusals.</summary>
[TestFixture]
public sealed class ClusterPowerRulesTests
{
    private static ClusterPowerGuestDto Guest(int vmId, int? order) => new() { VmId = vmId, Name = $"vm{vmId}", Node = "pve1", Order = order };

    private static readonly (string? startup, int? expected)[] StartupOrder_ShouldReadTheOrderOfTheStartupOptionCases =
    [
        (null, null),
        ("", null),
        ("order=2", 2),
        ("order=3,up=30,down=60", 3),
        ("up=30,order=1", 1),
        ("4", 4),
        ("up=30", null),
        ("order=x", null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("QuorumBack_ShouldGoOnAsSoonAsQuorateAndNameTheAbsentNodes", QuorumBack_ShouldGoOnAsSoonAsQuorateAndNameTheAbsentNodes),
            ("StartupOrder_ShouldReadTheOrderOfTheStartupOption", StartupOrder_ShouldReadTheOrderOfTheStartupOption),
            ("BlocksPower_WhenAJobMovesGuests_ShouldBlockTheClusterShutdown", BlocksPower_WhenAJobMovesGuests_ShouldBlockTheClusterShutdown),
            ("ShutdownBlocked_ShouldRefuseWhenAlreadyStoppedUnreachableOrBusy", ShutdownBlocked_ShouldRefuseWhenAlreadyStoppedUnreachableOrBusy),
            ("Interrupted_ShouldBeTrueOnlyWhenTheLastShutdownEndedBeforeItsLastStep", Interrupted_ShouldBeTrueOnlyWhenTheLastShutdownEndedBeforeItsLastStep),
            ("Remaining_ShouldBeTrueOnlyWhenTheLastPowerUpReachedItsLastStep", Remaining_ShouldBeTrueOnlyWhenTheLastPowerUpReachedItsLastStep),
            ("AfterStart_ShouldKeepOnlyTheSameVmsThatDoNotRun", AfterStart_ShouldKeepOnlyTheSameVmsThatDoNotRun),
            ("HaIdle_ShouldWaitUntilNoNodeHasAnActiveHaAgent", HaIdle_ShouldWaitUntilNoNodeHasAnActiveHaAgent),
            ("WilcoGuest_WhenTheWilcoAddressIsARunningVmAddress_ShouldNameThatVm", WilcoGuest_WhenTheWilcoAddressIsARunningVmAddress_ShouldNameThatVm),
            ("ShutdownGroups_ShouldReverseTheStartOrder", ShutdownGroups_ShouldReverseTheStartOrder),
            ("NodeOrder_ShouldPutTheEntryNodeLast", NodeOrder_ShouldPutTheEntryNodeLast),
            ("OsdsBack_ShouldOnlyWaitForTheOsdsOfThePresentNodes", OsdsBack_ShouldOnlyWaitForTheOsdsOfThePresentNodes),
            ("StartBlocked_ShouldRefuseWhenNothingWasStoppedByTheWilco", StartBlocked_ShouldRefuseWhenNothingWasStoppedByTheWilco),
            ("NodeOrder_WhenTheEntryNodeIsUnknown_ShouldStopTheLastOnlineNodeLast", NodeOrder_WhenTheEntryNodeIsUnknown_ShouldStopTheLastOnlineNodeLast),
            ("OsdsBack_WhenAnOsdWasOutBeforeTheShutdown_ShouldNotWaitForIt", OsdsBack_WhenAnOsdWasOutBeforeTheShutdown_ShouldNotWaitForIt),
            ("StartGroups_ShouldGoFromTheSmallestOrderToTheLargestThenThoseWithoutOrder", StartGroups_ShouldGoFromTheSmallestOrderToTheLargestThenThoseWithoutOrder),
            ("EntryNode_WhenTheApiNameResolvesToANodeAddress_ShouldFindThatNode", EntryNode_WhenTheApiNameResolvesToANodeAddress_ShouldFindThatNode),
            ("ShutdownGroups_WhenNoGuest_ShouldBeEmpty", ShutdownGroups_WhenNoGuest_ShouldBeEmpty),
            ("""EntryNode_ShouldFindTheNodeBehindTheApiAddress ("https://10.0.100.12:8006", "pve2")""", () => EntryNode_ShouldFindTheNodeBehindTheApiAddress("https://10.0.100.12:8006", "pve2")),
            ("""EntryNode_ShouldFindTheNodeBehindTheApiAddress ("https://pve3:8006", "pve3")""", () => EntryNode_ShouldFindTheNodeBehindTheApiAddress("https://pve3:8006", "pve3")),
            ("""EntryNode_ShouldFindTheNodeBehindTheApiAddress ("https://pve1.example.com:8006/", "pve1")""", () => EntryNode_ShouldFindTheNodeBehindTheApiAddress("https://pve1.example.com:8006/", "pve1")),
            ("""EntryNode_ShouldFindTheNodeBehindTheApiAddress ("https://proxmox.example.com:8006", null)""", () => EntryNode_ShouldFindTheNodeBehindTheApiAddress("https://proxmox.example.com:8006", null)),
            ("EntryNode_ShouldFindTheNodeBehindTheApiAddress (null, null)", () => EntryNode_ShouldFindTheNodeBehindTheApiAddress(null, null)),
            ("CephFlags_ShouldBeThoseOfTheProxmoxCephClusterShutdownProcedure", CephFlags_ShouldBeThoseOfTheProxmoxCephClusterShutdownProcedure),
            ("MissingFlags_ShouldOnlySetThoseNotAlreadySet", MissingFlags_ShouldOnlySetThoseNotAlreadySet),
            ("""BusyVms_WhenCounted_ShouldAgreeWithTheNumber (1, "une VM allumée")""", () => BusyVms_WhenCounted_ShouldAgreeWithTheNumber(1, "une VM allumée")),
            ("""BusyVms_WhenCounted_ShouldAgreeWithTheNumber (2, "2 VM allumées")""", () => BusyVms_WhenCounted_ShouldAgreeWithTheNumber(2, "2 VM allumées")));

        void QuorumBack_ShouldGoOnAsSoonAsQuorateAndNameTheAbsentNodes()
        {
            var waiting = ClusterPowerRules.QuorumBack(false, [("pve1", true), ("pve3", false), ("pve2", false)]);
            var partial = ClusterPowerRules.QuorumBack(true, [("pve1", true), ("pve3", false), ("pve2", true)]);
            var all = ClusterPowerRules.QuorumBack(true, [("pve1", true), ("pve2", true)]);

            Assert.Multiple(() =>
            {
                Assert.That(waiting.Done, Is.False);
                Assert.That(waiting.Message, Does.Contain("1 sur 3"));
                Assert.That(partial.Done, Is.True, "un nœud mort ne bloque pas");
                Assert.That(partial.Absent, Is.EqualTo(new[] { "pve3" }));
                Assert.That(all.Done, Is.True);
                Assert.That(all.Absent, Is.Empty);
                Assert.That(ClusterPowerRules.QuorumBack(null, []).Done, Is.False, "rien de lu : pas encore");
            });
        }

        void StartupOrder_ShouldReadTheOrderOfTheStartupOption()
        {
            var fautes = new List<string>();
            foreach (var (startup, expected) in StartupOrder_ShouldReadTheOrderOfTheStartupOptionCases)
            {
                try { Check(startup, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({startup}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? startup, int? expected)
            {
                Assert.That(ClusterPowerRules.StartupOrder(startup), Is.EqualTo(expected));
            }
        }

        void BlocksPower_WhenAJobMovesGuests_ShouldBlockTheClusterShutdown()
        {
            var fautes = new List<string>();
            foreach (var (tool, expected) in BlocksPower_WhenAJobMovesGuests_ShouldBlockTheClusterShutdownCases)
            {
                try { Check(tool, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({tool}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string tool, bool expected)
            {
                Assert.That(ClusterPowerRules.BlocksPower(tool), Is.EqualTo(expected));
            }
        }

        void ShutdownBlocked_ShouldRefuseWhenAlreadyStoppedUnreachableOrBusy()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.ShutdownBlocked(false, false, true, null, null), Is.Null);
                Assert.That(ClusterPowerRules.ShutdownBlocked(true, false, true, null, null), Does.Contain("Remettre en route"));
                Assert.That(ClusterPowerRules.ShutdownBlocked(true, true, true, null, null), Is.Null, "arrêt interrompu : à reprendre");
                Assert.That(ClusterPowerRules.ShutdownBlocked(false, false, false, null, null), Is.Not.Null);
                Assert.That(ClusterPowerRules.ShutdownBlocked(false, false, true, "Maintenance de pve1", null), Does.Contain("Maintenance de pve1"));
                Assert.That(ClusterPowerRules.ShutdownBlocked(false, false, true, null, "wilco (120)"), Does.Contain("wilco (120)"));
            });
        }

        void Interrupted_ShouldBeTrueOnlyWhenTheLastShutdownEndedBeforeItsLastStep()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.Interrupted(true, true, true, JobState.Error), Is.True);
                Assert.That(ClusterPowerRules.Interrupted(true, true, true, JobState.Pending), Is.True, "dernière étape jamais lancée");
                Assert.That(ClusterPowerRules.Interrupted(true, true, true, JobState.Ok), Is.False, "arrêt allé au bout");
                Assert.That(ClusterPowerRules.Interrupted(true, true, false, JobState.Pending), Is.False, "arrêt encore en cours");
                Assert.That(ClusterPowerRules.Interrupted(true, false, true, JobState.Error), Is.False, "dernier job : la remise en route");
                Assert.That(ClusterPowerRules.Interrupted(false, true, true, JobState.Error), Is.False, "rien de gardé");
            });
        }

        void Remaining_ShouldBeTrueOnlyWhenTheLastPowerUpReachedItsLastStep()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.Remaining(true, false, true, JobState.Warning), Is.True);
                Assert.That(ClusterPowerRules.Remaining(true, false, true, JobState.Pending), Is.False, "remise en route coupée");
                Assert.That(ClusterPowerRules.Remaining(true, false, false, JobState.Pending), Is.False, "remise en route en cours");
                Assert.That(ClusterPowerRules.Remaining(true, true, true, JobState.Ok), Is.False, "dernier job : l'arrêt");
                Assert.That(ClusterPowerRules.Remaining(false, false, true, JobState.Ok), Is.False, "rien de gardé");
            });
        }

        void AfterStart_ShouldKeepOnlyTheSameVmsThatDoNotRun()
        {
            ClusterPowerGuestDto Kept(int id, string name) => new() { VmId = id, Name = name, Type = GuestType.Qemu, Node = "pve1" };
            GuestSummary Now(int id, string name, string status, GuestType type = GuestType.Qemu) =>
                new() { DatacenterId = "dc", DatacenterName = "dc", VmId = id, Name = name, Type = type, Node = "pve1", Status = status };

            var (left, running) = ClusterPowerRules.AfterStart(
                [Kept(100, "a"), Kept(101, "b"), Kept(102, "c"), Kept(103, "d"), Kept(104, "e"), Kept(105, "f")],
                [
                    Now(100, "a", "running"), Now(101, "b", "stopped"), Now(102, "other", "stopped"), Now(104, "qemu-104", "unknown"),
                    Now(105, "f", "running", GuestType.Lxc)
                ]);

            Assert.Multiple(() =>
            {
                Assert.That(left.Select(g => g.VmId), Is.EqualTo(new[] { 101, 104 }), "arrêtée, ou nom pas encore publié ; ni la remplacée ni l'absente");
                Assert.That(running, Is.EqualTo(1));
            });
        }

        void HaIdle_ShouldWaitUntilNoNodeHasAnActiveHaAgent()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.HaIdle(new Dictionary<string, string> { ["pve1"] = "idle", ["pve2"] = "active" }).Done, Is.False);
                Assert.That(ClusterPowerRules.HaIdle(new Dictionary<string, string> { ["pve1"] = "idle", ["pve2"] = "active" }).Message, Does.Contain("pve2"));
                Assert.That(ClusterPowerRules.HaIdle(new Dictionary<string, string> { ["pve1"] = "idle", ["pve2"] = "wait_for_agent_lock" }).Done, Is.True);
                Assert.That(ClusterPowerRules.HaIdle(new Dictionary<string, string>()).Done, Is.True, "pas de HA");
                Assert.That(ClusterPowerRules.HaIdle(null).Done, Is.False, "HA illisible : pas encore");
            });
        }

        void WilcoGuest_WhenTheWilcoAddressIsARunningVmAddress_ShouldNameThatVm()
        {
            IReadOnlyList<(int VmId, string Name, IReadOnlyList<string> Ips)> guests =
                [(101, "web", ["10.0.0.5"]), (120, "wilco", ["172.21.3.9", "172.21.3.2"])];

            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.WilcoGuest("172.21.3.2", guests), Is.EqualTo("wilco (120)"));
                Assert.That(ClusterPowerRules.WilcoGuest("172.21.3.3", guests), Is.Null);
                Assert.That(ClusterPowerRules.WilcoGuest(null, guests), Is.Null, "adresse de wilco inconnue");
            });
        }

        void ShutdownGroups_ShouldReverseTheStartOrder()
        {
            var groups = ClusterPowerRules.ShutdownGroups([Guest(105, null), Guest(101, 2), Guest(103, 1), Guest(102, 2)]);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g[0].Order), Is.EqualTo(new int?[] { null, 2, 1 }), "sans ordre d'abord, puis du plus grand au plus petit");
                Assert.That(ClusterPowerRules.ShutdownOrder([Guest(103, 1), Guest(105, null)]).Select(g => g.VmId), Is.EqualTo(new[] { 105, 103 }));
                Assert.That(ClusterPowerRules.StartOrder([Guest(105, null), Guest(103, 1)]).Select(g => g.VmId), Is.EqualTo(new[] { 103, 105 }));
            });
        }

        void NodeOrder_ShouldPutTheEntryNodeLast()
        {
            var order = ClusterPowerRules.NodeOrder([("pve1", true), ("pve3", true), ("pve2", false)], "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(order.Select(n => n.Name), Is.EqualTo(new[] { "pve2", "pve3", "pve1" }));
                Assert.That(order[^1].Entry, Is.True);
                Assert.That(order[0].Online, Is.False);
            });
        }

        void OsdsBack_ShouldOnlyWaitForTheOsdsOfThePresentNodes()
        {
            IReadOnlyList<(string Host, bool Up, bool In)> osds = [("pve1", true, true), ("pve1", true, true), ("pve2", false, true), ("pve3", false, true)];

            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.OsdsBack(osds, ["pve3"]), Is.EqualTo((false, 2, 3)));
                Assert.That(ClusterPowerRules.OsdsBack(osds, ["pve2", "pve3"]), Is.EqualTo((true, 2, 2)));
                Assert.That(ClusterPowerRules.OsdsBack([], []).Done, Is.False, "rien de lu : pas encore");
            });
        }

        void StartBlocked_ShouldRefuseWhenNothingWasStoppedByTheWilco()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClusterPowerRules.StartBlocked(true, null), Is.Null);
                Assert.That(ClusterPowerRules.StartBlocked(false, null), Is.Not.Null);
                Assert.That(ClusterPowerRules.StartBlocked(true, "Arrêt complet du cluster lab"), Does.Contain("Arrêt complet"));
            });
        }

        void NodeOrder_WhenTheEntryNodeIsUnknown_ShouldStopTheLastOnlineNodeLast()
        {
            var order = ClusterPowerRules.NodeOrder([("pve1", true), ("pve3", false), ("pve2", true)], null);

            Assert.Multiple(() =>
            {
                Assert.That(order.Select(n => n.Name), Is.EqualTo(new[] { "pve1", "pve3", "pve2" }));
                Assert.That(order.Where(n => n.Entry).Select(n => n.Name), Is.EqualTo(new[] { "pve2" }), "un seul éteint en dernier, en ligne");
            });
        }

        void OsdsBack_WhenAnOsdWasOutBeforeTheShutdown_ShouldNotWaitForIt()
        {
            // Dead disk taken out of the cluster before the shutdown: it never comes back, Ceph must still be resumed.
            IReadOnlyList<(string Host, bool Up, bool In)> osds = [("pve1", true, true), ("pve2", true, true), ("pve2", false, false)];

            Assert.That(ClusterPowerRules.OsdsBack(osds, []), Is.EqualTo((true, 2, 2)));
        }

        void StartGroups_ShouldGoFromTheSmallestOrderToTheLargestThenThoseWithoutOrder()
        {
            var groups = ClusterPowerRules.StartGroups([Guest(105, null), Guest(101, 2), Guest(103, 1), Guest(102, 2), Guest(104, null)]);

            Assert.That(groups.Select(g => g.Select(x => x.VmId)), Is.EqualTo(new[] { new[] { 103 }, new[] { 101, 102 }, new[] { 104, 105 } }));
        }

        void EntryNode_WhenTheApiNameResolvesToANodeAddress_ShouldFindThatNode() =>
            Assert.That(ClusterPowerRules.EntryNode("https://proxmox.example.com:8006", [("pve1", "10.0.100.11"), ("pve2", "10.0.100.12")], ["10.0.100.12"]),
                Is.EqualTo("pve2"));

        void ShutdownGroups_WhenNoGuest_ShouldBeEmpty() =>
            Assert.That(ClusterPowerRules.ShutdownGroups([]), Is.Empty);

        void EntryNode_ShouldFindTheNodeBehindTheApiAddress(string? url, string? expected) =>
            Assert.That(ClusterPowerRules.EntryNode(url, [("pve1", "10.0.100.11"), ("pve2", "10.0.100.12"), ("pve3", "10.0.100.13")]), Is.EqualTo(expected));

        void CephFlags_ShouldBeThoseOfTheProxmoxCephClusterShutdownProcedure() =>
            Assert.That(ClusterPowerRules.CephFlags, Is.EquivalentTo(new[] { "noout", "norecover", "norebalance", "nobackfill", "nodown", "pause" }));

        void MissingFlags_ShouldOnlySetThoseNotAlreadySet() =>
            Assert.That(ClusterPowerRules.MissingFlags(new HashSet<string> { "noout", "pause" }), Is.EqualTo(new[] { "norecover", "norebalance", "nobackfill", "nodown" }));

        void BusyVms_WhenCounted_ShouldAgreeWithTheNumber(int count, string expected) =>
            Assert.That(GuestStopRules.BusyVms(count), Is.EqualTo(expected));
    }

    private static readonly (string tool, bool expected)[] BlocksPower_WhenAJobMovesGuests_ShouldBlockTheClusterShutdownCases =
    [
        (ToolIds.Rebalance, true),
        (ToolIds.Migration, true),
        (ToolIds.Evacuate, true),
        (ToolIds.ReturnGuests, true),
        (ToolIds.ClusterPower, true),
        (ToolIds.BulkPower, false),
    ];

    [Test]
    public void IsShutdownTitle_WhenTheJobWasLaunchedInAnotherLanguage_ShouldStillSeeAShutdown()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterPowerRules.IsShutdownTitle("Arrêt complet du cluster Labo", "Labo"), Is.True);
            Assert.That(ClusterPowerRules.IsShutdownTitle("Full shutdown of cluster Labo", "Labo"), Is.True, "lancé en anglais, lu en français");
            Assert.That(ClusterPowerRules.IsShutdownTitle("Restart of Labo after shutdown", "Labo"), Is.False);
            Assert.That(ClusterPowerRules.IsShutdownTitle("Remise en route de Labo après arrêt", "Labo"), Is.False);
            Assert.That(ClusterPowerRules.IsShutdownTitle("Full shutdown of cluster Autre", "Labo"), Is.False);
            Assert.That(ClusterPowerRules.IsShutdownTitle(null, "Labo"), Is.False);
        });
    }
}
