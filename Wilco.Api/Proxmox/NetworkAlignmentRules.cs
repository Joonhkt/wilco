using System.Globalization;
using System.Net;
using System.Text.Json;
using Entities.Models;
using Entities.Validation;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Network read from a node (GET /nodes/{node}/network) and its access addresses (cluster IP, corosync links).</summary>
internal sealed record AlignmentNode(string Node, JsonElement Network, IReadOnlySet<string> AccessAddresses)
{
    /// <summary>Network changes already pending on the node ("changes" attribute of the reading): nothing is touched there.</summary>
    public bool Pending { get; init; }
}

/// <summary>Network cards of a VM or container ("net0" → raw value of the configuration).</summary>
internal sealed record AlignmentGuest(string Node, int VmId, string Name, GuestType Type, bool Running, IReadOnlyDictionary<string, string> Nets);

/// <summary>Why a bridge is not renamed automatically.</summary>
internal enum AlignmentExclusion
{
    Ovs,
    Management,
    Dependents,
    Sdn,
    Ambiguous,
    NameTaken,
    Pending,
    WilcoGuest
}

/// <summary>Bridge to rename on a node; <see cref="Excluded" /> non-null: never touched automatically.</summary>
internal sealed record AlignmentChange(string Node, string From, string To, AlignmentExclusion? Excluded, IReadOnlyList<string> Taken)
{
    public IReadOnlyList<NetworkAlignmentGuestDto> Guests { get; init; } = [];

    /// <summary>IP addresses carried by the bridge (other than access: Ceph, storage, migration), cut for a moment on apply.</summary>
    public IReadOnlyList<string> Addresses { get; init; } = [];
}

/// <summary>
///     Alignment of the network names of the nodes (pure core, tested; Health, "Align names"). The role of a bridge is what it
///     connects: its ports (a card, a VLAN, or a bond read by its cards), otherwise its network (CIDR) if it has no port. For each role
///     present on at least two nodes under several names, the most widespread name becomes the target (on a tie, the first in order). Never
///     touched automatically: the management interface (access address, corosync, gateway), a bridge that carries a VLAN of the node, an
///     SDN bridge, an ambiguous link, an OVS bridge, a target name already taken (node interface or SDN VNet), a node that already has
///     pending network changes. Addresses compared in IPv4 as in IPv6.
/// </summary>
internal static partial class NetworkAlignmentRules
{
    /// <summary>Fields copied from the old bridge to the new one (POST /nodes/{node}/network).</summary>
    private static readonly string[] _CopiedFields =
        ["bridge_ports", "bridge_stp", "bridge_fd", "bridge_vlan_aware", "bridge_vids", "cidr", "gateway", "cidr6", "gateway6", "mtu", "comments", "autostart"];

    private sealed record Bridge(string Node, string Name, string Type, string? Role, bool Ambiguous, IReadOnlyList<string> Addresses, bool Gateway);

