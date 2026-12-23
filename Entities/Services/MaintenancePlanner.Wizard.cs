using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Maintenance wizard: timeline, presets, columns, wizard paths (pure core).</summary>
public static partial class MaintenancePlanner
{
    /// <summary>Grid columns of the timeline for <paramref name="positions" /> positions: all on one row, at most <see cref="FriseMaxPerRow" />.</summary>
    public static int FrisePerRow(int positions) => Math.Clamp(positions, 1, FriseMaxPerRow);

    /// <summary>Major timeline step an operation belongs to.</summary>
    public static MaintenanceFriseStage FriseStage(MaintenanceOperations operation) => operation switch
    {
        MaintenanceOperations.Prepare or MaintenanceOperations.Evacuate or MaintenanceOperations.HaMaintenance => MaintenanceFriseStage.Prepare,
        MaintenanceOperations.BackupHost => MaintenanceFriseStage.BackupHost,
        MaintenanceOperations.Update => MaintenanceFriseStage.Update,
        MaintenanceOperations.Reboot or MaintenanceOperations.Shutdown => MaintenanceFriseStage.Power,
        _ => MaintenanceFriseStage.After
    };

    /// <summary>
    ///     Major steps of the timeline, after "Check": the columns shown (tool, host backup cut) arranged by
    ///     step, in order; a step without a shown column disappears.
    /// </summary>
    public static IReadOnlyList<MaintenanceFriseGroup> FriseGroups(IReadOnlyList<IReadOnlyList<MaintenanceOperations>> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return [.. columns.SelectMany(c => c).GroupBy(FriseStage).Select(g => new MaintenanceFriseGroup(g.Key, [.. g]))];
    }

    /// <summary>
    ///     Steps of the "Evacuate a node" tool (maintenance wizard, reduced timeline): evacuation, then HA
    ///     maintenance as an option; "Bring a node back" has those of <see cref="ReturnOnly" />.
    /// </summary>
    public const MaintenanceOperations EvacuateSteps = MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate;

    /// <summary>Timeline columns limited to the steps of a tool (Evacuate, Bring back); all without <paramref name="steps" />.</summary>
    public static IReadOnlyList<IReadOnlyList<MaintenanceOperations>> FocusColumns(MaintenanceOperations? steps) =>
        steps is not { } focus || focus == MaintenanceOperations.None ? Columns : [.. Columns.Where(c => c.Any(o => focus.HasFlag(o)))];

    /// <summary>Operations ticked when opening a tool with steps: all its steps, except HA maintenance (one-click option).</summary>
    public static MaintenanceOperations FocusPreset(MaintenanceOperations steps) => steps & ~MaintenanceOperations.HaMaintenance;

    /// <summary>"Evacuate only" preset (like the old tool, with the empty node check).</summary>
    public const MaintenanceOperations EvacuateOnly = MaintenanceOperations.Evacuate;

    /// <summary>"Update only" preset: the in-place update, sent with <see cref="MaintenanceRequest.UpdateInPlace" />.</summary>
    public const MaintenanceOperations UpdateOnly = MaintenanceOperations.BackupHost | MaintenanceOperations.Update;

    /// <summary>"Update an already empty node" preset.</summary>
    public const MaintenanceOperations UpdateEmptyNode =
        MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.BackupHost | MaintenanceOperations.Update
        | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.HaExit;

    /// <summary>
    ///     "Bring back" preset: check the node (powered back on after a shutdown: online, Ceph healthy, noout left removed), take it out of
    ///     maintenance, then bring back its evacuated VMs.
    /// </summary>
    public const MaintenanceOperations ReturnOnly = MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return;

    /// <summary>
    ///     What follows "Stop" once the node is powered back on: the job waits for its return ("Power back on", confirmed by itself as soon as it is seen
    ///     online), then checks, exits maintenance and brings back the VMs, in the same job.
    /// </summary>
    public const MaintenanceOperations AfterShutdown = MaintenanceOperations.Control | MaintenanceOperations.HaExit | MaintenanceOperations.Return;

    /// <summary>Presets by name, for a wizard address ("/tools?tool=maintenance&amp;choice=nœud&amp;ops=return").</summary>
    public const string PresetAll = "all";

