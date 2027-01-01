using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     SDN page: readings of /cluster/sdn (zones, VNets, subnets, with "pending=1") and of the nodes (bridges, zone state), and the
///     forms of the writes. Real format: a pending object carries "state" (new, changed, deleted) and "pending" (values to
///     apply, "deleted" for a removed value); 0/1 booleans.
/// </summary>
internal static class SdnParsers
{
    /// <summary>GET /cluster/sdn/zones?pending=1: values to apply and pending change, sorted by name.</summary>
    public static IReadOnlyList<SdnZoneDto> Zones(JsonElement zones) =>
        Items(zones, "zone").Select(z => new SdnZoneDto
        {
            Name = z.Name, Type = Text(z.Values, "type") ?? "", Bridge = Text(z.Values, "bridge"), Peers = Text(z.Values, "peers"),
            Mtu = Number(z.Values, "mtu") is { } mtu ? (int)mtu : null, Dhcp = Text(z.Values, "dhcp") == "dnsmasq", Change = z.Change,
            Tag = Number(z.Values, "tag") is { } tag ? (int)tag : null, VlanProtocol = Text(z.Values, "vlan-protocol"),
            Ipam = Text(z.Values, "ipam"), Dns = Text(z.Values, "dns"), ReverseDns = Text(z.Values, "reversedns"), DnsZone = Text(z.Values, "dnszone"),
            // Empty: the shared empty list (record equality).
            Nodes = Text(z.Values, "nodes") is { Length: > 0 } nodes ? nodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : []
        }).OrderBy(z => z.Name, StringComparer.Ordinal).ToList();

    /// <summary>GET /cluster/sdn/vnets?pending=1.</summary>
    public static IReadOnlyList<SdnVnetDto> Vnets(JsonElement vnets) =>
        VnetsAsListed(vnets).OrderBy(v => v.Zone, StringComparer.Ordinal).ThenBy(v => v.Name, StringComparer.Ordinal).ToList();

    /// <summary>GET /cluster/sdn/vnets?pending=1, in Proxmox order (Network report).</summary>
    public static IEnumerable<SdnVnetDto> VnetsAsListed(JsonElement vnets) =>
        Items(vnets, "vnet").Select(v => new SdnVnetDto
        {
            Name = v.Name, Zone = Text(v.Values, "zone") ?? "", Tag = Number(v.Values, "tag") is { } tag ? (int)tag : null, Alias = Text(v.Values, "alias"),
            Change = v.Change
        });

    /// <summary>GET /cluster/sdn/vnets/{vnet}/subnets?pending=1: network (cidr, otherwise taken from the identifier), gateway, SNAT, DHCP ranges.</summary>
    public static IReadOnlyList<SdnSubnetDto> Subnets(string vnet, JsonElement subnets, SdnChange? forced = null) =>
        Items(subnets, "subnet").Select(s => new SdnSubnetDto
        {
            Id = s.Name, Vnet = vnet, Cidr = Text(s.Values, "cidr") ?? CidrOf(s.Name) ?? s.Name, Gateway = Text(s.Values, "gateway"),
            Snat = Flag(s.Values, "snat"), DhcpRanges = Ranges(s.Values.GetValueOrDefault("dhcp-range")), Change = forced ?? s.Change
        }).ToList();

    /// <summary>"zone-10.0.140.0-24" → "10.0.140.0/24" (identifier of a subnet); null if it is not one.</summary>
    public static string? CidrOf(string id)
    {
        var parts = id.Split('-');
        return parts.Length >= 3 && NetworkAddress.Ip(parts[^2]) is not null ? $"{parts[^2]}/{parts[^1]}" : null;
    }