    /// <summary>Proposed changes, sorted by node then old name (without the VMs: see <see cref="WithGuests" />).</summary>
    public static IReadOnlyList<AlignmentChange> Propose(IReadOnlyList<AlignmentNode> nodes, IReadOnlySet<string> sdnBridges,
        IReadOnlySet<string>? vnets = null)
    {
        if (nodes.Count < 2)
            return [];
        // Taken names: interfaces of the node, and SDN VNets (a bridge of the same name would conflict with the VNet).
        var namesByNode = nodes.ToDictionary(n => n.Node, n => PveJson.Objects(n.Network).Select(i => Text(i, "iface")).OfType<string>().Concat(vnets ?? new HashSet<string>())
            .ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var pending = nodes.Where(n => n.Pending).Select(n => n.Node).ToHashSet(StringComparer.Ordinal);
        var vlanParents = nodes.ToDictionary(n => n.Node, n => VlanParents(n.Network), StringComparer.Ordinal);
        var access = nodes.ToDictionary(n => n.Node, n => n.AccessAddresses.Select(Canonical).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var bridges = nodes.SelectMany(Bridges).Where(b => b.Role is not null).ToList();

        var changes = new List<AlignmentChange>();
        foreach (var group in bridges.GroupBy(b => b.Role!, StringComparer.Ordinal))
        {
            var byName = group.GroupBy(b => b.Name, StringComparer.Ordinal).ToList();
            if (byName.Count < 2 || group.Select(b => b.Node).Distinct(StringComparer.Ordinal).Count() < 2)
                continue;
            var target = byName.OrderByDescending(g => g.Select(b => b.Node).Distinct(StringComparer.Ordinal).Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .First().Key;
            foreach (var bridge in group.Where(b => b.Name != target))
            {
                var taken = namesByNode[bridge.Node];
                var several = group.Count(b => b.Node == bridge.Node) > 1;
                AlignmentExclusion? excluded =
                    pending.Contains(bridge.Node) ? AlignmentExclusion.Pending
                    : bridge.Type != "bridge" ? AlignmentExclusion.Ovs
                    : bridge.Gateway || bridge.Addresses.Any(access[bridge.Node].Contains)
                      || (bridge.Addresses.Count > 0 && access[bridge.Node].Contains(UnknownAccess)) ? AlignmentExclusion.Management
                    : vlanParents[bridge.Node].Contains(bridge.Name) ? AlignmentExclusion.Dependents
                    : sdnBridges.Contains(bridge.Name) ? AlignmentExclusion.Sdn
                    : bridge.Ambiguous || several ? AlignmentExclusion.Ambiguous
                    : taken.Contains(target) ? AlignmentExclusion.NameTaken
                    : null;
                changes.Add(new AlignmentChange(bridge.Node, bridge.Name, target, excluded, taken.Order(StringComparer.Ordinal).ToList())
                {
                    Addresses = bridge.Addresses
                });
            }
        }

        return changes.OrderBy(c => c.Node, StringComparer.Ordinal).ThenBy(c => c.From, StringComparer.Ordinal).ToList();
    }

    /// <summary>Each change with the VMs and containers of its node that have a card plugged into the old bridge.</summary>
    public static IReadOnlyList<AlignmentChange> WithGuests(IReadOnlyList<AlignmentChange> changes, IReadOnlyList<AlignmentGuest> guests) =>
        changes.Select(c => c with
        {
            Guests = guests.Where(g => g.Node == c.Node)
                .Select(g => (Guest: g, Keys: g.Nets.Where(n => BridgeOf(n.Value) == c.From).Select(n => n.Key).Order(StringComparer.Ordinal).ToList()))
                .Where(g => g.Keys.Count > 0)
                .OrderBy(g => g.Guest.VmId)
                .Select(g => new NetworkAlignmentGuestDto { VmId = g.Guest.VmId, Name = g.Guest.Name, Type = g.Guest.Type, Running = g.Guest.Running, Keys = g.Keys })
                .ToList()
        }).ToList();

    /// <summary>
    ///     Bridge that carries the VM of the application itself: never renamed automatically (once its card is cut, nobody could plug the
    ///     cards back). Changes already completed by <see cref="WithGuests" />.
    /// </summary>
    public static IReadOnlyList<AlignmentChange> WithoutWilco(IReadOnlyList<AlignmentChange> changes, IReadOnlySet<int> wilcoGuests) =>
        [.. changes.Select(c => c.Excluded is null && c.Guests.Any(g => wilcoGuests.Contains(g.VmId)) ? c with { Excluded = AlignmentExclusion.WilcoGuest } : c)];

    /// <summary>
    ///     Ticked lines checked against the proposal read again: each one must be in it (same node, same old name), not excluded, with a valid
    ///     and free target name, and two bridges of a node never go to the same name. Returns the retained changes (target name edited) or the refusals.
    /// </summary>
    public static (IReadOnlyList<AlignmentChange> Accepted, IReadOnlyList<string> Refusals) Validate(IReadOnlyList<AlignmentChange> proposal,
        IReadOnlyList<NetworkAlignmentPick> picks)
    {
        if (picks.Count == 0)
            return ([], [Messages.NetworkAlign_NothingChosen]);
        var accepted = new List<AlignmentChange>();
        var refusals = new List<string>();
        foreach (var pick in picks)
        {
            var fresh = proposal.FirstOrDefault(c => c.Node == pick.Node && c.From == pick.From);
            if (fresh is null)
                refusals.Add(F(Messages.NetworkAlign_Refused_Unknown, pick.From, pick.Node));
            else if (fresh.Excluded is { } why)
                refusals.Add(F(Messages.NetworkAlign_Refused_Excluded, pick.From, pick.Node, Reason(why, fresh.To)));
            else if (ProxmoxValidator.AlignmentTarget(pick.To, fresh.From, fresh.Taken) is { } invalid)
                refusals.Add(F(Messages.NetworkAlign_Refused_Excluded, pick.From, pick.Node, invalid));
            else
                accepted.Add(fresh with { To = pick.To.Trim() });
        }

        refusals.AddRange(accepted.GroupBy(c => (c.Node, c.To)).Where(g => g.Count() > 1)
            .Select(g => F(Messages.NetworkAlign_Refused_Duplicate, g.Key.Node, g.Key.To)));
        return refusals.Count > 0 ? ([], refusals) : (accepted, []);
    }

    /// <summary>Text of an exclusion (current language).</summary>
    public static string Reason(AlignmentExclusion exclusion, string target) => exclusion switch
    {
        AlignmentExclusion.Ovs => Messages.NetworkAlign_Excluded_Ovs,
        AlignmentExclusion.Management => Messages.NetworkAlign_Excluded_Management,
        AlignmentExclusion.Dependents => Messages.NetworkAlign_Excluded_Dependents,
        AlignmentExclusion.Sdn => Messages.NetworkAlign_Excluded_Sdn,
        AlignmentExclusion.Ambiguous => Messages.NetworkAlign_Excluded_Ambiguous,
        AlignmentExclusion.Pending => Messages.NetworkAlign_Excluded_Pending,
        AlignmentExclusion.WilcoGuest => Messages.NetworkAlign_Excluded_Wilco,
        _ => F(Messages.NetworkAlign_Excluded_Taken, target)
    };

    /// <summary>Form of the new bridge: type, target name and the configuration of the old one (ports, STP, VLAN, address, MTU, comment).</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> CreateForm(JsonElement network, string from, string to)
    {
        var old = PveJson.Objects(network).FirstOrDefault(i => Text(i, "iface") == from);
        var form = new List<KeyValuePair<string, string?>> { new("iface", to), new("type", "bridge") };
        if (old.ValueKind != JsonValueKind.Object)
            return form;
        foreach (var field in _CopiedFields)
        {
            if (Text(old, field) is { Length: > 0 } value)
                form.Add(new KeyValuePair<string, string?>(field, field == "comments" ? value.TrimEnd('\n') : value));
        }

        return form;
    }

    /// <summary>Bridge of a card ("virtio=…,bridge=vmbr1,tag=20" → "vmbr1").</summary>
    public static string? BridgeOf(string net) =>
        net.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("bridge=", StringComparison.Ordinal))?["bridge=".Length..];

    /// <summary>Cards ("net0"…) of a VM or container configuration plugged into this bridge or VNet, sorted.</summary>
    public static IReadOnlyList<string> CardsOn(JsonElement config, string bridge) =>
        config.ValueKind != JsonValueKind.Object
            ? []
            : [.. Nets(config).Where(n => BridgeOf(n.Value) == bridge).Select(n => n.Key).Order(StringComparer.Ordinal)];

    /// <summary>Network cards of a configuration ("net0" → raw value).</summary>
    public static IReadOnlyDictionary<string, string> Nets(JsonElement config) =>
        config.EnumerateObject().Where(p => p.Name.StartsWith("net", StringComparison.Ordinal) && p.Name.Length > 3 && p.Name[3..].All(char.IsAsciiDigit)
                                            && p.Value.ValueKind == JsonValueKind.String)
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);

    /// <summary>Card plugged back: only "bridge=old" becomes "bridge=new", the rest (MAC address, VLAN, firewall) unchanged.</summary>
    public static string Rewrite(string net, string from, string to) =>
        string.Join(',', net.Split(',').Select(p => p.Trim() == $"bridge={from}" ? $"bridge={to}" : p));

    /// <summary>True when the network read again carries the new bridge and no longer the old one.</summary>
    public static bool Applied(JsonElement network, string from, string to)
    {
        var names = PveJson.Objects(network).Select(i => Text(i, "iface")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return names.Contains(to) && !names.Contains(from);
    }

    /// <summary>Access addresses of a node: IP read from /cluster/status and corosync addresses (ring0_addr…) from /cluster/config/nodes.</summary>
    public static IReadOnlySet<string> AccessAddresses(string node, JsonElement clusterStatus, JsonElement corosyncNodes)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in PveJson.Objects(clusterStatus).Where(i => Text(i, "type") == "node" && Text(i, "name") == node))
        {
            if (Text(item, "ip") is { } ip)
                set.Add(ip);
        }

        foreach (var item in PveJson.Objects(corosyncNodes).Where(i => Text(i, "name") == node || Text(i, "node") == node))
        {
            // "ringN_addr" as well as "linkN_addr" (corosync 3); an address given by a host name cannot be compared to an IP: all
            // the addressed bridges of the node are then taken as access ones, never renamed.
            foreach (var property in item.EnumerateObject().Where(p => CorosyncAddressKey().IsMatch(p.Name)))
            {
                if (Text(item, property.Name) is { } address)
                    set.Add(System.Net.IPAddress.TryParse(address, out _) ? address : UnknownAccess);
            }
        }

        return set;
    }

