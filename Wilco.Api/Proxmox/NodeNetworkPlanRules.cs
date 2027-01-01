using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Network interface read for the plan of the new host (GET /nodes/{node}/network), with what the plan copies.</summary>
internal sealed record PlanIface(string Name, string Type, int? Mtu, IReadOnlyList<string> Ports, string? Cidr, string? BondMode, string? HashPolicy,
    bool VlanAware, string? Vids, int? VlanId, string? Comment, string? VlanRawDevice = null)
{
    public KeptAddresses Kept { get; init; }
}

/// <summary>Proposed network: bond, VLAN, jumbo, the lines sent to "net-apply" and what changes (one sentence per line).</summary>
internal sealed record NetworkPlan(string? Bond, IReadOnlyList<string> Slaves, NodeBondMode Mode, IReadOnlyList<NodeVlanDto> Vlans, int JumboMtu, bool Jumbo,
    IReadOnlyList<NetPlanLine> Lines, IReadOnlyList<string> Changes, string? Blocked);

/// <summary>
///     Network of the new host copied from the model host (pure core, tested): its bond (cards of the same name, LACP or active/passive), its
///     bridges (same ports, VLAN, MTU), its retained VLANs with an address ending like that of the new host (10.0.30.11/24 on pve1, new host
///     10.0.0.14 → 10.0.30.14/24), jumbo frames if they are kept. The address and gateway of the main bridge of the new host do not
///     change: the SSH key reaches it at the same address. Nothing is proposed for an interface already as it should be.
/// </summary>
internal static class NodeNetworkPlanRules
{
    private static readonly HashSet<string> _Types = new(["eth", "bond", "bridge", "vlan"], StringComparer.Ordinal);

