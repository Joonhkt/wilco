using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Actions that change the state checked by Health: when they end, the checks of the affected datacenter are rerun in the background
///     (the "interval" setting of the scheduled check does not change). Removing a lock, outside a job, also reruns it.
/// </summary>
public static class HealthRefreshRules
{
    /// <summary>
    ///     Finished job after which the Health of the datacenter is rerun: maintenance (node, cluster, firmware), adding or removing a node, VM
    ///     deleted, SSH key script updated (Health "Update" button), certificates renewed; also Evacuate, Bring back and Rebalance (RAM and
    ///     node placement) and an action on an OSD (Ceph).
    /// </summary>
    public static bool AfterJob(string tool) => tool is ToolIds.Maintenance or ToolIds.NodeAdd or ToolIds.NodeRemove or ToolIds.GuestDelete
        or ToolIds.ClusterNodeScripts or ToolIds.ClusterCertificates or ToolIds.Evacuate or ToolIds.ReturnGuests or ToolIds.Rebalance
        or ToolIds.CephOsd or ToolIds.CephAlign or ToolIds.CephRestart;

    /// <summary>
    ///     Action of a VM page (audit action) after which the Health of the datacenter is rerun, without waiting for the readings: name,
    ///     configuration, dynamic RAM and unlocking change points that it checks ("borne by 3 VMs").
    /// </summary>
    public static bool AfterGuestAction(string auditAction) => auditAction is AuditActions.UpdateConfig or AuditActions.SetBalloon or AuditActions.GuestUnlock;

    /// <summary>
    ///     Connection check (header badges) of a datacenter or a PBS: reruns Health when it goes down or gets better (otherwise the
    ///     "node offline" alert would stay until the scheduled run, 24 h by default, after the node comes back): reachable again, quorum
    ///     regained, or an offline node back. Only the transition counts: a check that changes nothing reruns nothing.
    /// </summary>
    public static bool AfterConnectivity(InfraStatusDto? previous, InfraStatusDto current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (previous is null || current.State is InfraState.Unknown)
            return false;
        // Datacenter or PBS going down or coming back, its Health says so right away ("unreachable" critical).
        if ((previous.State == InfraState.Down) != (current.State == InfraState.Down))
            return true;
        if (current.Kind != EndpointKind.Pve || current.State == InfraState.Down)
            return false;
        if (previous.Quorate == false && current.Quorate == true)
            return true;
        return previous.NodesOffline.Except(current.NodesOffline, StringComparer.Ordinal).Any();
    }
}
