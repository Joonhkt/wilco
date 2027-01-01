using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Network of a node edited from the application, pure core. Invariants: the interface that carries the management address, its
///     ports, the NICs of its bonds and the interface of its VLAN (the "management chain") are never removed, and are only edited with
///     the "console access" box; the management address is never emptied; a port already taken elsewhere is refused; only one gateway per
///     node. The application (elsewhere) always goes through the automatic rollback.
/// </summary>
public static partial class NodeNetworkEditRules
{
    /// <summary>Bond modes accepted by Proxmox.</summary>
    public static IReadOnlyList<string> BondModes { get; } =
        ["active-backup", "802.3ad", "balance-rr", "balance-xor", "broadcast", "balance-tlb", "balance-alb"];

    /// <summary>Hash policies of an 802.3ad or balance-xor bond.</summary>
    public static IReadOnlyList<string> HashPolicies { get; } = ["layer2", "layer2+3", "layer3+4"];

    /// <summary>Accepted MTU (Proxmox: 1280 to 65520).</summary>
    public const int MtuMin = 1280;

    public const int MtuMax = 65520;

    [GeneratedRegex(@"^vmbr\d{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex BridgeNameRegex();

    [GeneratedRegex(@"^bond\d{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex BondNameRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9]{0,14}$", RegexOptions.CultureInvariant)]
    private static partial Regex RawNameRegex();

    /// <summary>Interfaces that carry one of the access addresses (IP from /cluster/status, corosync addresses, address reached by the application).</summary>
    public static IReadOnlyList<string> Management(IReadOnlyList<NodeInterfaceDto> interfaces, IReadOnlySet<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(addresses);
        // Addresses compared in their canonical form: an IPv6 written in capitals or uncompressed remains the same address.
        var known = addresses.Select(NetworkAddress.Canonical).ToHashSet(StringComparer.Ordinal);
        return [.. interfaces.Where(i => Ip(i.Cidr) is { } ip && known.Contains(ip) || Ip(i.Cidr6) is { } ip6 && known.Contains(ip6)).Select(i => i.Name)];
    }

    /// <summary>Management chain: management interfaces, then, step by step, their ports, bond NICs and VLAN interface.</summary>
    public static IReadOnlyList<string> Chain(IReadOnlyList<NodeInterfaceDto> interfaces, IReadOnlyList<string> management)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(management);
        var byName = interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        var chain = new List<string>();
        var queue = new Queue<string>(management);
        while (queue.TryDequeue(out var name))
        {
            if (chain.Contains(name, StringComparer.Ordinal))
                continue;
            chain.Add(name);
            if (!byName.TryGetValue(name, out var iface))
                continue;
            foreach (var next in iface.BridgePorts.Concat(iface.Slaves).Append(RawOf(iface)).OfType<string>())
                queue.Enqueue(next);
        }

        return chain;
    }

    /// <summary>Carrier interface of a VLAN: "vlan-raw-device", otherwise the name before the dot ("vmbr0.20" → "vmbr0").</summary>
    public static string? RawOf(NodeInterfaceDto iface)
    {
        ArgumentNullException.ThrowIfNull(iface);
        if (iface.VlanRawDevice is { Length: > 0 } raw)
            return raw;
        var dot = iface.Name.LastIndexOf('.');
        return dot > 0 ? iface.Name[..dot] : null;
    }

    /// <summary>Computed name of a VLAN: "interface.number".</summary>
    public static string? VlanName(string? raw, int? id) => raw is { Length: > 0 } && id is { } n ? $"{raw}.{n.ToString(CultureInfo.InvariantCulture)}" : null;

    /// <summary>Effective name of the request (VLAN: computed if empty).</summary>
    public static string NameOf(NodeIfaceEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Kind == NodeIfaceKind.Vlan && string.IsNullOrWhiteSpace(request.Name)
            ? VlanName(request.RawDevice?.Trim(), request.VlanId) ?? ""
            : (request.Name ?? "").Trim();
    }

    /// <summary>Proxmox type of the kind of interface.</summary>
    public static string ProxmoxType(NodeIfaceKind kind) => kind switch
    {
        NodeIfaceKind.Bridge => "bridge",
        NodeIfaceKind.Bond => "bond",
        _ => "vlan"
    };

    /// <summary>Kind of an existing interface, null for a NIC or an unhandled type (OVS…).</summary>
    public static NodeIfaceKind? KindOf(string type) => type switch
    {
        "bridge" => NodeIfaceKind.Bridge,
        "bond" => NodeIfaceKind.Bond,
        "vlan" => NodeIfaceKind.Vlan,
        _ => null
    };

    /// <summary>Interface that already takes this port (bridge, bond) or uses it for a VLAN, other than <paramref name="except" />; null if free.</summary>
    public static string? UserOf(IReadOnlyList<NodeInterfaceDto> interfaces, string port, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        // The edited interface already holds this NIC: the VLAN it carries does not take it away from it.
        if (except is not null && interfaces.FirstOrDefault(i => i.Name == except) is { } self
            && (self.BridgePorts.Contains(port, StringComparer.Ordinal) || self.Slaves.Contains(port, StringComparer.Ordinal)))
            return null;
        return interfaces.FirstOrDefault(i => i.Name != except && (i.BridgePorts.Contains(port, StringComparer.Ordinal) || i.Slaves.Contains(port, StringComparer.Ordinal)
                                                                  || (i.Type == "vlan" && RawOf(i) == port)))?.Name;
    }

    /// <summary>
    ///     Reasons to refuse a creation or an edit (empty: accepted). <paramref name="chain" />: management chain;
    ///     <paramref name="management" />: interfaces that carry the management address.
    /// </summary>
    public static IReadOnlyList<string> EditRefusals(NodeIfaceEditRequest request, IReadOnlyList<NodeInterfaceDto> interfaces, IReadOnlyList<string> management,
        IReadOnlyList<string> chain)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(management);
        ArgumentNullException.ThrowIfNull(chain);
        var reasons = new List<string>();
        var name = NameOf(request);
        var existing = interfaces.FirstOrDefault(i => i.Name == name);
        // Name.
        var nameOk = request.Kind switch
        {
            NodeIfaceKind.Bridge => BridgeNameRegex().IsMatch(name),
            NodeIfaceKind.Bond => BondNameRegex().IsMatch(name),
            _ => request.RawDevice is { } raw && RawNameRegex().IsMatch(raw.Split('.')[0]) && request.VlanId is >= 1 and <= 4094
                 && name == VlanName(raw.Trim(), request.VlanId)
        };
        if (!nameOk)
            reasons.Add(request.Kind switch
            {
                NodeIfaceKind.Bridge => Messages.NodeNet_NameBridge,
                NodeIfaceKind.Bond => Messages.NodeNet_NameBond,
                _ => Messages.NodeNet_NameVlan
            });
        if (request.Create && existing is not null)
            reasons.Add(F(Messages.NodeNet_Exists, name));
        if (!request.Create)
        {
            if (existing is null)
                reasons.Add(F(Messages.NodeNet_Unknown, name));
            else if (KindOf(existing.Type) != request.Kind)
                reasons.Add(F(Messages.NodeNet_NotThisKind, name));
        }

        // Management chain: edited only with the "console access" box; the management address is never emptied.
        var inChain = chain.Contains(name, StringComparer.Ordinal);
        if (!request.Create && inChain && !request.ConsoleAccess)
            reasons.Add(F(Messages.NodeNet_ConsoleRequired, name));
        if (!request.Create && management.Contains(name, StringComparer.Ordinal) && string.IsNullOrWhiteSpace(request.Cidr))
            reasons.Add(F(Messages.NodeNet_ManagementAddress, name));

        // Ports and NICs.
        var ports = request.Ports.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (request.Kind == NodeIfaceKind.Bond && ports.Count == 0)
            reasons.Add(Messages.NodeNet_BondNoSlave);
        foreach (var port in ports.Distinct(StringComparer.Ordinal))
        {
            var target = interfaces.FirstOrDefault(i => i.Name == port);
            if (target is null)
                reasons.Add(F(Messages.NodeNet_PortUnknown, port));
            else if (request.Kind == NodeIfaceKind.Bond ? target.Type != "eth" : target.Type is not ("eth" or "bond" or "vlan"))
                reasons.Add(F(Messages.NodeNet_PortType, port));
            else if (UserOf(interfaces, port, name) is { } user)
                reasons.Add(F(Messages.NodeNet_PortTaken, port, user));
            else if (port == name)
                reasons.Add(F(Messages.NodeNet_PortType, port));
            // A management NIC does not go into a new interface (it would leave management).
            else if (chain.Contains(port, StringComparer.Ordinal) && !inChain)
                reasons.Add(F(Messages.NodeNet_PortManagement, port));
        }

        // Bond: mode and hash.
        if (request.Kind == NodeIfaceKind.Bond)
        {
            if (request.BondMode is null || !BondModes.Contains(request.BondMode, StringComparer.Ordinal))
                reasons.Add(Messages.NodeNet_BondMode);
            if (request.HashPolicy is { Length: > 0 } hash && (!HashPolicies.Contains(hash, StringComparer.Ordinal) || request.BondMode is not ("802.3ad" or "balance-xor")))
                reasons.Add(Messages.NodeNet_HashPolicy);
        }

        // VLAN : interface porteuse existante.
        if (request.Kind == NodeIfaceKind.Vlan && request.RawDevice is { Length: > 0 } rawDevice
                                               && interfaces.All(i => i.Name != rawDevice.Trim()))
            reasons.Add(F(Messages.NodeNet_PortUnknown, rawDevice.Trim()));

        // Adresse, passerelle, MTU.
        var cidr = request.Cidr?.Trim();
        if (cidr is { Length: > 0 } && !CloudInitRules.IsCidr(cidr))
            reasons.Add(Messages.NodeNet_Cidr);
        // An address already carried by another interface of the node (management included): refused with the name of the one that holds it.
        else if (cidr is { Length: > 0 } && interfaces.FirstOrDefault(i => i.Name != name && i.Cidr is { Length: > 0 } held && SameAddress(held, cidr)) is { } holder)
            reasons.Add(F(Messages.NodeNet_AddressTaken, cidr.Split('/')[0], holder.Name));
        var gateway = request.Gateway?.Trim();
        if (gateway is { Length: > 0 })
        {
            if (!CloudInitRules.IsIpv4(gateway))
                reasons.Add(Messages.NodeNet_Gateway);
            else if (cidr is not { Length: > 0 } || !CloudInitRules.IsCidr(cidr) || !NetworkAddress.Contains(NetworkAddress.NetworkOf(cidr), gateway))
                reasons.Add(Messages.NodeNet_GatewayOutside);
            else if (interfaces.FirstOrDefault(i => i.Name != name && i.Gateway is { Length: > 0 }) is { } other)
                reasons.Add(F(Messages.NodeNet_GatewayTaken, other.Name));
        }

        if (request.Mtu is { } mtu && mtu is < MtuMin or > MtuMax)
            reasons.Add(F(Messages.NodeNet_Mtu, MtuMin, MtuMax));
        return reasons;
    }

