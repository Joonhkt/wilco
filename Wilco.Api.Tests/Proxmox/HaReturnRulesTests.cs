using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>VM return: leave HA maintenance, then migrate oneself once the node is online for HA.</summary>
[TestFixture]
public sealed class HaReturnRulesTests
{
    private static Dictionary<string, string> States(params (string Node, string State)[] states) =>
        states.ToDictionary(s => s.Node, s => s.State, StringComparer.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NodeStatus_WhenTheManagerStatusIsRead_ShouldGiveEachNodeState", NodeStatus_WhenTheManagerStatusIsRead_ShouldGiveEachNodeState),
            ("NodeStatus_WhenTheManagerStatusIsEmpty_ShouldReturnNull", NodeStatus_WhenTheManagerStatusIsEmpty_ShouldReturnNull),
            ("WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns (true, false, 2, true)", () => WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns(true, false, 2, true)),
            ("WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns (true, true, 2, false)", () => WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns(true, true, 2, false)),
            ("WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns (false, false, 2, false)", () => WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns(false, false, 2, false)),
            ("WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns (true, false, 0, false)", () => WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns(true, false, 0, false)),
            ("Ready_WhenTheManagerStillSeesTheNodeInMaintenance_ShouldWaitEvenIfTheLrmIsActive", Ready_WhenTheManagerStillSeesTheNodeInMaintenance_ShouldWaitEvenIfTheLrmIsActive),
            ("Ready_WhenTheManagerSeesTheNodeOnline_ShouldMigrate", Ready_WhenTheManagerSeesTheNodeOnline_ShouldMigrate),
            ("""Ready_WhenTheManagerIsUnreadable_ShouldFollowTheLrm ("maintenance", false)""", () => Ready_WhenTheManagerIsUnreadable_ShouldFollowTheLrm("maintenance", false)),
            ("""Ready_WhenTheManagerIsUnreadable_ShouldFollowTheLrm ("active", true)""", () => Ready_WhenTheManagerIsUnreadable_ShouldFollowTheLrm("active", true)),
            ("Ready_WhenNothingIsReadable_ShouldNotBlock", Ready_WhenNothingIsReadable_ShouldNotBlock));

        void NodeStatus_WhenTheManagerStatusIsRead_ShouldGiveEachNodeState()
        {
            using var json = JsonDocument.Parse("""{"manager_status":{"master_node":"pve1","node_status":{"pve1":"online","pve2":"maintenance"}}}""");

            var nodes = HaReturnRules.NodeStatus(json.RootElement);

            Assert.That(nodes, Is.EqualTo(States(("pve1", "online"), ("pve2", "maintenance"))));
        }

        void NodeStatus_WhenTheManagerStatusIsEmpty_ShouldReturnNull()
        {
            using var json = JsonDocument.Parse("{}");

            Assert.That(HaReturnRules.NodeStatus(json.RootElement), Is.Null);
        }

        void WaitReady_WhenTheJobTookTheNodeOutOfHaMaintenance_ShouldWaitBeforeTheReturns(bool haExit, bool kept, int moves, bool expected)
        {
            Assert.That(HaReturnRules.WaitReady(haExit, kept, moves), Is.EqualTo(expected));
        }

        void Ready_WhenTheManagerStillSeesTheNodeInMaintenance_ShouldWaitEvenIfTheLrmIsActive()
        {
            Assert.That(HaReturnRules.Ready(States(("pve2", "maintenance")), States(("pve2", "active")), "pve2"), Is.False);
        }

        void Ready_WhenTheManagerSeesTheNodeOnline_ShouldMigrate()
        {
            Assert.That(HaReturnRules.Ready(States(("pve2", "online")), null, "pve2"), Is.True);
        }

        void Ready_WhenTheManagerIsUnreadable_ShouldFollowTheLrm(string lrm, bool expected)
        {
            Assert.That(HaReturnRules.Ready(null, States(("pve2", lrm)), "pve2"), Is.EqualTo(expected));
        }

        void Ready_WhenNothingIsReadable_ShouldNotBlock()
        {
            Assert.That(HaReturnRules.Ready(null, null, "pve2"), Is.True);
        }
    }
}
