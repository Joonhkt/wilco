using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Nodes and VMs targeted by a run, resolved at the appointed time.</summary>
public sealed record PlanTargetResolution(IReadOnlyList<string> Nodes, IReadOnlyList<int> VmIds);

/// <summary>
///     Target of a schedule: a single target type and a single datacenter; ticked VMs and nodes
///     remain a fixed list; cluster and datacenter are the object, read again at execution (its nodes and VMs of the moment); PBS and Docker: the object.
/// </summary>
public static class PlanTargetRules
{

    /// <summary>
    ///     Action permitted on a target type: all on VMs; on nodes, the actions of "The node's VMs"; on a datacenter, the
    ///     backup of all its VMs. The rest (actions specific to the node, cluster, PBS, Docker) cannot be scheduled yet.
    /// </summary>
    public static bool Allows(PlanTargetKind target, ActionStepKind step) => target switch
    {
        PlanTargetKind.Vm => IsVmAction(step),
        PlanTargetKind.Node => IsNodeGesture(step) || step is ActionStepKind.Start or ActionStepKind.Shutdown or ActionStepKind.Reboot or ActionStepKind.Migrate,
        PlanTargetKind.Cluster => IsClusterGesture(step),
        PlanTargetKind.Datacenter => step is ActionStepKind.Backup or ActionStepKind.BackupUncovered || IsDatacenterGesture(step),
        PlanTargetKind.Pbs => IsPbsGesture(step),
        PlanTargetKind.Docker => DockerAction(step) is not null,
        _ => false
    };

    /// <summary>Target error (a single type, target present), or null.</summary>
/// <summary>Action on the node itself, and not on its VMs.</summary>
    public static bool IsNodeGesture(ActionStepKind step) => step is ActionStepKind.NodeStart or ActionStepKind.NodeShutdown or ActionStepKind.NodeReboot
        or ActionStepKind.NodeMaintenance or ActionStepKind.NodeEvacuate or ActionStepKind.NodeReturn or ActionStepKind.NodeUpdate
        or ActionStepKind.NodeRefreshPackages or ActionStepKind.NodeSshScript or ActionStepKind.NodeGovernor or ActionStepKind.NodeHostBackup or ActionStepKind.NodeCertificate or ActionStepKind.NodeFirmware;

    /// <summary>Action on a VM (neither node action nor object action: cluster, PBS, Docker).</summary>
    public static bool IsVmAction(ActionStepKind step) => !IsNodeGesture(step) && !IsClusterGesture(step) && !IsPbsGesture(step)
        && DockerAction(step) is null && !IsDatacenterGesture(step) && step != ActionStepKind.BackupUncovered;

    /// <summary>Action on the datacenter itself: backup jobs, report, vulnerabilities, services, connection, token rights.</summary>
    public static bool IsDatacenterGesture(ActionStepKind step) => step is ActionStepKind.BackupJobsCleanup or ActionStepKind.BackupJobSwitch
        or ActionStepKind.ReportSend or ActionStepKind.VulnerabilityScan or ActionStepKind.ServicesDetect or ActionStepKind.ConnectionTest
        or ActionStepKind.TokenRights;

    /// <summary>Action on a PBS server: each of its datastores, or its SSH script.</summary>
    public static bool IsPbsGesture(ActionStepKind step) => step is ActionStepKind.PbsVerify or ActionStepKind.PbsPrune
        or ActionStepKind.PbsGarbageCollect or ActionStepKind.PbsSshScript or ActionStepKind.PbsReboot or ActionStepKind.PbsShutdown
        or ActionStepKind.PbsUpdate or ActionStepKind.PbsTestConnection or ActionStepKind.PbsVerifyGroups;

    /// <summary>Docker action of an action on the stacks of a host, or null.</summary>
    public static DockerAction? DockerAction(ActionStepKind step) => step switch
    {
        ActionStepKind.DockerStart => Models.DockerAction.Start,
        ActionStepKind.DockerStop => Models.DockerAction.Stop,
        ActionStepKind.DockerRestart => Models.DockerAction.Restart,
        ActionStepKind.DockerUpdate => Models.DockerAction.Update,
        ActionStepKind.DockerForceRestart => Models.DockerAction.ForceRestart,
        ActionStepKind.DockerKill => Models.DockerAction.Kill,
        _ => null
    };

    /// <summary>Action on the cluster itself, launched once by the service that already does it.</summary>
    public static bool IsClusterGesture(ActionStepKind step) => step is ActionStepKind.ClusterReboot or ActionStepKind.ClusterShutdown
        or ActionStepKind.ClusterStart or ActionStepKind.ClusterMaintenance or ActionStepKind.ClusterUpdate or ActionStepKind.ClusterRebalance
        or ActionStepKind.ClusterSshScript or ActionStepKind.ClusterCertificates or ActionStepKind.CephCleanAlerts or ActionStepKind.CephPastEvents or ActionStepKind.CephAlign;