    /// <summary>Both "address/prefix" values carry the same address (the prefix does not count).</summary>
    private static bool SameAddress(string left, string right) => string.Equals(left.Split('/')[0], right.Split('/')[0], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Reasons to refuse the removal of an interface (empty: accepted): a physical NIC, the management chain, a port or the interface of a
    ///     VLAN still in use, a bridge where VMs or containers are plugged in.
    /// </summary>
    public static IReadOnlyList<string> DeleteRefusals(string name, IReadOnlyList<NodeInterfaceDto> interfaces, IReadOnlyList<string> chain,
        IReadOnlyCollection<string> guestsOnBridge)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        ArgumentNullException.ThrowIfNull(chain);
        ArgumentNullException.ThrowIfNull(guestsOnBridge);
        var iface = interfaces.FirstOrDefault(i => i.Name == name);
        if (iface is null)
            return [F(Messages.NodeNet_Unknown, name)];
        if (KindOf(iface.Type) is null)
            return [F(Messages.NodeNet_DeleteType, name)];
        if (chain.Contains(name, StringComparer.Ordinal))
            return [F(Messages.NodeNet_DeleteManagement, name)];
        var reasons = new List<string>();
        if (UserOf(interfaces, name) is { } user)
            reasons.Add(F(Messages.NodeNet_DeleteUsed, name, user));
        if (interfaces.FirstOrDefault(i => i.Type == "vlan" && RawOf(i) == name) is { } vlan && vlan.Name != UserOf(interfaces, name))
            reasons.Add(F(Messages.NodeNet_DeleteUsed, name, vlan.Name));
        if (guestsOnBridge.Count > 0)
            reasons.Add(F(Messages.NodeNet_DeleteGuests, name, ObjectList.Block(guestsOnBridge.Take(5))));
        return reasons;
    }

