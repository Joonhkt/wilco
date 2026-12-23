using Entities.Models;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: nodes, settings and tools": the two adjustments the API makes to the reading of a node before returning it
///     (missing management card, speed of the cards), redone identically for the tool.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Marks the nodes without a management card, like the API node list; <paramref name="withCard" />: nodes that have one.</summary>
    public static DatacenterNodesDto WithManagementCards(DatacenterNodesDto page, IReadOnlySet<string> withCard)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(withCard);
        return page.Nodes.Count == 0 ? page : page with { Nodes = [.. page.Nodes.Select(n => n with { NoManagementCard = !withCard.Contains(n.Summary.Name) })] };
    }

    /// <summary>Adds the speed read (Mb/s) to the physical cards ("eth") that have one; the other interfaces and the cards without a speed stay as is.</summary>
    public static IReadOnlyList<NodeInterfaceDto> WithLinkSpeeds(IReadOnlyList<NodeInterfaceDto> interfaces, IReadOnlyDictionary<string, int> speeds)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(speeds);
        return speeds.Count == 0 ? interfaces
            : [.. interfaces.Select(i => i.Type == "eth" && speeds.TryGetValue(i.Name, out var mbps) ? i with { LinkSpeedMbps = mbps } : i)];
    }
}
