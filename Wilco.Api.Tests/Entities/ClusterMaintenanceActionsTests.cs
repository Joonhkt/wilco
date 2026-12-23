using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Action of the whole-cluster maintenance: operations of each server, servers handled, compatibility.</summary>
[TestFixture]
public sealed class ClusterMaintenanceActionsTests
{
    private static ClusterUpdateNodeDto Node(string name, int packages = 0, bool online = true, bool rebooted = false) =>
        new() { Node = name, Online = online, Packages = packages, Rebooted = rebooted };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Operations_WhenMoveOnly_ShouldPlanNeitherUpdateNorReboot", Operations_WhenMoveOnly_ShouldPlanNeitherUpdateNorReboot),
            ("ToDo_WhenMoveOnly_ShouldTakeEveryOnlineNodeEvenUpToDate", ToDo_WhenMoveOnly_ShouldTakeEveryOnlineNodeEvenUpToDate),
            ("Of_WhenOnlyRebootOnlyIsGiven_ShouldReadReboot", Of_WhenOnlyRebootOnlyIsGiven_ShouldReadReboot),
            ("RebootOnly_WhenSetOnTheRequest_ShouldMapToTheRebootAction", RebootOnly_WhenSetOnTheRequest_ShouldMapToTheRebootAction),
            ("Operations_WhenRebootOrUpdate_ShouldKeepTheirGestures", Operations_WhenRebootOrUpdate_ShouldKeepTheirGestures),
            ("Operations_WhenMoveOnlyNormalized_ShouldAddNoUpdateNorReboot", Operations_WhenMoveOnlyNormalized_ShouldAddNoUpdateNorReboot),
            ("Operations_WhenKeepMoved_ShouldDropTheReturn", Operations_WhenKeepMoved_ShouldDropTheReturn),
            ("Preset_WhenMove_ShouldGiveMoveOnly", Preset_WhenMove_ShouldGiveMoveOnly));

        void Operations_WhenMoveOnly_ShouldPlanNeitherUpdateNorReboot()
        {
            var operations = ClusterMaintenanceActions.Operations(ClusterMaintenanceAction.MoveOnly);
            Assert.Multiple(() =>
            {
                Assert.That(operations.HasFlag(MaintenanceOperations.Update), Is.False);
                Assert.That(operations.HasFlag(MaintenanceOperations.Reboot), Is.False);
                Assert.That(operations.HasFlag(MaintenanceOperations.Shutdown), Is.False);
                Assert.That(operations, Is.EqualTo(MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Control
                                                   | MaintenanceOperations.HaExit | MaintenanceOperations.Return));
            });
        }

        void ToDo_WhenMoveOnly_ShouldTakeEveryOnlineNodeEvenUpToDate() =>
            Assert.Multiple(() =>
            {
                Assert.That(ClusterMaintenanceActions.ToDo(ClusterMaintenanceAction.MoveOnly, Node("pve1")), Is.True);
                Assert.That(ClusterMaintenanceActions.ToDo(ClusterMaintenanceAction.MoveOnly, Node("pve2", rebooted: true)), Is.True);
                Assert.That(ClusterMaintenanceActions.ToDo(ClusterMaintenanceAction.MoveOnly, Node("pve3", online: false)), Is.False);
                Assert.That(ClusterMaintenanceActions.ToDo(ClusterMaintenanceAction.Update, Node("pve1")), Is.False, "à jour : passé");
            });

        void Of_WhenOnlyRebootOnlyIsGiven_ShouldReadReboot() =>
            Assert.Multiple(() =>
            {
                Assert.That(ClusterMaintenanceActions.Of(null, rebootOnly: true), Is.EqualTo(ClusterMaintenanceAction.Reboot));
                Assert.That(ClusterMaintenanceActions.Of(null, rebootOnly: false), Is.EqualTo(ClusterMaintenanceAction.Update));
                Assert.That(ClusterMaintenanceActions.Of(ClusterMaintenanceAction.MoveOnly, rebootOnly: false), Is.EqualTo(ClusterMaintenanceAction.MoveOnly));
            });

        void RebootOnly_WhenSetOnTheRequest_ShouldMapToTheRebootAction() =>
            Assert.Multiple(() =>
            {
                Assert.That(new ClusterUpdateRequest { RebootOnly = true }.Action, Is.EqualTo(ClusterMaintenanceAction.Reboot));
                Assert.That(new ClusterUpdateRequest { Action = ClusterMaintenanceAction.MoveOnly }.RebootOnly, Is.False);
                Assert.That(MaintenanceResume.Deserialize("""{"node":"pve1","rebootOnly":true}""")!.Action, Is.EqualTo(ClusterMaintenanceAction.Reboot));
            });

        void Operations_WhenRebootOrUpdate_ShouldKeepTheirGestures() =>
            Assert.Multiple(() =>
            {
                Assert.That(ClusterMaintenanceActions.Operations(ClusterMaintenanceAction.Reboot), Is.EqualTo(MaintenancePlanner.RebootOnly));
                Assert.That(ClusterMaintenanceActions.Operations(ClusterMaintenanceAction.Update), Is.EqualTo(MaintenanceOperations.All));
            });

        void Operations_WhenMoveOnlyNormalized_ShouldAddNoUpdateNorReboot()
        {
            var (operations, _) = MaintenancePlanner.Normalize(ClusterMaintenanceActions.Operations(ClusterMaintenanceAction.MoveOnly), nodeEmpty: false,
                pendingReturn: 1, shutDownByEvacuation: 1);
            Assert.That(operations & (MaintenanceOperations.Update | MaintenanceOperations.Reboot), Is.EqualTo(MaintenanceOperations.None));
        }

        void Operations_WhenKeepMoved_ShouldDropTheReturn() =>
            Assert.That(ClusterMaintenanceActions.Operations(ClusterMaintenanceAction.MoveOnly, keepMoved: true).HasFlag(MaintenanceOperations.Return), Is.False);

        void Preset_WhenMove_ShouldGiveMoveOnly() =>
            Assert.That(MaintenancePlanner.Preset(MaintenancePlanner.PresetMove), Is.EqualTo(MaintenancePlanner.MoveOnly));
    }
}