    public const string PresetEvacuate = "evacuate";
    public const string PresetUpdate = "update";
    public const string PresetReturn = "return";

    /// <summary>"Reboot" preset (Updates report, node already up to date waiting for a restart): everything except the update.</summary>
    public const string PresetReboot = "reboot";

    /// <summary>
    ///     Label (Messages.resx) of the "All" preset of a node: "Update, then reboot" when package updates
    ///     await it (Health sends there a node to be restarted), "All" otherwise.
    /// </summary>
    public static string AllPresetLabel(bool updatesPending) => updatesPending ? Messages.Maintenance_Preset_UpdateThenReboot : Messages.Maintenance_Preset_All;

    /// <summary>
    ///     Restart mode that goes with a preset: "Reboot" ALWAYS restarts (without a new kernel, it did not restart); another
    ///     preset does not keep the "always" set by that one.
    /// </summary>
    public static MaintenanceRebootMode RebootModeFor(MaintenanceOperations operations, MaintenanceRebootMode current) =>
        operations == RebootOnly ? MaintenanceRebootMode.Always : current == MaintenanceRebootMode.Always ? MaintenanceRebootMode.IfRequired : current;

    /// <summary>
    ///     The <paramref name="preset" /> preset is that of the ticked operations: comparison without HA maintenance (entry and exit),
    ///     which the wizard unticks by itself when no VM is under HA (otherwise only one button stayed lit).
    /// </summary>
    public static bool PresetSelected(MaintenanceOperations operations, MaintenanceOperations preset) =>
        (operations & ~HaFlags) == (preset & ~HaFlags);

    /// <summary>
    ///     Lit tile of the wizard: that of the ticked operations, or, when normalisation added the evacuation (a node carrying
    ///     VMs: "Node already empty" becomes the full cycle), that of the effective operations. The other additions (the return after
    ///     "Evacuate" of shut-down VMs) do not move the highlight.
    /// </summary>
    public static bool PresetLit(MaintenanceOperations requested, MaintenanceOperations effective, MaintenanceOperations preset) =>
        PresetSelected(effective.HasFlag(MaintenanceOperations.Evacuate) && !requested.HasFlag(MaintenanceOperations.Evacuate) ? effective : requested, preset);

    private const MaintenanceOperations HaFlags = MaintenanceOperations.HaMaintenance | MaintenanceOperations.HaExit;

    /// <summary>"Move only" preset: empty then bring back the VMs, neither update nor restart.</summary>
    public const string PresetMove = "move";

    /// <summary>Operations of "Reboot": prepare, evacuate, restart, check, bring back.</summary>
    public const MaintenanceOperations RebootOnly = MaintenanceOperations.All & ~(MaintenanceOperations.Update | MaintenanceOperations.BackupHost);

    /// <summary>
    ///     Operations of "Move only" (whole cluster): HA maintenance, empty, check, exit HA maintenance, bring back
    ///     the VMs; neither update nor restart (nor noout: the server does not stop).
    /// </summary>
    public const MaintenanceOperations MoveOnly = MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Control
                                                  | MaintenanceOperations.HaExit | MaintenanceOperations.Return;

    /// <summary>"Stop" preset (node page): prepare, evacuate, shut down, then on power-on check and bring back.</summary>
    public const string PresetShutdown = "shutdown";

    /// <summary>Operations of "Stop": prepare, HA maintenance, evacuate, shut down the node, then power it back on, check and bring back.</summary>
    public const MaintenanceOperations ShutdownOnly =
        MaintenanceOperations.Prepare | MaintenanceOperations.HaMaintenance | MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown
        | AfterShutdown;

    /// <summary>
    ///     Title of the wizard opened by "Reboot…" on the datacenter page (whole cluster, "reboot" preset): "Restart the
    ///     cluster", title and breadcrumb; null for any other address ("Maintenance").
    /// </summary>
    public static string? ClusterRebootHeading(string? choice, string? ops) =>
        choice == ClusterChoice && string.Equals(ops?.Trim(), PresetReboot, StringComparison.OrdinalIgnoreCase) ? Messages.Ui_ClusterReboot_Heading : null;