    /// <summary>Cards, bonds, bridges and VLANs of a GET /nodes/{node}/network answer.</summary>
    public static IReadOnlyList<PlanIface> Read(JsonElement network)
    {
        if (network.ValueKind != JsonValueKind.Array)
            return [];
        return network.EnumerateArray()
            .Where(i => i.ValueKind == JsonValueKind.Object && NodeParsers.Text(i, "iface") is not null && NodeParsers.Text(i, "type") is { } type && _Types.Contains(type))
            .Select(i =>
            {
                var name = NodeParsers.Text(i, "iface")!;
                var type = NodeParsers.Text(i, "type")!;
                var ports = type switch
                {
                    "bridge" => NodeParsers.Text(i, "bridge_ports"),
                    "bond" => NodeParsers.Text(i, "slaves"),
                    _ => null
                };
                var vlanId = NodeParsers.Number(i, "vlan-id") is { } id ? (int)id
                    : type == "vlan" && name.LastIndexOf('.') is > 0 and var dot && int.TryParse(name[(dot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var tail) ? tail
                    : (int?)null;
                return new PlanIface(name, type, NodeParsers.Number(i, "mtu") is { } mtu and > 0 ? (int)mtu : null,
                    (ports ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "none").ToList(), NodeParsers.Text(i, "cidr"),
                    NodeParsers.Text(i, "bond_mode"), NodeParsers.Text(i, "bond_xmit_hash_policy"), NodeParsers.Number(i, "bridge_vlan_aware") is 1,
                    NodeParsers.Text(i, "bridge_vids"), vlanId, NodeParsers.Text(i, "comments")?.Trim(),
                    type == "vlan" ? NodeParsers.Text(i, "vlan-raw-device") : null) { Kept = KeptAddresses.Of(i) };
            })
            .ToList();
    }

    /// <summary>
    ///     Address of the new host on a network of the model host: that of the model ("10.0.30.11/24"), its last part replaced by that
    ///     of the new host ("10.0.0.14"); null if either is not an IPv4, or if the resulting address leaves the model's network (prefix
    ///     longer than /24) or is its network or broadcast address.
    /// </summary>
    public static string? DeriveCidr(string? memberCidr, string hostAddress)
    {
        if (memberCidr?.Split('/') is not [var address, var prefix] || !NodeSshRules.IsRouteTarget(address) || !NodeSshRules.IsRouteTarget(hostAddress)
            || !int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length is < 8 or > 30)
            return null;
        var candidate = $"{address[..(address.LastIndexOf('.') + 1)]}{hostAddress[(hostAddress.LastIndexOf('.') + 1)..]}";
        // Prefix longer than /24: the derived address may fall outside the model's network, or on its network or broadcast address.
        if (!System.Net.IPAddress.TryParse(address, out var model) || !System.Net.IPAddress.TryParse(candidate, out var derived))
            return null;
        var mask = length == 0 ? 0u : uint.MaxValue << (32 - length);
        var network = Value(model) & mask;
        var value = Value(derived);
        return (value & mask) != network || value == network || value == (network | ~mask) ? null : $"{candidate}/{length}";
    }

    private static uint Value(System.Net.IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
    }

    /// <summary>Readable name of a VLAN: its comment, "Corosync" if it carries a cluster link, otherwise its network ("10.0.30.0/24").</summary>
    public static string VlanLabel(PlanIface vlan, IReadOnlyCollection<string> corosyncAddresses)
    {
        if (vlan.Comment is { Length: > 0 } comment)
            return comment;
        var address = vlan.Cidr?.Split('/')[0];
        if (address is not null && corosyncAddresses.Contains(address))
            return "Corosync";
        return vlan.Cidr?.Split('/') is [var ip, var prefix] && ip.LastIndexOf('.') is > 0 and var dot ? $"{ip[..dot]}.0/{prefix}" : Messages.Onboard_NetVlanNoAddress;
    }

    /// <summary>
    ///     Plan of the new host from the model host; <paramref name="mode" />, <paramref name="vlans" />, <paramref name="jumbo" /> null: the
    ///     model's choices (its bond mode, all its VLANs, its jumbo frames).
    /// </summary>
    public static NetworkPlan Plan(IReadOnlyList<PlanIface> member, IReadOnlyList<PlanIface> host, string hostAddress, string node, NodeBondMode? mode,
        IReadOnlyCollection<string>? vlans, bool? jumbo, IReadOnlyCollection<string> corosyncAddresses)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(host);
        var bond = member.FirstOrDefault(i => i.Type == "bond");
        var chosenMode = mode ?? (bond?.BondMode == "active-backup" ? NodeBondMode.ActiveBackup : NodeBondMode.Lacp);
        var jumboMtu = member.Select(i => i.Mtu ?? HostRules.DefaultMtu).DefaultIfEmpty(HostRules.DefaultMtu).Max() is var top and > HostRules.DefaultMtu ? top : 0;
        var keepJumbo = jumboMtu > 0 && (jumbo ?? true);
        var allVlans = member.Where(i => i.Type == "vlan").OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
        var chosen = vlans is null ? allVlans.Select(v => v.Name).ToHashSet(StringComparer.Ordinal) : vlans.ToHashSet(StringComparer.Ordinal);
        var vlanDtos = allVlans.Select(v => new NodeVlanDto
        {
            Iface = v.Name, Id = v.VlanId ?? 0, Label = VlanLabel(v, corosyncAddresses), Cidr = DeriveCidr(v.Cidr, hostAddress), Selected = chosen.Contains(v.Name)
        }).ToList();

        // Cards of the model's bridges and bond: they must have the same name on the new host (Checks step, "Network cards").
        var memberCards = member.Where(i => i.Type == "eth").Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var hostByName = host.GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var needed = member.Where(i => i.Type is "bond" or "bridge").SelectMany(i => i.Ports).Where(memberCards.Contains).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        var absent = needed.Where(c => !hostByName.TryGetValue(c, out var card) || card.Type != "eth").ToList();
        if (absent.Count > 0)
            return new NetworkPlan(bond?.Name, bond?.Ports ?? [], chosenMode, vlanDtos, jumboMtu, keepJumbo, [], [],
                F(Messages.Onboard_NetMissingNics, node, ObjectList.Block(absent)));

        var lines = new List<NetPlanLine>();
        var changes = new List<string>();
        var losing = new List<string>();
        int? Mtu(PlanIface i) => keepJumbo && i.Mtu is > HostRules.DefaultMtu ? i.Mtu : null;

        void Add(PlanIface? existing, string type, string name, List<KeyValuePair<string, string>> values, string change)
        {
            // Already so on the new host: nothing to send.
            if (existing is not null && Same(existing, values))
                return;
            values.Insert(0, new("type", type));
            if (existing is null)
                values.Add(new("autostart", "1"));
            else
                Keep(existing, values);
            lines.Add(new NetPlanLine(existing is null, name, values));
            changes.Add(change);
        }

        void Keep(PlanIface existing, List<KeyValuePair<string, string>> values)
        {
            if (!existing.Kept.Complete(values, NodeSshRules.NetPlanKeys) && !losing.Contains(existing.Name))
                losing.Add(existing.Name);
        }

        foreach (var card in member.Where(i => i.Type == "eth" && needed.Contains(i.Name) && Mtu(i) is not null))
            Add(hostByName[card.Name], "eth", card.Name, [new("mtu", Mtu(card)!.Value.ToString(CultureInfo.InvariantCulture))],
                F(Messages.Onboard_NetCardMtu, card.Name, HostRules.Number(Mtu(card)!.Value)));

        if (bond is not null)
        {
            // Cards of the bond still ports of a bridge of the new host (vmbr0 on eno1): freed first (Proxmox refuses a card already taken),
            // as one would do by hand; nothing is applied before the end (interfaces.new).
            foreach (var used in host.Where(i => i.Type == "bridge" && i.Ports.Intersect(bond.Ports, StringComparer.Ordinal).Any()))
            {
                var rest = used.Ports.Except(bond.Ports, StringComparer.Ordinal).ToList();
                List<KeyValuePair<string, string>> freed =
                    [new("type", "bridge"), rest.Count == 0 ? new("delete", "bridge_ports") : new("bridge_ports", string.Join(' ', rest))];
                Keep(used, freed);
                lines.Add(new NetPlanLine(false, used.Name, freed));
            }

            var values = new List<KeyValuePair<string, string>>
            {
                new("slaves", string.Join(' ', bond.Ports)), new("bond_mode", chosenMode == NodeBondMode.Lacp ? "802.3ad" : "active-backup")
            };
            if (chosenMode == NodeBondMode.Lacp)
                values.Add(new("bond_xmit_hash_policy", bond.HashPolicy ?? "layer3+4"));
            else if (bond.Ports.Count > 0)
                values.Add(new("bond-primary", bond.Ports[0]));
            if (Mtu(bond) is { } mtu)
                values.Add(new("mtu", mtu.ToString(CultureInfo.InvariantCulture)));
            Add(hostByName.GetValueOrDefault(bond.Name), "bond", bond.Name, values, F(chosenMode == NodeBondMode.Lacp ? Messages.Onboard_NetBondLacp : Messages.Onboard_NetBondBackup,
                bond.Name, string.Join(" + ", bond.Ports)));
        }

        foreach (var bridge in member.Where(i => i.Type == "bridge").OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            var existing = hostByName.GetValueOrDefault(bridge.Name);
            // Bridge without a card (internal): no port to give.
            var values = new List<KeyValuePair<string, string>>();
            if (bridge.Ports.Count > 0)
                values.Add(new("bridge_ports", string.Join(' ', bridge.Ports)));
            if (bridge.VlanAware)
                values.Add(new("bridge_vlan_aware", "1"));
            if (bridge.VlanAware && bridge.Vids is { Length: > 0 } vids)
                values.Add(new("bridge_vids", vids));
            if (Mtu(bridge) is { } mtu)
                values.Add(new("mtu", mtu.ToString(CultureInfo.InvariantCulture)));
            // Bridge missing from the new host: its address on this network; bridge present (the main one): its address and gateway stay.
            var cidr = existing is null ? DeriveCidr(bridge.Cidr, hostAddress) : null;
            if (cidr is not null)
                values.Add(new("cidr", cidr));
            var ports = bridge.Ports.Count == 0 ? "—" : string.Join(" + ", bridge.Ports);
            Add(existing, "bridge", bridge.Name, values, cidr is null ? F(Messages.Onboard_NetBridge, bridge.Name, ports) : F(Messages.Onboard_NetBridgeAddress, bridge.Name, ports, cidr));
        }

        foreach (var vlan in allVlans.Where(v => chosen.Contains(v.Name)))
        {
            var values = new List<KeyValuePair<string, string>>();
            // Name without "interface.number": Proxmox guesses neither the carrier interface nor the number, they are set on creation.
            if (vlan is { VlanRawDevice: { Length: > 0 } rawDevice, VlanId: { } vlanId } && vlan.Name != $"{rawDevice}.{vlanId.ToString(CultureInfo.InvariantCulture)}")
            {
                values.Add(new("vlan-raw-device", rawDevice));
                values.Add(new("vlan-id", vlanId.ToString(CultureInfo.InvariantCulture)));
            }

            var cidr = DeriveCidr(vlan.Cidr, hostAddress);
            if (cidr is not null)
                values.Add(new("cidr", cidr));
            if (Mtu(vlan) is { } mtu)
                values.Add(new("mtu", mtu.ToString(CultureInfo.InvariantCulture)));
            if (values.Count == 0)
                values.Add(new("autostart", "1"));
            Add(hostByName.GetValueOrDefault(vlan.Name), "vlan", vlan.Name, values, F(Messages.Onboard_NetVlan, vlan.Name, cidr ?? "—"));
        }

        if (losing.Count > 0)
            return new NetworkPlan(bond?.Name, bond?.Ports ?? [], chosenMode, vlanDtos, jumboMtu, keepJumbo, [], [],
                ObjectList.Lines(losing.Select(name => F(Messages.NodeNet_LosesIpv6, name, node))));
        return new NetworkPlan(bond?.Name, bond?.Ports ?? [], chosenMode, vlanDtos, jumboMtu, keepJumbo, lines, changes, null);
    }

    /// <summary>The interface of the new host already has these values (ports, mode, MTU, address): nothing to change.</summary>
    private static bool Same(PlanIface existing, IReadOnlyList<KeyValuePair<string, string>> values) => values.All(v => v.Key switch
    {
        "slaves" or "bridge_ports" => string.Join(' ', existing.Ports.Order(StringComparer.Ordinal))
                                      == string.Join(' ', v.Value.Split(' ').Order(StringComparer.Ordinal)),
        "bond_mode" => existing.BondMode == v.Value,
        "bond_xmit_hash_policy" => existing.HashPolicy == v.Value,
        "mtu" => (existing.Mtu ?? HostRules.DefaultMtu).ToString(CultureInfo.InvariantCulture) == v.Value,
        "cidr" => existing.Cidr == v.Value,
        "bridge_vlan_aware" => existing.VlanAware,
        "bridge_vids" => existing.Vids == v.Value,
        _ => true
    });
}
