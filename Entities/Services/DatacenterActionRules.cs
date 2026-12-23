using Entities.Constants;

namespace Entities.Services;

/// <summary>
///     Who sees which actions of a datacenter header and of Health. App rule: an action the person does NOT have the right to is
///     hidden; an action blocked by the state (nothing to do, view as) is greyed out with its reason. The API always rechecks.
/// </summary>
public static class DatacenterActionRules
{
    /// <summary>
    ///     Features for which the Inventory shows the bulk actions bar once VMs are ticked: without any of them, "Choose in
    ///     the inventory" and the preset links (back up, HA) would lead to a dead end.
    /// </summary>
    public static readonly IReadOnlyList<string> InventoryBulkCapabilities =
        [Capabilities.VmPower, Capabilities.VmBackups, Capabilities.VmSnapshots, Capabilities.VmMigrate, Capabilities.VmHa, Capabilities.VmConfig, Capabilities.VmCreate];

    /// <summary>The person has at least one of the features of the Inventory bulk actions bar (<paramref name="holds" />: has the feature).</summary>
    public static bool CanChooseInInventory(Func<string, bool> holds) => InventoryBulkCapabilities.Any(holds);

    /// <summary>The "Bulk actions" menu has at least one entry to show: start/shut down (life cycle feature) or choose in the inventory.</summary>
    public static bool ShowsMassMenu(bool holdsPower, bool canChooseInInventory) => holdsPower || canChooseInInventory;

    /// <summary>
    ///     The "…" menu of a Docker stack or container has at least one entry: without any (read-only), the button is hidden rather
    ///     than opening an empty box. Logs and terminal require the console; the others, life cycle or configuration.
    /// </summary>
    public static bool HasDockerRowMenuItems(bool canPower, bool canConfigure, bool canConsole, bool hasLogs, bool hasTerminal) =>
        canPower || canConfigure || (canConsole && (hasLogs || hasTerminal));

    /// <summary>
    ///     Feature required by a tool of the Tools page on its datacenter: node maintenance for the wizard (maintenance, evacuate,
    ///     bring back) and "Configure Ceph", batch tools for the others (like the API).
    /// </summary>
    public static string ToolCapability(bool nodeTool) => nodeTool ? Capabilities.NodesMaintenance : Capabilities.Tools;
}