    /// <summary>
    ///     Name of the wizard on "The whole cluster" in the breadcrumb: "Reboot the cluster" for the "reboot" preset,
    ///     "Datacenter maintenance" for any other address of the whole cluster; null for a single node.
    /// </summary>
    public static string? ClusterBreadcrumbHeading(string? choice, string? ops) =>
        ClusterRebootHeading(choice, ops) ?? (choice == ClusterChoice ? Messages.Ui_ClusterMaintenance_Heading : null);

    /// <summary>Operations of a named preset (case-insensitive); null for an absent or unknown name (all ticked).</summary>
    public static MaintenanceOperations? Preset(string? name)
    {
        bool Is(string preset) => string.Equals(name?.Trim(), preset, StringComparison.OrdinalIgnoreCase);
        if (Is(PresetAll))
            return MaintenanceOperations.All;
        if (Is(PresetEvacuate))
            return EvacuateOnly;
        if (Is(PresetUpdate))
            return UpdateEmptyNode;
        if (Is(PresetReboot))
            return RebootOnly;
        if (Is(PresetShutdown))
            return ShutdownOnly;
        if (Is(PresetMove))
            return MoveOnly;
        return Is(PresetReturn) ? ReturnOnly : null;
    }

    /// <summary>
    ///     "Next node to update" of a cluster update: among the online nodes that require a restart, the one carrying
    ///     the fewest guests (on a tie, name order), provided that the cluster keeps quorum (more than half of the nodes) once
    ///     this node is stopped; null if there is none. A lone node has no quorum to keep.
    /// </summary>
    public static string? NextNodeToUpdate(IReadOnlyCollection<(string Name, bool Online, bool RebootRequired, int Guests)> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var online = nodes.Count(n => n.Online);
        var keepsQuorum = nodes.Count == 1 || (online - 1) * 2 > nodes.Count;
        if (!keepsQuorum)
            return null;
        return nodes.Where(n => n is { Online: true, RebootRequired: true }).OrderBy(n => n.Guests).ThenBy(n => n.Name, StringComparer.Ordinal)
            .Select(n => n.Name).FirstOrDefault();
    }

    /// <summary>Node of a wizard address (<see cref="WizardPath" />, origin of a maintenance job); null without "choice".</summary>
    public static string? WizardNode(string? path)
    {
        var start = path?.IndexOf('?', StringComparison.Ordinal) ?? -1;
        if (start < 0)
            return null;
        foreach (var part in path![(start + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("choice=", StringComparison.Ordinal) && Uri.UnescapeDataString(part["choice=".Length..]) is { Length: > 0 } node)
                return node;
        }

        return null;
    }

    /// <summary>"The whole cluster" choice of the wizard (instead of a server): update of all servers, one after the other.</summary>
    public const string ClusterChoice = "*";

    /// <summary>Wizard address on a node, with an optional preset ("Back to the origin" link of a maintenance).</summary>
    /// <remarks><c>zones</c>: "The whole cluster" opened with "Zone by zone" on ("&amp;zones=1").</remarks>
    public static string WizardPath(string datacenterId, string node, string? preset = null, bool zones = false) =>
        $"/tools?dc={AppLinks.Dc(datacenterId)}&tool={ToolIds.Maintenance}&choice={Uri.EscapeDataString(node)}"
        + (preset is null ? "" : $"&ops={Uri.EscapeDataString(preset)}")
        + (zones ? "&zones=1" : "");

    /// <summary>
    ///     Old link "/tools?tool=evacuate" (origin of a past job, schedule, bookmark): the same node in the maintenance wizard,
    ///     "Evacuate" mode (or the schedule to edit, which keeps its own operations).
    /// </summary>
    public static string LegacyEvacuatePath(string? datacenterId, string? node, int? scheduleId) =>
        $"/tools?tool={ToolIds.Maintenance}"
        + (string.IsNullOrEmpty(datacenterId) ? "" : $"&dc={AppLinks.Dc(datacenterId)}")
        + (string.IsNullOrEmpty(node) ? "" : $"&choice={Uri.EscapeDataString(node)}")
        + $"&ops={PresetEvacuate}"
        + (scheduleId is { } id ? $"&schedule={id.ToString(CultureInfo.InvariantCulture)}" : "");
}