    /// <summary>
    ///     Body of POST /nodes/{n}/network (creation) or PUT …/{iface} (edit): "type" always (Proxmox requires it), emptied fields passed
    ///     in "delete" on edit. The values are those of the already validated request; on edit, the fields of <paramref name="current" /> that the
    ///     screen does not show are sent back as read (Proxmox rebuilds the interface from the request: IPv6, VLAN list, preferred member).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(NodeIfaceEditRequest request, NodeInterfaceDto? current = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string?>> { new("type", ProxmoxType(request.Kind)) };
        if (request.Create)
            form.Add(new("iface", NameOf(request)));
        var deleted = new List<string>();
        var kept = request.Create ? null : current;

        void Keep(string key, string? value)
        {
            if (value is { Length: > 0 })
                form.Add(new(key, value));
        }

        void Put(string key, string? value)
        {
            if (value is { Length: > 0 })
                form.Add(new(key, value));
            else if (!request.Create)
                deleted.Add(key);
        }

        var ports = string.Join(' ', request.Ports.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal));
        switch (request.Kind)
        {
            case NodeIfaceKind.Bridge:
                Put("bridge_ports", ports);
                // Proxmox turns the option on as soon as it is present, whatever its value.
                Put("bridge_vlan_aware", request.VlanAware ? "1" : null);
                if (request.VlanAware)
                    Keep("bridge_vids", kept?.BridgeVids);
                else if (kept?.BridgeVids is { Length: > 0 })
                    deleted.Add("bridge_vids");
                break;
            case NodeIfaceKind.Bond:
                form.Add(new("slaves", ports));
                form.Add(new("bond_mode", request.BondMode));
                Put("bond_xmit_hash_policy", request.HashPolicy?.Trim());
                if (kept?.BondPrimary is { Length: > 0 } primary)
                {
                    if (request.BondMode == "active-backup" && request.Ports.Any(p => p.Trim() == primary))
                        Keep("bond-primary", primary);
                    else
                        deleted.Add("bond-primary");
                }

                break;
            default:
                form.Add(new("vlan-raw-device", request.RawDevice?.Trim()));
                form.Add(new("vlan-id", request.VlanId?.ToString(CultureInfo.InvariantCulture)));
                break;
        }

        Put("cidr", request.Cidr?.Trim());
        Put("gateway", request.Gateway?.Trim());
        Keep("cidr6", kept?.Cidr6);
        Keep("gateway6", kept?.Gateway6);
        Put("mtu", request.Mtu?.ToString(CultureInfo.InvariantCulture));
        Put("comments", request.Comment?.Trim());
        // Autostart set on creation; an edit keeps that of the interface.
        if (request.Create || kept?.Autostart == true)
            form.Add(new("autostart", "1"));
        if (deleted.Count > 0)
            form.Add(new("delete", string.Join(',', deleted)));
        return form;
    }

    /// <summary>
    ///     Reasons to refuse "Apply" (empty: accepted): nothing pending, maintenance key absent, script too old (automatic rollback
    ///     impossible), rollback already in progress here or on another node of the datacenter (one node at a time).
    /// </summary>
    public static IReadOnlyList<string> ApplyRefusals(string node, bool pending, bool keyReady, int? scriptVersion, NodeNetworkGuardDto? guard,
        string? otherNodeGuarded)
    {
        var reasons = new List<string>();
        if (!pending)
            reasons.Add(F(Messages.NodeNet_NothingPending, node));
        if (!keyReady)
            reasons.Add(F(Messages.NodeNet_NoKey, node));
        else if (scriptVersion is null || scriptVersion < NodeSshRules.NetGuardSince)
            reasons.Add(F(Messages.NodeNet_OldScript, node, NodeSshRules.NetGuardSince));
        if (guard is { Expired: false })
            reasons.Add(F(Messages.NodeNet_GuardRunning, node));
        if (otherNodeGuarded is not null)
            reasons.Add(F(Messages.NodeNet_OneNode, ObjectList.Block(otherNodeGuarded)));
        return reasons;
    }

    /// <summary>The delay of an automatic rollback has passed: the node restored the old configuration by itself.</summary>
    public static bool Expired(NodeNetworkGuardDto guard, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return now >= guard.RevertAt;
    }

    /// <summary>Seconds remaining before the automatic rollback (0 if it has passed).</summary>
    public static int Remaining(NodeNetworkGuardDto guard, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(guard);
        return Math.Max(0, (int)Math.Ceiling((guard.RevertAt - now).TotalSeconds));
    }

    /// <summary>Displayed countdown "mm:ss".</summary>
    public static string Countdown(int seconds) =>
        $"{(seconds / 60).ToString("00", CultureInfo.InvariantCulture)}:{(seconds % 60).ToString("00", CultureInfo.InvariantCulture)}";

    private static string? Ip(string? cidr) => cidr is { Length: > 0 } ? NetworkAddress.Canonical(NetworkAddress.Bare(cidr)) : null;
}
