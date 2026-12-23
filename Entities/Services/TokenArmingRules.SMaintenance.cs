using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive actions: node maintenance, power and management cards" groups:
///     each carries the code of the same on-screen action (docs/numeros.md, no new one), only holds for the tool that requested it
///     (never recognized by the veto) and names its object in the request: the node, the datacenter, the container to create or the resumed job.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : maintenance
    public const string HelperScript = "helper-script";
    public const string HostBackupNow = "host-backup";
    public const string HostRestore = "host-restore";
    public const string MaintenanceStart = "maintenance-start";
    public const string MaintenanceResume = "maintenance-resume";
    public const string MaintenanceSchedule = "maintenance-schedule";
    public const string MaintenanceCluster = "maintenance-cluster";
    public const string HaPolicy = "ha-policy";

    // ------------------------------------------------------------------ outils MCP : usage courant
    public const string ClusterCertificates = "cluster-certificates";
    public const string ClusterScripts = "cluster-scripts";
    public const string ClusterShutdown = "cluster-shutdown";
    public const string ClusterStart = "cluster-start";
    public const string ClusterForget = "cluster-forget";
    public const string BmcPowerOn = "bmc-power-on";
    public const string BmcPowerOff = "bmc-power-off";
    public const string BmcPowerCycle = "bmc-power-cycle";
    public const string FirmwareUpdate = "firmware-update";

    private static IEnumerable<TokenArmingGesture> SMaintenanceGestures() =>
    [
        new(HelperScript, 83, Messages.TokenArming_Gesture_HelperScript, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(HostBackupNow, 31, Messages.TokenArming_Gesture_HostBackupNow, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(HostRestore, 32, Messages.TokenArming_Gesture_HostRestore, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(MaintenanceStart, 97, Messages.TokenArming_Gesture_MaintenanceStart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(MaintenanceResume, 58, Messages.TokenArming_Gesture_MaintenanceResume, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(MaintenanceSchedule, 87, Messages.TokenArming_Gesture_MaintenanceSchedule, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(MaintenanceCluster, 97, Messages.TokenArming_Gesture_MaintenanceCluster, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(HaPolicy, 27, Messages.TokenArming_Gesture_HaPolicy, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterCertificates, 86, Messages.TokenArming_Gesture_ClusterCertificates, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterScripts, 83, Messages.TokenArming_Gesture_ClusterScripts, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterShutdown, 97, Messages.TokenArming_Gesture_ClusterShutdown, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterStart, 97, Messages.TokenArming_Gesture_ClusterStart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterForget, 97, Messages.TokenArming_Gesture_ClusterForget, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BmcPowerOn, 11, Messages.TokenArming_Gesture_BmcPowerOn, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BmcPowerOff, 12, Messages.TokenArming_Gesture_BmcPowerOff, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BmcPowerCycle, 15, Messages.TokenArming_Gesture_BmcPowerCycle, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirmwareUpdate, 52, Messages.TokenArming_Gesture_FirmwareUpdate, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>All these actions are checked under "Node maintenance" by the API.</summary>
    private static string? SMaintenanceCapability(string gesture) => _SMaintenanceIds.Contains(gesture) ? Capabilities.NodesMaintenance : null;

    private static readonly HashSet<string> _SMaintenanceIds = new(StringComparer.Ordinal)
    {
        HelperScript, HostBackupNow, HostRestore, MaintenanceStart, MaintenanceResume, MaintenanceSchedule, MaintenanceCluster, HaPolicy,
        ClusterCertificates, ClusterScripts, ClusterShutdown, ClusterStart, ClusterForget, BmcPowerOn, BmcPowerOff, BmcPowerCycle, FirmwareUpdate
    };
}
