using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Corosync links of a cluster (pure core, tested), from GET /cluster/config/nodes: each node gives one address per link
///     ("ring0_addr", "ring1_addr"…; "linkN_addr" accepted). A single link: an outage of that network loses the quorum.
/// </summary>
internal static partial class CorosyncRules
{
    [GeneratedRegex(@"^(?:ring|link)([0-9]{1,9})_addr$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LinkAddress();

    /// <summary>Distinct link numbers declared by the nodes (items that are not objects are ignored).</summary>
    public static int LinkCount(JsonElement nodes) => PveJson.Objects(nodes).SelectMany(Links).Distinct().Count();

    /// <summary>Cluster nodes (objects of the list).</summary>
    public static int NodeCount(JsonElement nodes) =>
        PveJson.Objects(nodes).Count();

    /// <summary>A cluster of at least two nodes with only one declared link (no link read: no alert).</summary>
    public static bool SingleLink(JsonElement nodes) => NodeCount(nodes) >= 2 && LinkCount(nodes) == 1;

    /// <summary>
    ///     Nodes missing a link that others declare (cluster of at least two nodes and two links): node name and numbers of the
    ///     missing links, sorted. Such a node has no backup if its link goes down.
    /// </summary>
    public static IReadOnlyList<(string Node, IReadOnlyList<int> Links)> MissingLinks(JsonElement nodes)
    {
        if (NodeCount(nodes) < 2)
            return [];
        var byNode = PveJson.Objects(nodes)
            .Select(n => (Name: NodeParsers.Text(n, "name") ?? NodeParsers.Text(n, "node") ?? "?", Links: Links(n)))
            .ToList();
        var all = byNode.SelectMany(n => n.Links).ToHashSet();
        if (all.Count < 2)
            return [];
        return byNode
            .Select(n => (n.Name, (IReadOnlyList<int>)all.Except(n.Links).Order().ToList()))
            .Where(n => n.Item2.Count > 0)
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .ToList();
    }

    [GeneratedRegex(@"^\s*LINK ID ([0-9]{1,9})(?![0-9])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LinkHeader();

    [GeneratedRegex(@"^\s*nodeid:?\s+([0-9]{1,9}):?\s+(\S+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PeerStatus();

    /// <summary>
    ///     Peers (link no., node no.) declared "disconnected" in the output of <c>corosync-cfgtool -s</c> read on a node (pure core):
    ///     link declared but broken towards that peer. "localhost" and "connected" do not count; empty or unknown output: nothing.
    /// </summary>
    public static IReadOnlyList<(int Link, int NodeId)> DisconnectedPeers(string? output)
    {
        var result = new List<(int, int)>();
        int? link = null;
        foreach (var line in (output ?? "").Split('\n'))
        {
            if (LinkHeader().Match(line) is { Success: true } header)
                link = int.Parse(header.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);
            else if (link is { } current && PeerStatus().Match(line) is { Success: true } peer
                     && peer.Groups[2].Value.Equals("disconnected", StringComparison.OrdinalIgnoreCase))
                result.Add((current, int.Parse(peer.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture)));
        }

        return result;
    }

    /// <summary>
    ///     Node isolated from a lost quorum (pure core): the one which, when read, sees all the others cut off, or which all the other nodes read
    ///     say is cut off (a frozen node, with no reading, is named this way). Empty when nobody stands apart (all suspect, or none): the action
    ///     then targets no node in particular. <paramref name="outputs" />: <c>corosync-cfgtool -s</c> per node read.
    /// </summary>
    public static IReadOnlyList<string> IsolatedNodes(IReadOnlyDictionary<string, string> outputs, IReadOnlyDictionary<int, string> names, IReadOnlyCollection<string> all)
    {
        var cut = outputs.ToDictionary(o => o.Key, o => DisconnectedPeers(o.Value).Select(p => names.GetValueOrDefault(p.NodeId)).OfType<string>().ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);
        var flagged = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in all)
        {
            // It sees all the others cut off...
            if (all.Count > 2 && cut.TryGetValue(node, out var mine) && all.Where(n => n != node).All(mine.Contains))
                flagged.Add(node);
            // ... or all the others, once read, say it is cut off.
            var others = cut.Where(c => c.Key != node).ToList();
            if (others.Count > 0 && others.All(c => c.Value.Contains(node)))
                flagged.Add(node);
        }

        return flagged.Count == 0 || flagged.Count >= all.Count ? [] : [.. flagged.Order(StringComparer.Ordinal)];
    }

    /// <summary>Name of each node from its <c>nodeid</c> in GET /cluster/config/nodes.</summary>
    public static IReadOnlyDictionary<int, string> NodeNames(JsonElement nodes)
    {
        var result = new Dictionary<int, string>();
        foreach (var node in PveJson.Objects(nodes))
        {
            var name = NodeParsers.Text(node, "name") ?? NodeParsers.Text(node, "node");
            if (!string.IsNullOrWhiteSpace(name) && int.TryParse(NodeParsers.Text(node, "nodeid"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                result[id] = name;
        }

        return result;
    }

    /// <summary>
    ///     Broken links per node read (pure core): for each reading, the links with at least one ONLINE peer "disconnected" (a powered-off
    ///     peer breaks all links: it is not counted), with the peers. Sorted by node then by link.
    /// </summary>
    public static IReadOnlyList<(string Node, int Link, IReadOnlyList<string> Peers)> DownLinks(IReadOnlyDictionary<string, string> outputs,
        IReadOnlyDictionary<int, string> names, IReadOnlySet<string> online) =>
        outputs.OrderBy(o => o.Key, StringComparer.Ordinal)
            .SelectMany(o => DisconnectedPeers(o.Value)
                .Where(p => names.TryGetValue(p.NodeId, out var peer) && online.Contains(peer))
                .GroupBy(p => p.Link).OrderBy(g => g.Key)
                .Select(g => (o.Key, g.Key, (IReadOnlyList<string>)g.Select(p => names[p.NodeId]).Order(StringComparer.Ordinal).ToList())))
            .ToList();

    private static HashSet<int> Links(JsonElement node) =>
        node.EnumerateObject()
            .Select(p => (Match: LinkAddress().Match(p.Name), Value: PveJson.Text(p.Value)))
            .Where(p => p is { Match.Success: true, Value.Length: > 0 })
            .Select(p => int.Parse(p.Match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture))
            .ToHashSet();
}
