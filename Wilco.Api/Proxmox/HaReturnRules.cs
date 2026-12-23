using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Return of the VMs after HA maintenance (pure core, tested): the node leaves HA maintenance, THEN wilco migrates the VMs itself.
///     As long as the HA manager (CRM) still sees the node in maintenance, it ignores a migration request to it (the "hamigrate" task
///     ends without a migration, "refused" after the delay): the return first waits for HA to see the node online.
/// </summary>
internal static class HaReturnRules
{
    /// <summary>"online" state of a node for the HA manager (manager_status, node_status).</summary>
    public const string Online = "online";

    /// <summary>Waiting step before the returns: after leaving HA maintenance done by this job, when VMs come back.</summary>
    public static bool WaitReady(bool haExit, bool haMaintenanceKept, int moves) => haExit && !haMaintenanceKept && moves > 0;

    /// <summary>
    ///     The node receives HA migrations: online for the HA manager; unreadable manager state: the local agent (LRM) out of
    ///     maintenance; nothing readable: we do not block.
    /// </summary>
    /// <param name="nodeStatus">State of each node as seen by the HA manager, null if unreadable.</param>
    /// <param name="lrmStates">State of the local agent of each node, null if unreadable.</param>
    /// <param name="node">Node that receives the VMs.</param>
    public static bool Ready(IReadOnlyDictionary<string, string>? nodeStatus, IReadOnlyDictionary<string, string>? lrmStates, string node) =>
        nodeStatus is not null && nodeStatus.TryGetValue(node, out var status) ? status == Online
        : lrmStates is null || !lrmStates.ContainsKey(node) || ToolHaMaintenance.Seen(lrmStates, node, maintenance: false);

    /// <summary>State of each node read from cluster/ha/status/manager_status ("manager_status.node_status"); null if absent.</summary>
    public static IReadOnlyDictionary<string, string>? NodeStatus(JsonElement managerStatus) =>
        managerStatus.ValueKind == JsonValueKind.Object && managerStatus.TryGetProperty("manager_status", out var manager)
                                                        && manager.ValueKind == JsonValueKind.Object && manager.TryGetProperty("node_status", out var nodes)
                                                        && nodes.ValueKind == JsonValueKind.Object
            ? nodes.EnumerateObject().Where(n => n.Value.ValueKind == JsonValueKind.String)
                .ToDictionary(n => n.Name, n => n.Value.GetString()!, StringComparer.Ordinal)
            : null;
}