    /// <summary>GET /nodes/{n}/network: the bridges (bridge, OVSBridge), sorted.</summary>
    public static IReadOnlyList<string> Bridges(JsonElement network) =>
        network.ValueKind != JsonValueKind.Array
            ? []
            : network.EnumerateArray()
                .Where(i => NodeParsers.Text(i, "type") is "bridge" or "OVSBridge" && NodeParsers.Text(i, "iface") is not null)
                .Select(i => NodeParsers.Text(i, "iface")!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>GET /nodes/{n}/network: addresses of the node itself (the bridges of the VNets are not its own).</summary>
    public static IReadOnlyList<SdnNodeNetwork> Networks(JsonElement network) =>
        [.. NodeParsers.Network(network).Where(i => i.Type != "vnet")
            .SelectMany(i => new[] { i.Cidr, i.Cidr6 }.OfType<string>().Select(c => new SdnNodeNetwork(i.Name, c)))];

    /// <summary>
    ///     GET /nodes/{n}/network: "vnet" type interfaces (SDN VNets applied on the node), which give away an SDN even when the token,
    ///     without SDN.Audit, sees none in /cluster/sdn (Health).
    /// </summary>
    public static IReadOnlyList<string> NodeVnets(JsonElement network) =>
        network.ValueKind != JsonValueKind.Array
            ? []
            : network.EnumerateArray()
                .Where(i => NodeParsers.Text(i, "type") == "vnet" && NodeParsers.Text(i, "iface") is not null)
                .Select(i => NodeParsers.Text(i, "iface")!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>GET /nodes/{n}/sdn/zones: state of each zone on the node (available, pending, error).</summary>
    public static IReadOnlyList<(string Zone, string? Status)> NodeZones(JsonElement zones) =>
        zones.ValueKind != JsonValueKind.Array
            ? []
            : zones.EnumerateArray().Where(z => NodeParsers.Text(z, "zone") is not null)
                .Select(z => (NodeParsers.Text(z, "zone")!, NodeParsers.Text(z, "status"))).ToList();

    /// <summary>Node as seen by the page: zones pending and in error; the other states count as applied.</summary>
    public static SdnNodeDto Node(string name, IReadOnlyList<string> bridges, IReadOnlyList<(string Zone, string? Status)> zones) => new()
    {
        Name = name, Online = true, Bridges = bridges,
        PendingZones = zones.Where(z => z.Status == "pending").Select(z => z.Zone).ToList(),
        ErrorZones = zones.Where(z => z.Status == "error").Select(z => z.Zone).ToList()
    };

    /// <summary>GET /cluster/sdn/ipams or /cluster/sdn/dns: identifiers ("ipam", "dns"), sorted.</summary>
    public static IReadOnlyList<string> Ids(JsonElement items, string key) =>
        items.ValueKind != JsonValueKind.Array
            ? []
            : [.. items.EnumerateArray().Select(i => NodeParsers.Text(i, key)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>GET /cluster/sdn/ipams/{ipam}: IPAM type (pve, netbox, phpipam); null if missing.</summary>
    public static string? IpamType(JsonElement ipam) => ipam.ValueKind == JsonValueKind.Object ? NodeParsers.Text(ipam, "type") : null;

    /// <summary>
    ///     GET /cluster/sdn/ipams/{ipam}/status: addresses of the VNet (other VNets discarded), gateways marked, sorted by address;
    ///     "gateway" 0/1, "vmid" absent for a reservation made by hand. Proxmox only puts zones with DHCP there; an entry
    ///     without "vnet" is kept if its "subnet" is a subnet of the VNet (<paramref name="subnets" />).
    /// </summary>
    public static IReadOnlyList<SdnIpDto> IpamStatus(JsonElement status, string vnet, IReadOnlyCollection<string>? subnets = null) =>
        status.ValueKind != JsonValueKind.Array
            ? []
            : [.. status.EnumerateArray()
                .Where(i => i.ValueKind == JsonValueKind.Object && NodeParsers.Text(i, "ip") is not null && OfVnet(i, vnet, subnets))
                .Select(i => new SdnIpDto
                {
                    Ip = NodeParsers.Text(i, "ip")!, Subnet = NodeParsers.Text(i, "subnet"), Mac = NodeParsers.Text(i, "mac"),
                    Hostname = NodeParsers.Text(i, "hostname"), Gateway = NodeParsers.Flag(i, "gateway"),
                    VmId = NodeParsers.Number(i, "vmid") is { } id and > 0 ? (int)id : null
                })
                .OrderBy(i => NetworkAddress.Ip(i.Ip)?.GetAddressBytes() is { Length: 4 } b ? ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3] : long.MaxValue)
                .ThenBy(i => i.Ip, StringComparer.Ordinal)];

    // ------------------------------------------------------------------ formulaires

    /// <summary>POST /cluster/sdn/zones (creation) or PUT /cluster/sdn/zones/{zone} (modification, type unchanged).</summary>
    public static List<KeyValuePair<string, string?>> ZoneForm(SdnZoneRequest request, bool create, string type)
    {
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        if (create)
        {
            form.Add(new("zone", request.Name));
            form.Add(new("type", type));
            form.Add(new("ipam", string.IsNullOrWhiteSpace(request.Ipam) ? "pve" : request.Ipam.Trim()));
        }
        else if (!string.IsNullOrWhiteSpace(request.Ipam))
            form.Add(new("ipam", request.Ipam.Trim()));

        // DNS of the zone: null = unchanged, empty = removed (on modification).
        foreach (var (key, value) in new[] { ("dns", request.Dns), ("reversedns", request.ReverseDns), ("dnszone", request.DnsZone) })
        {
            if (!string.IsNullOrWhiteSpace(value))
                form.Add(new(key, value.Trim()));
            else if (!create && value is not null)
                delete.Add(key);
        }

        if (SdnRules.UsesBridge(type))
            form.Add(new("bridge", request.Bridge?.Trim()));
        if (type == "vxlan")
            form.Add(new("peers", string.Join(',', NetworkAddress.Split(request.Peers))));
        // QinQ: service VLAN on the bridge, 802.1q protocol by default (not written).
        if (type == "qinq")
        {
            form.Add(new("tag", request.Tag?.ToString(CultureInfo.InvariantCulture)));
            if (request.VlanProtocol is "802.1ad")
                form.Add(new("vlan-protocol", request.VlanProtocol));
            else if (!create)
                delete.Add("vlan-protocol");
        }

        // Nodes of the zone: empty = all.
        if (request.Nodes.Count > 0)
            form.Add(new("nodes", string.Join(',', request.Nodes.Order(StringComparer.Ordinal))));
        else if (!create)
            delete.Add("nodes");
        if (type == "simple")
        {
            if (request.Dhcp)
                form.Add(new("dhcp", "dnsmasq"));
            else if (!create)
                delete.Add("dhcp");
        }

        if (request.Mtu is { } mtu)
            form.Add(new("mtu", mtu.ToString(CultureInfo.InvariantCulture)));
        else if (!create)
            delete.Add("mtu");
        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;
    }

    /// <summary>POST /cluster/sdn/vnets or PUT /cluster/sdn/vnets/{vnet}: zone, number (absent in a simple zone), alias.</summary>
    public static List<KeyValuePair<string, string?>> VnetForm(SdnVnetRequest request, bool create)
    {
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        if (create)
            form.Add(new("vnet", request.Name));
        form.Add(new("zone", request.Zone));
        if (request.Tag is { } tag)
            form.Add(new("tag", tag.ToString(CultureInfo.InvariantCulture)));
        else if (!create)
            delete.Add("tag");
        if (!string.IsNullOrWhiteSpace(request.Alias))
            form.Add(new("alias", request.Alias.Trim()));
        else if (!create)
            delete.Add("alias");
        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;
    }

    /// <summary>
    ///     POST /cluster/sdn/vnets/{vnet}/subnets (<paramref name="existing" /> null) or PUT …/subnets/{id}: gateway, SNAT (0/1), DHCP range.
    ///     The window only shows the first range: the following ones are kept. Outside a simple zone (SNAT and DHCP absent from the window),
    ///     existing SNAT and ranges are never removed.
    /// </summary>
    public static List<KeyValuePair<string, string?>> SubnetForm(SdnSubnetRequest request, SdnSubnetDto? existing, bool simpleZone)
    {
        var create = existing is null;
        var form = new List<KeyValuePair<string, string?>>();
        var delete = new List<string>();
        if (create)
        {
            form.Add(new("subnet", request.Cidr.Trim()));
            form.Add(new("type", "subnet"));
        }

        if (!string.IsNullOrWhiteSpace(request.Gateway))
            form.Add(new("gateway", request.Gateway.Trim()));
        else if (!create)
            delete.Add("gateway");
        if (request.Snat)
            form.Add(new("snat", "1"));
        else if (!create && simpleZone)
            delete.Add("snat");
        var ranges = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.DhcpStart) && !string.IsNullOrWhiteSpace(request.DhcpEnd))
            ranges.Add(RangeText(request.DhcpStart.Trim(), request.DhcpEnd.Trim()));
        if (existing is not null && (simpleZone || ranges.Count > 0))
            ranges.AddRange(existing.DhcpRanges.Skip(1).Select(r => RangeText(r.Start, r.End)));
        ranges = ranges.Distinct(StringComparer.Ordinal).ToList();
        form.AddRange(ranges.Select(r => new KeyValuePair<string, string?>("dhcp-range", r)));
        if (ranges.Count == 0 && !create && simpleZone)
            delete.Add("dhcp-range");
        if (delete.Count > 0)
            form.Add(new("delete", string.Join(',', delete)));
        return form;
    }

    private static string RangeText(string start, string end) => $"start-address={start},end-address={end}";

    // ------------------------------------------------------------------ aides

    private sealed record Item(string Name, Dictionary<string, JsonElement> Values, SdnChange Change);

    /// <summary>
    ///     Objects of a "pending=1" list: current values, replaced by the pending ones ("pending"), a "deleted" value removed;
    ///     an object without "state" is applied as is.
    /// </summary>
    private static IEnumerable<Item> Items(JsonElement list, string idKey)
    {
        foreach (var entry in PveJson.Objects(list))
        {
            if (NodeParsers.Text(entry, idKey) is not { } name)
                continue;
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in entry.EnumerateObject().Where(p => p.Name is not ("state" or "pending" or "digest")))
                values[property.Name] = property.Value;
            if (entry.TryGetProperty("pending", out var pending) && pending.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in pending.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "deleted")
                        values.Remove(property.Name);
                    else
                        values[property.Name] = property.Value;
                }
            }

