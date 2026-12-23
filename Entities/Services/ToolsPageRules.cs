using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Computations of the Tools page (links, checked boxes, tints, confirmation text): pure core, the page only keeps state and markup.</summary>
public static class ToolsPageRules
{
    /// <summary>
    ///     Window requested by a link ("/tools?dc=labo&amp;tool=ram-reclaim&amp;choice=pve-demo2", "Free" button of a node, return from a
    ///     job): the tool, its datacenter and, for Free the RAM and Restart Ceph, the preselected node; null if the tool does not open in a window.
    /// </summary>
    public static ToolWindowRequest? WindowRequest(string? toolId, bool window, string? datacenterId, string? choice) =>
        window && !string.IsNullOrEmpty(toolId)
            ? new ToolWindowRequest(toolId, string.IsNullOrEmpty(datacenterId) ? null : datacenterId,
                toolId is ToolIds.RamReclaim or ToolIds.CephRestart && !string.IsNullOrEmpty(choice) ? choice : null)
            : null;

    /// <summary>
    ///     The window only opens once it has received the list of datacenters that was read (same list, not the empty placeholder list):
    ///     before, it opened on "Datacenter (not set)", without a node.
    /// </summary>
    public static bool ReadyToOpen<T>(ToolWindowRequest? request, IReadOnlyList<T>? loaded, IReadOnlyList<T> inWindow) where T : class =>
        request is not null && loaded is not null && ReferenceEquals(loaded, inWindow);

    /// <summary>Tools that move VMs: their suggested parallelism is the one from the settings.</summary>
    public static bool MovesVms(string? toolId) => toolId is ToolIds.Evacuate or ToolIds.ReturnGuests or ToolIds.Rebalance;

    /// <summary>Suggested parallelism: the one from the settings for a tool that moves VMs, otherwise the tool's own, within [1, maximum].</summary>
    public static int InitialParallelism(string? toolId, int toolParallelism, int defaultMoves, int maxParallelism) =>
        Math.Clamp(MovesVms(toolId) ? defaultMoves : toolParallelism, 1, maxParallelism);

    /// <summary>Parallelism actually used for a typed number: bounded to [1, maximum], for the launch as for the summary.</summary>
    public static int EffectiveParallelism(int value, int maxParallelism) => Math.Clamp(value, 1, maxParallelism);

