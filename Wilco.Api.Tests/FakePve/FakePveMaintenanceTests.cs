using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Maintenance of a node in the fake Proxmox: a stopped node stays offline until it is powered on again (uptime reset), HA
///     maintenance is set and lifted live (the person who runs "ha-manager crm-command node-maintenance").
/// </summary>
[TestFixture]
public sealed class FakePveMaintenanceTests
{
    private const string Node = "pve-node-03";

    private static FakePveState State(TimeSpan? powerOn = null) =>
        new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero, PowerOnAfterShutdown = powerOn });

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeCommand_WhenATaskRunsOnTheNode_ShouldCutItAndRefuseRequestsUntilTheNodeIsBack", NodeCommand_WhenATaskRunsOnTheNode_ShouldCutItAndRefuseRequestsUntilTheNodeIsBack),
            ("HaStatus_WhenSetHaMaintenance_ShouldShowMaintenanceModeThenClearIt", HaStatus_WhenSetHaMaintenance_ShouldShowMaintenanceModeThenClearIt),
            ("NodeCommand_WhenShutdownWithoutPowerOn_ShouldStayOffline", NodeCommand_WhenShutdownWithoutPowerOn_ShouldStayOffline),
            ("NodeCommand_WhenTheDemoPowersTheNodeBackOn_ShouldReturnAfterTheDelay", NodeCommand_WhenTheDemoPowersTheNodeBackOn_ShouldReturnAfterTheDelay),
            ("PowerOn_WhenAnHaVmWasStoppedByTheHa_ShouldLeaveItStoppedDespiteOnboot", PowerOn_WhenAnHaVmWasStoppedByTheHa_ShouldLeaveItStoppedDespiteOnboot),
            ("PowerOn_WhenNodeOff_ShouldComeBackWithFreshUptime", PowerOn_WhenNodeOff_ShouldComeBackWithFreshUptime));

        void NodeCommand_WhenATaskRunsOnTheNode_ShouldCutItAndRefuseRequestsUntilTheNodeIsBack()
        {
            // Like Proxmox: a task of the node dies with it ("unexpected status" on its return, without effect) and any request targeting it
            // fails (595) while it is off; the application's task follow-up experiences it that way.
            var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.FromMinutes(5) });
            var guest = state.Resources().First(r => r["type"] is "qemu" && (string?)r["node"] == Node && (string?)r["status"] == "running");
            var vmId = Convert.ToInt32(guest["vmid"], System.Globalization.CultureInfo.InvariantCulture);
            var upid = state.Power(state.Guest(Node, "qemu", vmId), "reboot", 60);

            state.NodeCommand(Node, "shutdown");
            var offline = state.IsOffline(Node);
            state.PowerOn(Node);

            Assert.Multiple(() =>
            {
                Assert.That(offline, Is.True, "requêtes vers le nœud refusées (595)");
                Assert.That(state.IsOffline(Node), Is.False);
                Assert.That(state.TaskStatus(Node, upid)["exitstatus"], Is.EqualTo("unexpected status"));
            });
        }

        void HaStatus_WhenSetHaMaintenance_ShouldShowMaintenanceModeThenClearIt()
        {
            var state = State();

            state.SetHaMaintenance(Node, true);
            var on = Lrm(state);
            state.SetHaMaintenance(Node, false);
            var off = Lrm(state);

            Assert.Multiple(() =>
            {
                Assert.That(on, Does.StartWith($"{Node} (maintenance mode,"), "format réel du LRM");
                Assert.That(off, Does.Not.Contain("maintenance"));
            });
        }

        void NodeCommand_WhenShutdownWithoutPowerOn_ShouldStayOffline()
        {
            var state = State();

            state.NodeCommand(Node, "shutdown");

            Assert.Multiple(() =>
            {
                Assert.That(Online(state), Is.False, "un nœud arrêté ne revient pas seul");
                Assert.That(Uptime(state), Is.Zero);
                Assert.That(Throws(() => state.NodeCommand(Node, "shutdown")), Does.Contain("offline"), "hors ligne : plus de commande");
            });
        }

        void NodeCommand_WhenTheDemoPowersTheNodeBackOn_ShouldReturnAfterTheDelay()
        {
            var state = State(powerOn: TimeSpan.FromMilliseconds(100));

            state.NodeCommand(Node, "shutdown");
            var off = Online(state);
            var limit = DateTime.UtcNow.AddSeconds(10);
            while (!Online(state) && DateTime.UtcNow < limit)
                Thread.Sleep(10);

            Assert.Multiple(() =>
            {
                Assert.That(off, Is.False);
                Assert.That(Online(state), Is.True, "la démo joue la personne qui rallume le nœud");
            });
        }

        void PowerOn_WhenAnHaVmWasStoppedByTheHa_ShouldLeaveItStoppedDespiteOnboot()
        {
            var state = State();
            var guest = state.Resources().Where(r => r["type"] is "qemu" && r["node"] is Node && r["status"] is "running" && r["template"] is 0)
                .Select(r => state.Guest(Node, "qemu", (int)r["vmid"]!)).First();
            guest.Config["onboot"] = "1";
            state.SetHa(guest.Sid, "stopped", null, create: true);
            guest.Status = "stopped";

            state.NodeCommand(Node, "shutdown");
            state.PowerOn(Node);

            Assert.That(guest.Status, Is.EqualTo("stopped"), "sous HA, onboot ne compte pas : la HA la veut arrêtée");
        }

        void PowerOn_WhenNodeOff_ShouldComeBackWithFreshUptime()
        {
            var state = State();
            state.NodeCommand(Node, "shutdown");

            state.PowerOn(Node);

            Assert.Multiple(() =>
            {
                Assert.That(Online(state), Is.True);
                Assert.That(Uptime(state), Is.LessThan(5), "uptime remis à zéro");
            });
        }
    }

    private static Dictionary<string, object?> NodeEntry(FakePveState state) =>
        state.Resources().Single(r => r["type"] is "node" && (string?)r["node"] == Node);

    private static bool Online(FakePveState state) => (string?)NodeEntry(state)["status"] == "online";

    private static long Uptime(FakePveState state) => Convert.ToInt64(NodeEntry(state)["uptime"], System.Globalization.CultureInfo.InvariantCulture);

    private static string? Lrm(FakePveState state) => (string?)state.HaStatus().Single(s => (string?)s["id"] == "lrm:" + Node)["status"];

    private static string Throws(Action action)
    {
        try
        {
            action();
            return "";
        }
        catch (FakePveException ex)
        {
            return ex.Message;
        }
    }
}