            // Without "state" but with pending values (key added to an existing object): changed anyway.
            var change = NodeParsers.Text(entry, "state") switch
            {
                "new" => SdnChange.New,
                "changed" => SdnChange.Changed,
                "deleted" => SdnChange.Deleted,
                _ when pending.ValueKind == JsonValueKind.Object && pending.EnumerateObject().Any() => SdnChange.Changed,
                _ => SdnChange.None
            };
            yield return new Item(name, values, change);
        }
    }

    private static string? Text(Dictionary<string, JsonElement> values, string key) =>
        values.TryGetValue(key, out var value) && PveJson.Text(value) is { Length: > 0 } text ? text : null;

    private static double? Number(Dictionary<string, JsonElement> values, string key) =>
        Text(values, key) is { } text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool Flag(Dictionary<string, JsonElement> values, string key) =>
        values.TryGetValue(key, out var value) && (value.ValueKind == JsonValueKind.True || Text(values, key) == "1");

    /// <summary>"dhcp-range": list of "start-address=…,end-address=…" strings or of { start-address, end-address } objects.</summary>
    private static IReadOnlyList<SdnDhcpRange> Ranges(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            return value.ValueKind == JsonValueKind.String && Range(value) is { } single ? [single] : [];
        return value.EnumerateArray().Select(Range).OfType<SdnDhcpRange>().ToList();
    }

    private static SdnDhcpRange? Range(JsonElement range)
    {
        if (range.ValueKind == JsonValueKind.Object)
        {
            return NodeParsers.Text(range, "start-address") is { } start && NodeParsers.Text(range, "end-address") is { } end ? new SdnDhcpRange(start, end) : null;
        }

        if (range.ValueKind != JsonValueKind.String)
            return null;
        var parts = (range.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        return parts.TryGetValue("start-address", out var first) && parts.TryGetValue("end-address", out var last) ? new SdnDhcpRange(first, last) : null;
    }

    private static bool OfVnet(JsonElement entry, string vnet, IReadOnlyCollection<string>? subnets) =>
        NodeParsers.Text(entry, "vnet") is { } owner
            ? owner == vnet
            : subnets is not null && NodeParsers.Text(entry, "subnet") is { } subnet && subnets.Contains(subnet, StringComparer.OrdinalIgnoreCase);
}