    /// <summary>Integer of a public setting read as text; the fallback value if the setting is missing or is not an integer.</summary>
    public static int ReadInt(IReadOnlyDictionary<string, string> values, string key, int fallback) =>
        values.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>VM numbers of a "?vms=101,102" link (Health); empty, negative or unreadable values are ignored.</summary>
    public static HashSet<int> ParseVmIds(string? vms) => vms is null ? [] : [.. vms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).Where(id => id > 0)];

    /// <summary>Key of a preview row (VM and tool argument).</summary>
    public static string ItemKey(ToolItemDto item) => $"{item.VmId}:{item.Argument}";

    /// <summary>Choices offered at step 2: a direct link to a choice absent from the list (node gone offline…) keeps it visible, at the top.</summary>
    public static IReadOnlyList<string> ChoicesWithLink(string? choice, IReadOnlyList<string> choices) =>
        string.IsNullOrEmpty(choice) || choices.Contains(choice) ? choices : [choice, .. choices];

    /// <summary>Move the disks opened by a direct link: the link's source stays offered, at the top, among the sources read.</summary>
    public static IReadOnlyList<string> SourcesWithLink(IReadOnlyList<string> sources, string choice) =>
        sources.Contains(choice) ? sources : [choice, .. sources];

    /// <summary>Tint of a tool icon (colors of the three spaces, of the wilco blue and orange).</summary>
    public static string Accent(string id) => id switch
    {
        ToolIds.Evacuate => "tools-accent-red",
        ToolIds.ReturnGuests or ToolIds.Onboot or ToolIds.Rebalance => "tools-accent-teal",
        ToolIds.CloudInit => "tools-accent-yellow",
        ToolIds.DiskMove or ToolIds.OsType => "tools-accent-orange",
        _ => "tools-accent-blue"
    };

    /// <summary>
    ///     "Run" button: rebalance is green (live migration, without restart), a tool that causes an outage stays red.
    /// </summary>
    public static string LaunchButton(string toolId, bool danger) =>
        toolId == ToolIds.Rebalance ? ActionTones.ConfirmButton(ActionTone.Green) : danger ? "btn-danger" : "btn-primary";

    /// <summary>Active schedules with a next run: their count and the closest one; null if there is none.</summary>
    public static (int Count, DateTimeOffset Next)? NextScheduledRun(IEnumerable<ActionScheduleDto> schedules)
    {
        var active = schedules.Where(s => s is { Active: true, NextRunAt: not null }).ToList();
        return active.Count == 0 ? null : (active.Count, active.Min(s => s.NextRunAt!.Value));
    }

    /// <summary>Small counter of the "Scheduled actions" tile: "3, next: 04/11 02:30" (local time); null if there is none.</summary>
    public static string? ActionPlannerSummary(IEnumerable<ActionScheduleDto> schedules) =>
        NextScheduledRun(schedules) is { } run
            ? T("{0}, prochaine : {1}", run.Count, run.Next.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture))
            : null;

    /// <summary>
    ///     Address parameters of the Tools page: datacenter, tool, choice, operations preset (kept only with a choice) and preselected VMs;
    ///     an empty value is removed from the address; the datacenter by its address name ("?dc=labo"), never its identifier.
    /// </summary>
    public static Dictionary<string, object?> QueryParameters(string? dc, string? tool, string? choice, string? ops, string? vms) => new()
    {
        ["dc"] = string.IsNullOrEmpty(dc) ? null : RouteNames.Datacenter(dc), ["tool"] = tool, ["choice"] = choice, ["ops"] = choice is null ? null : ops,
        ["vms"] = string.IsNullOrEmpty(vms) ? null : vms
    };

    /// <summary>"Maintenance by zone" action of the Ceph tile (the maintenance assistant, "The whole cluster", one lit zone at a time); not a catalog tool.</summary>
    public const string CephZoneAction = "ceph-zone";

    /// <summary>Address of the Ceph tile of Tools with a preselected action (palette, search), and the datacenter if known.</summary>
    public static string CephHubPath(string? dc, string? action) =>
        "/tools?tool=" + ToolIds.CephHub + (string.IsNullOrEmpty(dc) ? "" : "&dc=" + Uri.EscapeDataString(RouteNames.Datacenter(dc)))
        + (string.IsNullOrEmpty(action) ? "" : "&action=" + Uri.EscapeDataString(action));

    /// <summary>
    ///     Start of the launch confirmation text: what the tool will do about the main box (target storage, restart of running VMs for
    ///     OS type), then the HA maintenance of the host.
    /// </summary>
    /// <param name="toolId">Tool being run.</param>
    /// <param name="hasTarget">The tool has a target storage (Move the disks).</param>
    /// <param name="target">Chosen target storage.</param>
    /// <param name="choice">Chosen node.</param>
    /// <param name="option">Value of the main box.</param>
    /// <param name="ha">"HA maintenance" box checked.</param>
    /// <param name="applyOptionLabel">Label of the main box when it only counts at launch, otherwise null.</param>
    /// <param name="runningSelected">Running VMs among the chosen items.</param>
    /// <param name="sourceKept">Items whose source is kept despite the box (VMs with snapshots, Move the disks).</param>
    /// <param name="selected">Chosen items.</param>
    public static string ApplyDetail(string toolId, bool hasTarget, string? target, string? choice, bool option, bool ha, string? applyOptionLabel, int runningSelected,
        int sourceKept = 0, int selected = 0)
    {
        var detail = !hasTarget ? (applyOptionLabel is not null && option ? $"{applyOptionLabel}. " : "")
            : !option ? T("Vers le stockage « {0} », source conservée. ", target)
            : sourceKept == 0 ? T("Vers le stockage « {0} », source supprimée après copie. ", target)
            : sourceKept >= selected ? T("Vers le stockage « {0} », source gardée (VM avec snapshots). ", target)
            : T("Vers le stockage « {0} », source supprimée après copie, gardée pour {1} (VM avec snapshots). ", target, Words.N(sourceKept, T("disque"), T("disques")));
        if (toolId == ToolIds.OsType)
        {
            // Whether running VMs restart: stated clearly, the confirmation is red (the tool stops VMs if it restarts them).
            detail = option
                ? Words.Format(runningSelected, T("{0} VM en marche sélectionnée sera redémarrée (redémarrage propre par Proxmox) une fois corrigée, dans une seconde sous-tâche de l'opération ; les VM arrêtées ne sont pas démarrées. "), T("Les {0} VM en marche sélectionnées seront redémarrées (redémarrage propre par Proxmox) une fois corrigées, dans une seconde sous-tâche de l'opération ; les VM arrêtées ne sont pas démarrées. "))
                : T("Pas de redémarrage : les VM en marche garderont l'ancien type jusqu'à leur prochain démarrage. ");
        }

        if (ha)
        {
            detail = (toolId == ToolIds.Evacuate
                ? T("{0} passe en maintenance HA une fois vidé (action manuelle après les migrations : la suite attend « C'est fait » ou « Passer »). ", choice)
                : T("{0} sort d'abord de la maintenance HA (action manuelle en tête de l'opération : la suite attend « C'est fait » ou « Passer »). ", choice)) + detail;
        }

        return detail;
    }
}

/// <summary>Single-window tool to open after the page loads, on this datacenter and this node.</summary>
public sealed record ToolWindowRequest(string ToolId, string? DatacenterId, string? Node);