    /// <summary>Access address given by a host name: any bridge that carries an address on this node may carry it.</summary>
    internal const string UnknownAccess = "*";

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:ring|link)[0-9]{1,9}_addr$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex CorosyncAddressKey();

    /// <summary>SDN bridges ("bridge" field of the zones of /cluster/sdn/zones).</summary>
    public static IReadOnlySet<string> SdnBridges(JsonElement zones) =>
        PveJson.Objects(zones).Select(z => Text(z, "bridge")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>Names of the SDN VNets ("vnet" field of /cluster/sdn/vnets).</summary>
    public static IReadOnlySet<string> VnetNames(JsonElement vnets) =>
        PveJson.Objects(vnets).Select(v => Text(v, "vnet")).OfType<string>().ToHashSet(StringComparer.Ordinal);

    // ------------------------------------------------------------------ lecture

    private static IEnumerable<Bridge> Bridges(AlignmentNode node)
    {
        var items = PveJson.Objects(node.Network).ToList();
        var byName = items.Where(i => Text(i, "iface") is not null).GroupBy(i => Text(i, "iface")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var item in items)
        {
            var type = Text(item, "type");
            if (type is not ("bridge" or "OVSBridge") || Text(item, "iface") is not { } name)
                continue;
            var ambiguous = false;
            var ports = NodeParsers.PortNames(Text(item, type == "bridge" ? "bridge_ports" : "ovs_ports")).Select(p =>
            {
                if (!byName.TryGetValue(p, out var port) || Text(port, "type") is not ("bond" or "OVSBond"))
                    return p;
                var slaves = NodeParsers.PortNames(Text(port, Text(port, "type") == "bond" ? "slaves" : "ovs_bonds")).Order(StringComparer.Ordinal).ToList();
                ambiguous |= slaves.Count == 0;
                return $"bond({string.Join('+', slaves)})";
            }).Order(StringComparer.Ordinal).ToList();
            var cidr = Text(item, "cidr");
            var role = ports.Count > 0 ? "ports:" + string.Join(' ', ports) : Network(cidr) is { } net ? "cidr:" + net : null;
            // IPv4 and IPv6 addresses (address/cidr, address6/cidr6), in canonical form to compare with the access addresses.
            var addresses = new[] { Text(item, "address"), cidr?.Split('/')[0], Text(item, "address6"), Text(item, "cidr6")?.Split('/')[0] }
                .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => Canonical(a!)).Distinct(StringComparer.Ordinal).ToList();
            yield return new Bridge(node.Node, name, type, role, ambiguous, addresses, Text(item, "gateway") is { Length: > 0 } || Text(item, "gateway6") is { Length: > 0 });
        }
    }

    /// <summary>Address in canonical form ("2001:DB8:0::1" → "2001:db8::1"); a host name stays as is.</summary>
    internal static string Canonical(string address) =>
        IPAddress.TryParse(address.Trim(), out var ip) ? ip.ToString() : address.Trim();

    /// <summary>Bridges on which a VLAN of the node relies ("vmbr0.20", or vlan-raw-device).</summary>
    private static HashSet<string> VlanParents(JsonElement network) =>
        PveJson.Objects(network).Where(i => Text(i, "type") == "vlan")
            .Select(i => Text(i, "vlan-raw-device") ?? (Text(i, "iface") is { } n && n.LastIndexOf('.') is > 0 and var dot ? n[..dot] : null))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>Network of an IPv4 CIDR ("10.0.0.11/24" → "10.0.0.0/24"); null if unreadable.</summary>
    internal static string? Network(string? cidr)
    {
        var parts = cidr?.Split('/');
        if (parts is not [var ip, var bits] || !IPAddress.TryParse(ip, out var address) || !int.TryParse(bits, CultureInfo.InvariantCulture, out var prefix)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || prefix is < 0 or > 32)
            return null;
        var bytes = address.GetAddressBytes();
        var value = (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        var masked = value & mask;
        return $"{masked >> 24}.{(masked >> 16) & 255}.{(masked >> 8) & 255}.{masked & 255}/{prefix}";
    }


    private static string? Text(JsonElement item, string name) => NodeParsers.Text(item, name);
}
