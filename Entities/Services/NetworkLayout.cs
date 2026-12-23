using Entities.Models;

namespace Entities.Services;

/// <summary>Column of an interface on the network diagram of a node.</summary>
public enum NetworkColumn
{
    /// <summary>Cartes physiques.</summary>
    Ports,

    /// <summary>Bonds (NIC aggregates).</summary>
    Bonds,

    /// <summary>Bridges, VLANs and the rest: what the VMs and the node use.</summary>
    Bridges
}

/// <summary>Interface placed on the diagram: column, row (centre, in rows from the top, fractions possible), short text.</summary>
/// <param name="Name">Name of the interface.</param>
/// <param name="Column">Column.</param>
/// <param name="Row">Row of its centre (0: the first).</param>
/// <param name="Detail">Address, bond mode, VLAN…; null if there is nothing to say.</param>
/// <param name="Interface">The interface read.</param>
public sealed record NetworkBox(string Name, NetworkColumn Column, double Row, string? Detail, NodeInterfaceDto Interface);

/// <summary>Link of the diagram: a NIC to its bond, a NIC or a bond to its bridge, a carrier interface to its VLAN.</summary>
public sealed record NetworkLink(string From, string To);

/// <summary>Network diagram of a node: placed interfaces, links, number of rows.</summary>
public sealed record NetworkMap(IReadOnlyList<NetworkBox> Boxes, IReadOnlyList<NetworkLink> Links, double Rows);

/// <summary>
///     Network diagram of a node (pure core, tested), read from left to right: NICs → bonds → bridges and VLANs. Each bridge is aligned with
///     what carries it, each bond with its NICs; the NICs of a same bond follow one another; free NICs end the column.
/// </summary>
public static class NetworkLayout
{
    public static NetworkMap Build(IReadOnlyList<NodeInterfaceDto> interfaces)
    {
        var byName = interfaces.GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var rows = new Dictionary<string, double>(StringComparer.Ordinal);
        var next = 0d;

        // Bridges first (by name), then VLANs, then the rest of the right-hand column.
        var right = interfaces.Where(i => ColumnOf(i) == NetworkColumn.Bridges)
            .OrderBy(i => i.Type is "bridge" or "OVSBridge" ? 0 : i.Type == "vlan" ? 1 : 2)
            .ThenBy(i => i.Name, StringComparer.Ordinal)
            .ToList();

        double PlacePort(string name)
        {
            if (!rows.TryGetValue(name, out var row))
                rows[name] = row = next++;
            return row;
        }

        double? PlaceBond(NodeInterfaceDto bond)
        {
            if (rows.TryGetValue(bond.Name, out var placed))
                return placed;
            var slaves = bond.Slaves.Where(s => byName.TryGetValue(s, out var port) && ColumnOf(port) == NetworkColumn.Ports).Select(PlacePort).ToList();
            var row = slaves.Count > 0 ? slaves.Average() : next++;
            rows[bond.Name] = row;
            return row;
        }

        double? PlaceUpstream(string name)
        {
            if (!byName.TryGetValue(name, out var upstream))
                return null;
            return ColumnOf(upstream) switch
            {
                NetworkColumn.Ports => PlacePort(name),
                NetworkColumn.Bonds => PlaceBond(upstream),
                _ => null
            };
        }

        foreach (var item in right)
        {
            var upstream = Upstream(item).Select(PlaceUpstream).OfType<double>().ToList();
            if (upstream.Count > 0)
                rows[item.Name] = upstream.Average();
        }

        // VLAN set on a bridge (vmbr0.20): right below its bridge.
        foreach (var item in right.Where(i => !rows.ContainsKey(i.Name)).ToList())
        {
            var carrier = Upstream(item).Where(rows.ContainsKey).Select(u => rows[u]).ToList();
            if (carrier.Count > 0)
                rows[item.Name] = carrier[0] + 0.5;
        }

        // Bonds that carry no bridge, then free NICs.
        foreach (var bond in interfaces.Where(i => ColumnOf(i) == NetworkColumn.Bonds).OrderBy(i => i.Name, StringComparer.Ordinal))
            PlaceBond(bond);
        foreach (var port in interfaces.Where(i => ColumnOf(i) == NetworkColumn.Ports).OrderBy(i => i.Name, StringComparer.Ordinal))
            PlacePort(port.Name);

        // Middle and right columns: from top to bottom, at least one row between two boxes; an unattached box ends the
        // column.
        Spread(interfaces.Where(i => ColumnOf(i) == NetworkColumn.Bonds).OrderBy(i => rows[i.Name]).ThenBy(i => i.Name, StringComparer.Ordinal).ToList(),
            rows);
        Spread(right.Select((item, index) => (item, index))
            .OrderBy(x => rows.TryGetValue(x.item.Name, out var row) ? row : double.MaxValue)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList(), rows);

        var boxes = interfaces.Select(i => new NetworkBox(i.Name, ColumnOf(i), rows[i.Name], Detail(i), i))
            .OrderBy(b => b.Column).ThenBy(b => b.Row)
            .ToList();
        var links = interfaces.SelectMany(i => Upstream(i).Where(u => byName.TryGetValue(u, out var from) && ColumnOf(from) < ColumnOf(i))
                .Select(u => new NetworkLink(u, i.Name)))
            .ToList();
        return new NetworkMap(boxes, links, boxes.Count == 0 ? 0 : boxes.Max(b => b.Row) + 1);
    }

    /// <summary>Column of an interface: NIC, bond, or what uses them (bridge, VLAN…).</summary>
    public static NetworkColumn ColumnOf(NodeInterfaceDto iface) => iface.Type switch
    {
        "eth" => NetworkColumn.Ports,
        "bond" or "OVSBond" => NetworkColumn.Bonds,
        _ => NetworkColumn.Bridges
    };

    /// <summary>Short text under the name: address of a bridge (or its VLANs), mode of a bond, number of a VLAN.</summary>
    public static string? Detail(NodeInterfaceDto iface) => ColumnOf(iface) switch
    {
        NetworkColumn.Bonds => iface.BondMode,
        NetworkColumn.Bridges when iface.Type == "vlan" => iface.Cidr is { } cidr ? $"VLAN {iface.VlanId} · {cidr}" : $"VLAN {iface.VlanId}",
        NetworkColumn.Bridges => iface.Cidr ?? (iface.VlanAware ? $"VLAN {iface.BridgeVids ?? "aware"}" : null),
        _ => null
    };

    /// <summary>What carries an interface: ports of a bridge, members of a bond, carrier interface of a VLAN.</summary>
    private static IEnumerable<string> Upstream(NodeInterfaceDto iface) => iface.Type switch
    {
        "bond" or "OVSBond" => iface.Slaves,
        "vlan" => iface.VlanRawDevice is { } raw ? [raw] : [],
        _ => iface.BridgePorts
    };

    private static void Spread(IReadOnlyList<NodeInterfaceDto> column, Dictionary<string, double> rows)
    {
        double? previous = null;
        foreach (var item in column)
        {
            var row = rows.TryGetValue(item.Name, out var wanted) ? wanted : previous + 1 ?? 0;
            if (previous is { } before && row < before + 1)
                row = before + 1;
            rows[item.Name] = row;
            previous = row;
        }
    }
}