    /// <summary>
    ///     Cluster update request (one node after the other) of a cluster action: reboot all the nodes (without update),
    ///     maintenance (update and reboot always), update (reboot if needed); null for the other actions.
    /// </summary>
    public static ClusterUpdateRequest? ClusterMaintenance(ActionStepKind step) => step switch
    {
        ActionStepKind.ClusterReboot => new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Reboot, Reboot = MaintenanceRebootMode.Always },
        ActionStepKind.ClusterMaintenance => new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Update, Reboot = MaintenanceRebootMode.Always },
        ActionStepKind.ClusterUpdate => new ClusterUpdateRequest { Action = ClusterMaintenanceAction.Update, Reboot = MaintenanceRebootMode.IfRequired },
        _ => null
    };

    /// <summary>
    ///     Maintenance request of a node action that goes through the wizard (same operations as it); null for the other actions.
    /// </summary>
    public static MaintenanceRequest? Maintenance(ActionStepKind step)
    {
        const MaintenanceOperations emptied = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate;
        const MaintenanceOperations back = MaintenanceOperations.Control | MaintenanceOperations.Return;
        return step switch
        {
            ActionStepKind.NodeMaintenance => new MaintenanceRequest(),
            ActionStepKind.NodeEvacuate => new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate },
            ActionStepKind.NodeReturn => new MaintenanceRequest { Operations = MaintenanceOperations.Return },
            ActionStepKind.NodeUpdate => new MaintenanceRequest { Operations = emptied | MaintenanceOperations.Update | back },
            ActionStepKind.NodeReboot => new MaintenanceRequest { Operations = emptied | MaintenanceOperations.Reboot | back, Reboot = MaintenanceRebootMode.Always },
            ActionStepKind.NodeShutdown => new MaintenanceRequest { Operations = emptied | MaintenanceOperations.Shutdown | back },
            _ => null
        };
    }

    public static string? Validate(PlanTargetKind kind, IReadOnlyList<int> vmIds, IReadOnlyList<string> nodeNames, string? targetId, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(nodeNames);
        return kind switch
        {
            PlanTargetKind.Vm when nodeNames.Count > 0 || !string.IsNullOrEmpty(targetId) => Messages.ActionPlanner_Validation_OneTargetKind,
            PlanTargetKind.Vm when vmIds.Count == 0 => Messages.ActionPlanner_Validation_NoVm,
            PlanTargetKind.Vm when vmIds.Any(id => id <= 0) => Messages.Error_Validation_Data,
            PlanTargetKind.Vm => null,
            _ when vmIds.Count > 0 => Messages.ActionPlanner_Validation_OneTargetKind,
            PlanTargetKind.Node when !string.IsNullOrEmpty(targetId) => Messages.ActionPlanner_Validation_OneTargetKind,
            PlanTargetKind.Node when nodeNames.Count == 0 => Messages.ActionPlanner_Validation_NoNode,
            PlanTargetKind.Node when nodeNames.Any(string.IsNullOrWhiteSpace) => Messages.Error_Validation_Data,
            PlanTargetKind.Node => null,
            _ when nodeNames.Count > 0 => Messages.ActionPlanner_Validation_OneTargetKind,
            _ when string.IsNullOrWhiteSpace(targetId) => Messages.ActionPlanner_Validation_NoTarget,
            // Docker host: the number of its VM in the datacenter of the schedule.
            PlanTargetKind.Docker when !int.TryParse(targetId, NumberStyles.None, CultureInfo.InvariantCulture, out var host) || host <= 0 => Messages.Error_Validation_Data,
            // A single datacenter per schedule: the targeted cluster and datacenter are those of the schedule.
            PlanTargetKind.Cluster or PlanTargetKind.Datacenter when !string.Equals(targetId, datacenterId, StringComparison.Ordinal) =>
                Messages.Error_Validation_Data,
            _ => null
        };
    }

    /// <summary>
    ///     Nodes and VMs of the run: ticked VMs as is; ticked nodes (in the order of choice) and their VMs of the moment; cluster and
    ///     datacenter: all their nodes and VMs of the moment; PBS and Docker: nothing (the object itself). Templates excluded, VMs sorted by number.
    /// </summary>
    public static PlanTargetResolution Resolve(PlanTargetKind kind, IReadOnlyList<int> vmIds, IReadOnlyList<string> nodeNames,
        IEnumerable<NodeSummary> nodes, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(nodeNames);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(guests);
        IReadOnlyList<string> chosen = kind switch
        {
            PlanTargetKind.Node => [.. nodeNames.Distinct(StringComparer.Ordinal)],
            PlanTargetKind.Cluster or PlanTargetKind.Datacenter => [.. nodes.Select(n => n.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            _ => []
        };
        if (kind == PlanTargetKind.Vm)
            return new PlanTargetResolution([], [.. vmIds.Distinct()]);
        var onNodes = chosen.ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<int> vms = [.. guests.Where(g => !g.IsTemplate && onNodes.Contains(g.Node)).Select(g => g.VmId).Distinct().Order()];
        return new PlanTargetResolution(chosen, vms);
    }
}
