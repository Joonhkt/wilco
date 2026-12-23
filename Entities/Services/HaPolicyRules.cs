using Entities.Models;

namespace Entities.Services;

/// <summary>
///     HA shutdown policy of the datacenter (cluster/options, "ha" property: "shutdown_policy=…"). With "migrate", a node being restarted
///     or shut down goes into HA maintenance by itself: HA moves its VMs before and brings them back after. Proxmox takes "conditional"
///     when nothing is set.
/// </summary>
public static class HaPolicyRules
{
    public const string Migrate = "migrate";
    public const string Default = "conditional";

    /// <summary>Value to write into cluster/options to switch to "migrate".</summary>
    public const string MigrateOption = "shutdown_policy=migrate";

    /// <summary>Policy read from the "ha" property (absent or without shutdown_policy: "conditional").</summary>
    public static string ShutdownPolicy(string? ha)
    {
        foreach (var part in TextRules.CommaList(ha))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && pair[0] == "shutdown_policy" && pair[1].Length > 0)
                return pair[1];
        }

        return Default;
    }

    /// <summary>
    ///     The policy matters for this maintenance: the node is restarted or shut down and has VMs under HA. The wizard then offers "migrate"
    ///     when it is not set.
    /// </summary>
    public static bool Relevant(MaintenanceOperations operations, bool haManaged) =>
        haManaged && (operations.HasFlag(MaintenanceOperations.Reboot) || operations.HasFlag(MaintenanceOperations.Shutdown));
}
