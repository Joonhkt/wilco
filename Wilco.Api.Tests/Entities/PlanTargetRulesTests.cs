using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class PlanTargetRulesTests
{
    private static readonly NodeSummary[] _Nodes = [Node("pve2"), Node("pve1"), Node("pve3")];

    private static readonly GuestSummary[] _Guests =
        [Guest(101, "pve1"), Guest(102, "pve2"), Guest(103, "pve3"), Guest(104, "pve1"), Guest(900, "pve1", template: true)];

    private static NodeSummary Node(string name) => new() { DatacenterId = "dc1", DatacenterName = "DC 1", Name = name, Status = "online" };

    private static GuestSummary Guest(int vmId, string node, bool template = false) =>
        new() { DatacenterId = "dc1", DatacenterName = "DC 1", VmId = vmId, Node = node, IsTemplate = template };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Allows_WhenAPbsOrDockerGesture_ShouldBeOfferedOnItsObjectOnly", Allows_WhenAPbsOrDockerGesture_ShouldBeOfferedOnItsObjectOnly),
            ("Allows_WhenTargetAndStep_ShouldFollowTheCatalogue", Allows_WhenTargetAndStep_ShouldFollowTheCatalogue),
            ("Maintenance_WhenRebootTheNode_ShouldEmptyRebootAlwaysAndBringTheVmsBack", Maintenance_WhenRebootTheNode_ShouldEmptyRebootAlwaysAndBringTheVmsBack),
            ("Allows_WhenANodeGesture_ShouldBeOfferedOnNodesOnly", Allows_WhenANodeGesture_ShouldBeOfferedOnNodesOnly),
            ("Resolve_WhenVm_ShouldKeepFixedList", Resolve_WhenVm_ShouldKeepFixedList),
            ("Resolve_WhenNodes_ShouldKeepChosenOrderAndTakeTheirVmsOfTheMoment", Resolve_WhenNodes_ShouldKeepChosenOrderAndTakeTheirVmsOfTheMoment),
            ("Resolve_WhenClusterOrDatacenter_ShouldReadAllNodesAndVmsOfTheMoment (PlanTargetKind.Cluster)", () => Resolve_WhenClusterOrDatacenter_ShouldReadAllNodesAndVmsOfTheMoment(PlanTargetKind.Cluster)),
            ("Resolve_WhenClusterOrDatacenter_ShouldReadAllNodesAndVmsOfTheMoment (PlanTargetKind.Datacenter)", () => Resolve_WhenClusterOrDatacenter_ShouldReadAllNodesAndVmsOfTheMoment(PlanTargetKind.Datacenter)),
            ("Resolve_WhenClusterGainsANode_ShouldIncludeIt", Resolve_WhenClusterGainsANode_ShouldIncludeIt),
            ("Resolve_WhenPbsOrDocker_ShouldReturnNothing (PlanTargetKind.Pbs)", () => Resolve_WhenPbsOrDocker_ShouldReturnNothing(PlanTargetKind.Pbs)),
            ("Resolve_WhenPbsOrDocker_ShouldReturnNothing (PlanTargetKind.Docker)", () => Resolve_WhenPbsOrDocker_ShouldReturnNothing(PlanTargetKind.Docker)),
            ("ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate (ActionStepKind.ClusterReboot, ClusterMaintenanceAction.Reboot, MaintenanceRebootMode.Always)", () => ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate(ActionStepKind.ClusterReboot, ClusterMaintenanceAction.Reboot, MaintenanceRebootMode.Always)),
            ("ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate (ActionStepKind.ClusterMaintenance, ClusterMaintenanceAction.Update, MaintenanceRebootMode.Always)", () => ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate(ActionStepKind.ClusterMaintenance, ClusterMaintenanceAction.Update, MaintenanceRebootMode.Always)),
            ("ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate (ActionStepKind.ClusterUpdate, ClusterMaintenanceAction.Update, MaintenanceRebootMode.IfRequired)", () => ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate(ActionStepKind.ClusterUpdate, ClusterMaintenanceAction.Update, MaintenanceRebootMode.IfRequired)),
            ("Validate_WhenVmWithNodes_ShouldRefuseMixedTargets", Validate_WhenVmWithNodes_ShouldRefuseMixedTargets),
            ("Validate_WhenNodesWithVms_ShouldRefuseMixedTargets", Validate_WhenNodesWithVms_ShouldRefuseMixedTargets),
            ("Validate_WhenNoNode_ShouldAskForOne", Validate_WhenNoNode_ShouldAskForOne),
            ("Validate_WhenClusterOfAnotherDatacenter_ShouldRefuse", Validate_WhenClusterOfAnotherDatacenter_ShouldRefuse),
            ("Validate_WhenPbsWithoutTarget_ShouldAskForIt", Validate_WhenPbsWithoutTarget_ShouldAskForIt),
            ("Validate_WhenOneTargetKind_ShouldAccept (PlanTargetKind.Vm, new[] { 101 }, new string[0], null)", () => Validate_WhenOneTargetKind_ShouldAccept(PlanTargetKind.Vm, new[] { 101 }, Array.Empty<string>(), null)),
            ("""Validate_WhenOneTargetKind_ShouldAccept (PlanTargetKind.Node, new int[0], new[] { "pve1" }, null)""", () => Validate_WhenOneTargetKind_ShouldAccept(PlanTargetKind.Node, Array.Empty<int>(), new[] { "pve1" }, null)),
            ("""Validate_WhenOneTargetKind_ShouldAccept (PlanTargetKind.Datacenter, new int[0], new string[0], "dc1")""", () => Validate_WhenOneTargetKind_ShouldAccept(PlanTargetKind.Datacenter, Array.Empty<int>(), Array.Empty<string>(), "dc1")),
            ("""Validate_WhenOneTargetKind_ShouldAccept (PlanTargetKind.Docker, new int[0], new string[0], "101")""", () => Validate_WhenOneTargetKind_ShouldAccept(PlanTargetKind.Docker, Array.Empty<int>(), Array.Empty<string>(), "101")),
            ("Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly (ActionStepKind.ClusterCertificates, PlanTargetKind.Cluster, true)", () => Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly(ActionStepKind.ClusterCertificates, PlanTargetKind.Cluster, true)),
            ("Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly (ActionStepKind.CephCleanAlerts, PlanTargetKind.Cluster, true)", () => Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly(ActionStepKind.CephCleanAlerts, PlanTargetKind.Cluster, true)),
            ("Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly (ActionStepKind.ClusterReboot, PlanTargetKind.Node, false)", () => Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly(ActionStepKind.ClusterReboot, PlanTargetKind.Node, false)),
            ("Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly (ActionStepKind.NodeReboot, PlanTargetKind.Cluster, false)", () => Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly(ActionStepKind.NodeReboot, PlanTargetKind.Cluster, false)),
            ("ClusterMaintenance_WhenNotAMaintenanceGesture_ShouldBeNull", ClusterMaintenance_WhenNotAMaintenanceGesture_ShouldBeNull),
            ("Validate_WhenDockerHostIsNotAVmNumber_ShouldRefuse", Validate_WhenDockerHostIsNotAVmNumber_ShouldRefuse));

        void Allows_WhenAPbsOrDockerGesture_ShouldBeOfferedOnItsObjectOnly()
        {
            (ActionStepKind step, PlanTargetKind target, bool expected)[] table =
            [
                (ActionStepKind.PbsGarbageCollect, PlanTargetKind.Pbs, true),
                (ActionStepKind.DockerUpdate, PlanTargetKind.Docker, true),
                (ActionStepKind.DockerForceRestart, PlanTargetKind.Docker, true),
                (ActionStepKind.DockerKill, PlanTargetKind.Docker, true),
                (ActionStepKind.DockerKill, PlanTargetKind.Vm, false),
                (ActionStepKind.PbsReboot, PlanTargetKind.Pbs, true),
                (ActionStepKind.PbsShutdown, PlanTargetKind.Pbs, true),
                (ActionStepKind.PbsUpdate, PlanTargetKind.Pbs, true),
                (ActionStepKind.PbsTestConnection, PlanTargetKind.Pbs, true),
                (ActionStepKind.PbsVerifyGroups, PlanTargetKind.Pbs, true),
                (ActionStepKind.PbsReboot, PlanTargetKind.Node, false),
                (ActionStepKind.DockerStart, PlanTargetKind.Vm, false),
                (ActionStepKind.PbsVerify, PlanTargetKind.Cluster, false),
            ];
            var fautes = new List<string>();
            foreach (var (step, target, expected) in table)
                try { Allows_WhenAPbsOrDockerGesture_ShouldBeOfferedOnItsObjectOnlyCas(step, target, expected); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({step}, {target}, {expected}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Allows_WhenTargetAndStep_ShouldFollowTheCatalogue()
        {
            (PlanTargetKind target, ActionStepKind step, bool allowed)[] table =
            [
                (PlanTargetKind.Vm, ActionStepKind.Reset, true),
                (PlanTargetKind.Node, ActionStepKind.Reboot, true),
                (PlanTargetKind.Node, ActionStepKind.Snapshot, false),
                (PlanTargetKind.Datacenter, ActionStepKind.Backup, true),
                (PlanTargetKind.Datacenter, ActionStepKind.Shutdown, false),
                (PlanTargetKind.Cluster, ActionStepKind.Reboot, false),
            ];
            var fautes = new List<string>();
            foreach (var (target, step, allowed) in table)
                try { Allows_WhenTargetAndStep_ShouldFollowTheCatalogueCas(target, step, allowed); }
                catch (Exception ecart) when (Scenarios.EstUneFaute(ecart)) { fautes.Add($"({target}, {step}, {allowed}) : {ecart.Message}"); }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));
        }

        void Maintenance_WhenRebootTheNode_ShouldEmptyRebootAlwaysAndBringTheVmsBack()
        {
            var request = PlanTargetRules.Maintenance(ActionStepKind.NodeReboot)!;
            Assert.Multiple(() =>
            {
                Assert.That(request.Operations.HasFlag(MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Return), Is.True);
                Assert.That(request.Operations.HasFlag(MaintenanceOperations.Update), Is.False);
                Assert.That(request.Reboot, Is.EqualTo(MaintenanceRebootMode.Always));
                Assert.That(PlanTargetRules.Maintenance(ActionStepKind.NodeEvacuate)!.Operations, Is.EqualTo(MaintenanceOperations.Evacuate));
                Assert.That(PlanTargetRules.Maintenance(ActionStepKind.NodeSshScript), Is.Null);
            });
        }

        void Allows_WhenANodeGesture_ShouldBeOfferedOnNodesOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PlanTargetRules.Allows(PlanTargetKind.Node, ActionStepKind.NodeMaintenance), Is.True);
                Assert.That(PlanTargetRules.Allows(PlanTargetKind.Vm, ActionStepKind.NodeMaintenance), Is.False);
                Assert.That(PlanTargetRules.Allows(PlanTargetKind.Vm, ActionStepKind.HaAdd), Is.True);
                Assert.That(PlanTargetRules.Allows(PlanTargetKind.Node, ActionStepKind.HaAdd), Is.False);
            });
        }

        void Resolve_WhenVm_ShouldKeepFixedList()
        {
            var result = PlanTargetRules.Resolve(PlanTargetKind.Vm, [104, 101, 104], [], _Nodes, _Guests);
            Assert.That(result.VmIds, Is.EqualTo(new[] { 104, 101 }));
            Assert.That(result.Nodes, Is.Empty);
        }

        void Resolve_WhenNodes_ShouldKeepChosenOrderAndTakeTheirVmsOfTheMoment()
        {
            var result = PlanTargetRules.Resolve(PlanTargetKind.Node, [], ["pve3", "pve1"], _Nodes, _Guests);
            Assert.That(result.Nodes, Is.EqualTo(new[] { "pve3", "pve1" }));
            Assert.That(result.VmIds, Is.EqualTo(new[] { 101, 103, 104 }));
        }

        void Resolve_WhenClusterOrDatacenter_ShouldReadAllNodesAndVmsOfTheMoment(PlanTargetKind kind)
        {
            var result = PlanTargetRules.Resolve(kind, [], [], _Nodes, _Guests);
            Assert.That(result.Nodes, Is.EqualTo(new[] { "pve1", "pve2", "pve3" }));
            Assert.That(result.VmIds, Is.EqualTo(new[] { 101, 102, 103, 104 }));
        }

        void Resolve_WhenClusterGainsANode_ShouldIncludeIt()
        {
            var result = PlanTargetRules.Resolve(PlanTargetKind.Cluster, [], [], [.. _Nodes, Node("pve4")], [.. _Guests, Guest(105, "pve4")]);
            Assert.That(result.Nodes, Does.Contain("pve4"));
            Assert.That(result.VmIds, Does.Contain(105));
        }

        void Resolve_WhenPbsOrDocker_ShouldReturnNothing(PlanTargetKind kind)
        {
            var result = PlanTargetRules.Resolve(kind, [], [], _Nodes, _Guests);
            Assert.That(result.Nodes, Is.Empty);
            Assert.That(result.VmIds, Is.Empty);
        }

        void ClusterMaintenance_WhenAClusterMaintenanceGesture_ShouldMapToTheClusterUpdate(ActionStepKind step, ClusterMaintenanceAction action,
        MaintenanceRebootMode reboot)
        {
            var request = PlanTargetRules.ClusterMaintenance(step);
            Assert.That(request, Is.Not.Null);
            Assert.That((request!.Action, request.Reboot), Is.EqualTo((action, reboot)));
        }

        void Validate_WhenVmWithNodes_ShouldRefuseMixedTargets() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Vm, [101], ["pve1"], null, "dc1"), Is.EqualTo(Messages.ActionPlanner_Validation_OneTargetKind));

        void Validate_WhenNodesWithVms_ShouldRefuseMixedTargets() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Node, [101], ["pve1"], null, "dc1"), Is.EqualTo(Messages.ActionPlanner_Validation_OneTargetKind));

        void Validate_WhenNoNode_ShouldAskForOne() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Node, [], [], null, "dc1"), Is.EqualTo(Messages.ActionPlanner_Validation_NoNode));

        void Validate_WhenClusterOfAnotherDatacenter_ShouldRefuse() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Cluster, [], [], "dc2", "dc1"), Is.EqualTo(Messages.Error_Validation_Data));

        void Validate_WhenPbsWithoutTarget_ShouldAskForIt() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Pbs, [], [], null, "dc1"), Is.EqualTo(Messages.ActionPlanner_Validation_NoTarget));

        void Validate_WhenOneTargetKind_ShouldAccept(PlanTargetKind kind, int[] vmIds, string[] nodes, string? targetId) =>
            Assert.That(PlanTargetRules.Validate(kind, vmIds, nodes, targetId, "dc1"), Is.Null);

        void Allows_WhenAClusterGesture_ShouldBeOfferedOnTheClusterOnly(ActionStepKind step, PlanTargetKind target, bool expected) =>
            Assert.That(PlanTargetRules.Allows(target, step), Is.EqualTo(expected));

        void ClusterMaintenance_WhenNotAMaintenanceGesture_ShouldBeNull() =>
            Assert.That(PlanTargetRules.ClusterMaintenance(ActionStepKind.ClusterCertificates), Is.Null);

        void Validate_WhenDockerHostIsNotAVmNumber_ShouldRefuse() =>
            Assert.That(PlanTargetRules.Validate(PlanTargetKind.Docker, [], [], "host-1", "dc1"), Is.EqualTo(Messages.Error_Validation_Data));
    }

    private static void Allows_WhenTargetAndStep_ShouldFollowTheCatalogueCas(PlanTargetKind target, ActionStepKind step, bool allowed) =>
        Assert.That(PlanTargetRules.Allows(target, step), Is.EqualTo(allowed));

    private static void Allows_WhenAPbsOrDockerGesture_ShouldBeOfferedOnItsObjectOnlyCas(ActionStepKind step, PlanTargetKind target, bool expected) =>
        Assert.That(PlanTargetRules.Allows(target, step), Is.EqualTo(expected));
}
