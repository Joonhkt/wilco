using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Shared.Components.Widgets;

/// <summary>
///     CPU and RAM totals of a dashboard when Proxmox hides the statistics of some nodes (token without Sys.Audit): all online
///     nodes unreadable, "Unreadable" instead of the gauges; only some of them, the total remains that of the readable nodes and a note
///     says so.
/// </summary>
public sealed record UnreadableStats(bool All, int Partial)
{
    public static UnreadableStats Of(IEnumerable<NodeSummary> nodes)
    {
        var list = nodes.ToList();
        return new UnreadableStats(NodeStatsRules.AllUnreadable(list), NodeStatsRules.PartialCount(list));
    }

    /// <summary>Tooltip of an "Unreadable" metric: the cause.</summary>
    public static string Cause => Text.T("Proxmox ne renvoie ni CPU ni RAM : droit Sys.Audit manquant au jeton");

    /// <summary>"1 unreadable node" / "2 unreadable nodes" in small print under a partial total, nothing otherwise.</summary>
    public string? Note => Partial > 0 ? Words.N(Partial, Text.T("nœud illisible"), Text.T("nœuds illisibles")) : null;
}
