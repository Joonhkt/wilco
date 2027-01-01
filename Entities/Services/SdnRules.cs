using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Errors of the VNet step of "New VNet", one per field (null: fine).</summary>
public sealed record SdnVnetErrors(string? Tag, string? Name, string? Alias)
{
    public bool Any => Tag is not null || Name is not null || Alias is not null;
}

/// <summary>Errors of the Subnet step of "New VNet", one per field (null: fine).</summary>
public sealed record SdnSubnetErrors(string? Cidr, string? Gateway, string? Dhcp)
{
    public bool Any => Cidr is not null || Gateway is not null || Dhcp is not null;
}

/// <summary>Network suggested for a new VNet, its gateway (first address) and the VNets whose beginning it takes over.</summary>
public sealed record SdnSubnetProposal(string Cidr, string Gateway, IReadOnlyList<string> From);

/// <summary>
///     SDN page (pure core, tested): pending changes, nodes not up to date, bridges present everywhere, refusals to apply, "New VNet"
///     (zone, VNet, subnet: suggestions and errors of each step), deletion (name retyped, object still in use).
/// </summary>
public static partial class SdnRules
{
    /// <summary>Bridge suggested by default for a new VLAN zone (if it is on all the nodes).</summary>
    public const string DefaultBridge = "vmbr0";

    /// <summary>Privilege that makes zones and VNets visible: without it, Proxmox returns empty lists, without error.</summary>
    public const string AuditPrivilege = "SDN.Audit";

    /// <summary>Path where to read this privilege (GET /access/permissions?path=…).</summary>
    public const string AuditPath = "/sdn/zones";

    /// <summary>
    ///     The token does not have SDN.Audit (privileges read on <see cref="AuditPath" />): the page says so rather than "0 VNet". Unreadable
    ///     privileges (null): nothing is asserted.
    /// </summary>
    public static bool AuditMissing(IReadOnlySet<string>? privileges) => privileges is not null && !privileges.Contains(AuditPrivilege);

    /// <summary>Privilege that allows creating zones, VNets and subnets (read at the same path as <see cref="AuditPrivilege" />).</summary>
    public const string AllocatePrivilege = "SDN.Allocate";

    /// <summary>The token reads the SDN but does not have SDN.Allocate: nothing can be created there.
    /// Unreadable privileges (null): nothing is asserted.</summary>
    public static bool AllocateMissing(IReadOnlySet<string>? privileges) => privileges is not null && !privileges.Contains(AllocatePrivilege);

    /// <summary>Name of the VLAN zone created automatically ("vlans", then "vlans2"… if taken).</summary>
    public const string DefaultZone = "vlans";

    /// <summary>Zones that carry a bridge on each node (vlan, qinq).</summary>
    public static bool UsesBridge(string type) => type is "vlan" or "qinq";

    /// <summary>
    ///     IPAM and DNS options of a zone refused (null: allowed): IPAM and DNS servers among those declared (lists read; empty:
    ///     not checked), DNS zone required with a DNS server.
    /// </summary>
    public static string? ZoneOptionsError(SdnPageDto page, SdnZoneRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Ipam?.Trim() is { Length: > 0 } ipam && page.Ipams.Count > 0 && !page.Ipams.Contains(ipam))
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.Sdn_IpamUnknown, ipam);
        foreach (var dns in new[] { request.Dns, request.ReverseDns })
        {
            if (dns?.Trim() is { Length: > 0 } server && page.DnsServers.Count > 0 && !page.DnsServers.Contains(server))
                return string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.Sdn_DnsUnknown, server);
        }

        return !string.IsNullOrWhiteSpace(request.Dns) && string.IsNullOrWhiteSpace(request.DnsZone) ? Resources.Messages.Sdn_DnsZoneMissing : null;
    }

    /// <summary>
    ///     VNet that already carries this number on the same network as <paramref name="zone" />: VLAN zone, a VNet of a VLAN zone on the same bridge;
    ///     QinQ zone, a VNet of this zone only (inner number, under the zone's service VLAN: another QinQ or VLAN zone on the
    ///     same bridge does not take it). <paramref name="except" />: the VNet being changed. Null if the number is free.
    /// </summary>
    public static SdnVnetDto? TagOwner(SdnPageDto page, SdnZoneDto zone, int? tag, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(zone);
        if (tag is null || !UsesBridge(zone.Type))
            return null;
        return page.Vnets.FirstOrDefault(v => v.Name != except && v.Tag == tag && SameNetwork(page, zone, v));
    }

    /// <summary>Numbers already taken on the network of <paramref name="zone" /> (see <see cref="TagOwner" />), sorted.</summary>
    public static IReadOnlyList<int> TakenTags(SdnPageDto page, SdnZoneDto zone)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(zone);
        return UsesBridge(zone.Type) ? page.Vnets.Where(v => v.Tag is not null && SameNetwork(page, zone, v)).Select(v => v.Tag!.Value).Distinct().Order().ToList() : [];
    }

    /// <summary>VNet (not deleted) on the same network as the zone: same bridge for a VLAN zone, the zone itself for a QinQ one.</summary>
    private static bool SameNetwork(SdnPageDto page, SdnZoneDto zone, SdnVnetDto vnet) =>
        vnet.Change != SdnChange.Deleted && page.Zones.FirstOrDefault(z => z.Name == vnet.Zone) is { } other
                                         && (zone.Type == "qinq" ? other.Name == zone.Name : other.Type == "vlan" && other.Bridge == zone.Bridge);

    /// <summary>"Discard the changes" refused: nothing pending; null if there are zones, VNets or subnets to put back as in place.</summary>
    public static string? RollbackRefusal(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Error ?? (PendingCount(page) == 0 ? Messages.Sdn_NothingToRollback : null);
    }

    /// <summary>Changes not yet applied (zones, VNets, subnets).</summary>
    public static int PendingCount(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Zones.Count(z => z.Change != SdnChange.None) + page.Vnets.Count(v => v.Change != SdnChange.None)
                                                                 + page.Subnets.Count(s => s.Change != SdnChange.None);
    }

    /// <summary>
    ///     Forgotten SDN changes (Health): at least one pending for at least <paramref name="delay" /> (<paramref name="since" />:
    ///     first time seen pending, null if they are not).
    /// </summary>
    public static bool PendingTooLong(int pending, DateTimeOffset? since, DateTimeOffset now, TimeSpan delay) =>
        pending > 0 && since is { } first && now - first >= delay;

    /// <summary>Nodes whose applied configuration is behind (zone "pending") or in error.</summary>
    public static IReadOnlyList<string> NodesBehind(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Nodes.Where(n => n.PendingZones.Count > 0 || n.ErrorZones.Count > 0).Select(n => n.Name).ToList();
    }

    /// <summary>Bridges present on all the nodes read (online, readable), sorted.</summary>
    public static IReadOnlyList<string> CommonBridges(IReadOnlyList<SdnNodeDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var read = nodes.Where(n => n is { Online: true, Error: null }).ToList();
        if (read.Count == 0)
            return [];
        return read.Skip(1).Aggregate((IEnumerable<string>)read[0].Bridges, (common, n) => common.Intersect(n.Bridges, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Bridge missing from a node: "vmbr2 missing from pve-2", one per bridge, nodes sorted.</summary>
    public static IReadOnlyList<string> MissingBridges(IEnumerable<string> bridges, IReadOnlyList<SdnNodeDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return bridges.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(b => (Bridge: b, Nodes: nodes.Where(n => n is { Online: true, Error: null } && !n.Bridges.Contains(b, StringComparer.Ordinal))
                .Select(n => n.Name).Order(StringComparer.Ordinal).ToList()))
            .Where(m => m.Nodes.Count > 0)
            .Select(m => F(Messages.Sdn_BridgeMissing, m.Bridge, ObjectList.Block(m.Nodes)))
            .ToList();
    }

    /// <summary>Nodes where nothing can be checked or applied: offline, or unreadable.</summary>
    public static IReadOnlyList<string> UnreachableNodes(IReadOnlyList<SdnNodeDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return nodes.Where(n => !n.Online).Select(n => F(Messages.Sdn_NodeOffline, n.Name))
            .Concat(nodes.Where(n => n is { Online: true, Error: not null }).Select(n => F(Messages.Sdn_NodeUnreadable, n.Name, n.Error)))
            .ToList();
    }

    /// <summary>
    ///     Applying the SDN reloads the network of every node, their own pending changes included and without the automatic rollback: nodes
    ///     with pending changes or with a change waiting for "Keep", then the alignment or maintenance running.
    /// </summary>
    public static IReadOnlyList<string> NodeNetworkRefusals(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var reasons = new List<string>();
        if (page.Nodes.Where(n => n.NetworkPending).Select(n => n.Name).ToList() is { Count: > 0 } pending)
            reasons.Add(F(Messages.Sdn_NodeNetworkPending, ObjectList.Block(pending)));
        if (page.Nodes.Where(n => n.NetworkGuarded).Select(n => n.Name).ToList() is { Count: > 0 } guarded)
            reasons.Add(F(Messages.Sdn_NodeNetworkGuarded, ObjectList.Block(guarded)));
        if (page.NetworkJobTitle is { } job)
            reasons.Add(F(Messages.Sdn_NetworkJobRunning, job));
        return reasons;
    }

    /// <summary>
    ///     Reasons to refuse "Apply": unreadable SDN, SDN job running, offline or unreadable node, network of a node being changed, bridge of a
    ///     VLAN zone missing from a node, or nothing to apply.
    /// </summary>
    public static IReadOnlyList<string> ApplyRefusals(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Error is { } error)
            return [error];
        var reasons = new List<string>();
        if (page.RunningJobTitle is { } running)
            reasons.Add(F(Messages.Sdn_Busy, running));
        reasons.AddRange(UnreachableNodes(page.Nodes));
        reasons.AddRange(NodeNetworkRefusals(page));
        reasons.AddRange(MissingBridges(ZoneBridges(page), page.Nodes));
        // Subnet saved before this check existed, or straight in Proxmox.
        reasons.AddRange(page.Subnets.Where(s => s.Change is SdnChange.New or SdnChange.Changed)
            .Select(s => NodeNetworkTaken(page, page.Zones.FirstOrDefault(z => z.Name == page.Vnets.FirstOrDefault(v => v.Name == s.Vnet)?.Zone), s.Cidr) is { } taken
                ? $"{s.Vnet} {s.Cidr} : {taken}"
                : null).OfType<string>());
        if (PendingCount(page) == 0 && NodesBehind(page).Count == 0)
            reasons.Add(Messages.Sdn_NothingToApply);
        return reasons;
    }

    /// <summary>
    ///     VNet name suggested for a VLAN: "vlan20", or the datacenter's pattern if it already names its VNets "letters + number" ("vnet20",
    ///     "vnet140" → "vnet150": the most used prefix, rather than "vlan150" next to vnet140…vnet142). An SDN
    ///     name fits in 8 characters: a prefix that is too long leaves "vlanN".
    /// </summary>
    public static string VnetName(int tag, IEnumerable<string>? existing = null)
    {
        var prefix = existing?.Select(n => VnetPattern().Match(n)).Where(m => m.Success).GroupBy(m => m.Groups["p"].Value, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();
        var name = string.Create(CultureInfo.InvariantCulture, $"{prefix ?? "vlan"}{tag}");
        return name.Length <= 8 ? name : string.Create(CultureInfo.InvariantCulture, $"vlan{tag}");
    }

    [GeneratedRegex(@"^(?<p>[A-Za-z]+)\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex VnetPattern();

    /// <summary>Name suggested by "New VNet": the one from the datacenter's pattern if it is free, otherwise "vlanN".</summary>
    public static string ProposedVnet(SdnPageDto page, int tag)
    {
        ArgumentNullException.ThrowIfNull(page);
        var name = VnetName(tag, page.Vnets.Select(v => v.Name));
        return page.Vnets.Any(v => v.Name == name) ? VnetName(tag) : name;
    }

    /// <summary>
    ///     Example subnet for a VNet, based on those of the datacenter: the same beginning and the VLAN as third number (172.22.20.0/24 and VLAN 40 →
    ///     172.22.40.0/24, gateway 172.22.40.1); null without a /24 subnet or a VLAN from 1 to 254.
    /// </summary>
    public static (string Cidr, string Gateway)? SubnetExample(SdnPageDto page, string? vnet)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Vnets.FirstOrDefault(v => v.Name == vnet)?.Tag is { } tag && ProposedSubnet(page, tag) is { } proposal ? (proposal.Cidr, proposal.Gateway) : null;
    }

    /// <summary>
    ///     Network suggested for number <paramref name="number" /> (VLAN, or the one in the name of a simple zone VNet): the most common beginning of the
    ///     datacenter's /24 subnets and the number as third number (the next free /24 if it overlaps an existing subnet), gateway
    ///     at .1; null without a /24 subnet, without a number from 1 to 254 or without a free /24.
    /// </summary>
    public static SdnSubnetProposal? ProposedSubnet(SdnPageDto page, int? number)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (number is not ({ } n and >= 1 and <= 254))
            return null;
        var starts = page.Subnets.Where(s => s.Change != SdnChange.Deleted)
            .Select(s => (s.Vnet, Parts: s.Cidr.Split('/')))
            .Where(p => p.Parts.Length == 2 && p.Parts[1] == "24" && p.Parts[0].Split('.').Length == 4)
            .Select(p => (p.Vnet, Start: string.Join('.', p.Parts[0].Split('.').Take(2))))
            .GroupBy(p => p.Start, StringComparer.Ordinal).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (starts is null)
            return null;
        // The number first, then the next free /24 (n + 1 to 254, then 1 to n - 1) when it overlaps a subnet of the datacenter; null if all are taken.
        var free = Enumerable.Range(n, 255 - n).Concat(Enumerable.Range(1, n - 1))
            .Select(i => i.ToString(CultureInfo.InvariantCulture))
            .FirstOrDefault(third => Overlapping(page, $"{starts.Key}.{third}.0/24").Count == 0);
        if (free is null)
            return null;
        return new SdnSubnetProposal($"{starts.Key}.{free}.0/24", $"{starts.Key}.{free}.1",
            starts.Select(p => p.Vnet).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>First address of an IPv4 network ("10.0.140.0/24" → "10.0.140.1"): the suggested gateway; null if unreadable.</summary>
    public static string? FirstHost(string? cidr)
    {
        if (!NetworkAddress.TryParse(cidr, out _, out var network) || network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                                                                  || network.PrefixLength > 30)
            return null;
        var bytes = network.BaseAddress.GetAddressBytes();
        bytes[3]++;
        return new System.Net.IPAddress(bytes).ToString();
    }

    /// <summary>DHCP range suggested in a /24 or larger: from .100 to .199 of the first /24 ("10.0.150.100", "10.0.150.199"); null otherwise.</summary>
    public static (string Start, string End)? DhcpExample(string? cidr)
    {
        if (!NetworkAddress.TryParse(cidr, out _, out var network) || network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                                                                  || network.PrefixLength > 24)
            return null;
        var b = network.BaseAddress.GetAddressBytes();
        return ($"{b[0]}.{b[1]}.{b[2]}.100", $"{b[0]}.{b[1]}.{b[2]}.199");
    }

    /// <summary>
    ///     Suggested number: the ten following the highest number taken on the zone's network (20 and 30 → 40), 10 if there is none; a
    ///     free number from 1 to 4094 if the ten goes beyond. Simple zone: the one used for the name (highest number of all the VNets).
    /// </summary>
    public static int ProposedTag(SdnPageDto page, SdnZoneDto? zone)
    {
        ArgumentNullException.ThrowIfNull(page);
        var taken = zone is not null && UsesBridge(zone.Type)
            ? TakenTags(page, zone)
            : page.Vnets.Where(v => v.Change != SdnChange.Deleted && v.Tag is not null && (zone is null || zone.Type == "simple" || v.Zone == zone.Name))
                .Select(v => v.Tag!.Value).ToList();
        var next = taken.Count == 0 ? 10 : (taken.Max() / 10 + 1) * 10;
        return next <= SdnValidator.VlanMax ? next : Enumerable.Range(1, SdnValidator.VlanMax).First(t => !taken.Contains(t));
    }

    /// <summary>Bridges read on at least one node (online, readable), sorted.</summary>
    public static IReadOnlyList<string> AllBridges(IReadOnlyList<SdnNodeDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return nodes.Where(n => n is { Online: true, Error: null }).SelectMany(n => n.Bridges).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Bridge suggested for a new zone: the first common bridge that no VLAN zone uses yet, otherwise vmbr0, otherwise the first common one.</summary>
    public static string? ProposedBridge(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var common = CommonBridges(page.Nodes);
        return common.FirstOrDefault(b => !page.Zones.Any(z => z.Change != SdnChange.Deleted && UsesBridge(z.Type) && z.Bridge == b))
               ?? (common.Contains(DefaultBridge, StringComparer.Ordinal) ? DefaultBridge : common.Count > 0 ? common[0] : null);
    }

    /// <summary>Reason not to offer an existing zone: deleted (to be applied), or its bridge missing from a node; null: usable.</summary>
    public static string? ZoneUnusable(SdnPageDto page, SdnZoneDto zone)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(zone);
        if (zone.Change == SdnChange.Deleted)
            return F(Messages.Sdn_ZoneUnknown, zone.Name);
        return UsesBridge(zone.Type) && zone.Bridge is { } bridge ? MissingBridges([bridge], page.Nodes) is { Count: > 0 } missing ? missing[0] : null : null;
    }

    /// <summary>Zone of the new VNet: the one to create (<see cref="SdnNewVnetRequest.NewZone" />), otherwise the chosen existing zone; null if unknown.</summary>
    public static SdnZoneDto? TargetZone(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExistingVnet)
            return page.Vnets.FirstOrDefault(v => v.Name == request.Vnet.Trim() && v.Change != SdnChange.Deleted) is { } vnet
                ? page.Zones.FirstOrDefault(z => z.Name == vnet.Zone && z.Change != SdnChange.Deleted)
                : null;
        return request.NewZone is { } created
            ? new SdnZoneDto
            {
                Name = created.Name.Trim(), Type = created.Type, Bridge = UsesBridge(created.Type) ? created.Bridge?.Trim() : null,
                Peers = created.Type == "vxlan" ? created.Peers : null, Dhcp = created.Dhcp, Change = SdnChange.New
            }
            : page.Zones.FirstOrDefault(z => z.Name == request.Zone?.Trim() && z.Change != SdnChange.Deleted);
    }

    /// <summary>
    ///     Zone step: unknown existing zone or one whose bridge is missing on a node; new zone with an invalid or taken name, or on a bridge that
    ///     is not on all the nodes (no bridge is created). Null: the step is fine.
    /// </summary>
    public static string? ZoneError(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExistingVnet && TargetZone(page, request) is null)
            return F(Messages.Sdn_NotFound, request.Vnet);
        if (request.ExistingVnet || request.NewZone is not { } created)
            return TargetZone(page, request) is { } zone ? ZoneUnusable(page, zone) : F(Messages.Sdn_ZoneUnknown, request.Zone);
        var name = created.Name.Trim();
        if (SdnValidator.Zone(created with { Name = name }, create: true) is { } invalid)
            return UsesBridge(created.Type) && string.IsNullOrWhiteSpace(created.Bridge) && SdnValidator.Name(name) is null ? Messages.Sdn_NoCommonBridge : invalid;
        if (page.Zones.Any(z => z.Name == name))
            return F(Messages.Sdn_Exists, name);
        return UsesBridge(created.Type) && !CommonBridges(page.Nodes).Contains(created.Bridge!.Trim(), StringComparer.Ordinal)
            ? MissingBridges([created.Bridge.Trim()], page.Nodes) is { Count: > 0 } missing ? missing[0] : Messages.Sdn_NoCommonBridge
            : null;
    }

    /// <summary>VNet step: number (bounds of the zone type, already taken on this network), name (format, already taken), alias; existing VNet: that it exists.</summary>
    public static SdnVnetErrors VnetErrors(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        var zone = TargetZone(page, request);
        if (request.ExistingVnet)
            return new SdnVnetErrors(null, zone is null ? F(Messages.Sdn_NotFound, request.Vnet) : null, null);
        var tag = SdnValidator.Tag(request.Tag, zone?.Type)
                  ?? (zone is not null && TagOwner(page, zone, request.Tag) is { } taken ? F(Messages.Sdn_TagTaken, request.Tag, taken.Name, taken.Zone) : null);
        var vnet = request.Vnet.Trim();
        var name = SdnValidator.Name(vnet) ?? (page.Vnets.Any(v => v.Name == vnet) ? F(Messages.Sdn_VnetExists, vnet) : null);
        return new SdnVnetErrors(tag, name, SdnValidator.Alias(request.Alias));
    }

    /// <summary>Subnets (not deleted) of the datacenter that <paramref name="cidr" /> overlaps: "10.0.120.0/24 (vnet20)".</summary>
    public static IReadOnlyList<string> Overlapping(SdnPageDto page, string? cidr, string? exceptVnet = null, string? exceptId = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.Subnets.Where(s => s.Change != SdnChange.Deleted && !(exceptId is not null && s.Vnet == exceptVnet && s.Id == exceptId)
                                       && NetworkAddress.Overlaps(s.Cidr, cidr))
            .Select(s => $"{s.Cidr} ({s.Vnet})").ToList();
    }

    /// <summary>
    ///     Subnet of a simple or EVPN zone over a network the nodes are on: the nodes carry the gateway of these zones themselves, their own route
    ///     (cluster, storage, access) would go into the VNet. In a VLAN or VXLAN zone the nodes take no address: nothing to object to. Null: fine.
    /// </summary>
    public static string? NodeNetworkTaken(SdnPageDto page, SdnZoneDto? zone, string? cidr)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (zone?.Type is not ("simple" or "evpn"))
            return null;
        var vnets = page.Vnets.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var taken = page.Nodes.Where(n => zone.Nodes.Count == 0 || zone.Nodes.Contains(n.Name, StringComparer.Ordinal))
            .SelectMany(n => n.Networks.Where(i => !vnets.Contains(i.Iface) && NetworkAddress.Overlaps(i.Cidr, cidr)).Select(i => $"{i.Cidr} ({n.Name} {i.Iface})")).ToList();
        return taken.Count > 0 ? F(Messages.Sdn_NodeNetworkTaken, Words.List(taken)) : null;
    }

    /// <summary>
    ///     Changes waiting for "Apply" that "New VNet" would take along without showing them; its own objects and the zone or VNet it was
    ///     asked to use, when they are new, are not counted. Empty: none.
    /// </summary>
    public static IReadOnlyList<string> OthersPending(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        var (vnet, zone, cidr) = (request.Vnet.Trim(), TargetZone(page, request)?.Name, NetworkAddress.CanonicalNetwork(request.Cidr));
        return
        [
            .. page.Zones.Where(z => z.Change != SdnChange.None && !(z.Change == SdnChange.New && z.Name == zone)).Select(z => z.Name),
            .. page.Vnets.Where(v => v.Change != SdnChange.None && !(v.Change == SdnChange.New && v.Name == vnet)).Select(v => v.Name),
            .. page.Subnets.Where(s => s.Change != SdnChange.None
                                       && !(s.Change == SdnChange.New && s.Vnet == vnet && NetworkAddress.CanonicalNetwork(s.Cidr) == cidr))
                .Select(s => $"{s.Cidr} ({s.Vnet})")
        ];
    }

    /// <summary>"New VNet" refused while other changes wait, naming them; null: none.</summary>
    public static string? OthersPendingRefusal(SdnPageDto page, SdnNewVnetRequest request) =>
        OthersPending(page, request) is { Count: > 0 } others ? F(Messages.Sdn_OthersPending, ObjectList.Block(others)) : null;

    /// <summary>DHCP served by Proxmox: simple zone only (not in a VLAN or VXLAN zone).</summary>
    public static bool DhcpPossible(SdnZoneDto? zone) => zone?.Type == "simple";

    /// <summary>
    ///     Request actually sent: no number in a simple zone, no DHCP range when the zone does not serve it (zone that is not
    ///     simple, or existing simple one without DHCP): the box ticked before a zone change leaves nothing behind.
    /// </summary>
    public static SdnNewVnetRequest Effective(SdnPageDto page, SdnNewVnetRequest typed)
    {
        var zone = TargetZone(page, typed);
        var request = zone?.Type == "simple" ? typed with { Tag = null } : typed;
        var serves = DhcpPossible(zone) && !((typed.NewZone is null || typed.ExistingVnet) && zone is { Dhcp: false });
        return serves ? request : request with { DhcpStart = null, DhcpEnd = null };
    }

    /// <summary>
    ///     Subnet step: network (format, overlaps a subnet of the datacenter), gateway in the network, DHCP range (simple zone
    ///     only, in the network, in order; an existing simple zone without DHCP refuses it).
    /// </summary>
    public static SdnSubnetErrors SubnetErrors(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        var cidr = request.Cidr.Trim();
        if (SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr }) is { } badCidr)
            return new SdnSubnetErrors(badCidr, null, null);
        var cidrError = Overlapping(page, cidr) is { Count: > 0 } overlaps ? F(Messages.Sdn_Overlaps, Words.List(overlaps))
            : NodeNetworkTaken(page, TargetZone(page, request), cidr);
        var gateway = SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr, Gateway = request.Gateway?.Trim() });
        string? dhcp = null;
        if (!string.IsNullOrWhiteSpace(request.DhcpStart) || !string.IsNullOrWhiteSpace(request.DhcpEnd))
        {
            var zone = TargetZone(page, request);
            dhcp = !DhcpPossible(zone) ? Messages.Sdn_DhcpSimpleOnly
                : (request.NewZone is null || request.ExistingVnet) && zone is { Dhcp: false } ? F(Messages.Sdn_DhcpZoneOff, zone.Name)
                : SdnValidator.Subnet(new SdnSubnetRequest { Cidr = cidr, DhcpStart = request.DhcpStart?.Trim(), DhcpEnd = request.DhcpEnd?.Trim() });
        }

        return new SdnSubnetErrors(cidrError, gateway, dhcp);
    }

    /// <summary>
    ///     Reason to refuse a subnet created or changed in an existing VNet: network that overlaps another one (excluding the
    ///     changed subnet), DHCP outside a simple zone or in a simple zone without DHCP. Null: possible.
    /// </summary>
    public static string? SubnetRefusal(SdnPageDto page, string vnet, string? subnetId, SdnSubnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        if (Overlapping(page, request.Cidr.Trim(), vnet, subnetId) is { Count: > 0 } overlaps)
            return F(Messages.Sdn_Overlaps, Words.List(overlaps));
        if (NodeNetworkTaken(page, page.Zones.FirstOrDefault(z => z.Name == page.Vnets.FirstOrDefault(v => v.Name == vnet)?.Zone), request.Cidr.Trim()) is { } taken)
            return taken;
        if (string.IsNullOrWhiteSpace(request.DhcpStart) && string.IsNullOrWhiteSpace(request.DhcpEnd))
            return null;
        var zone = TargetZone(page, new SdnNewVnetRequest { ExistingVnet = true, Vnet = vnet });
        return !DhcpPossible(zone) ? Messages.Sdn_DhcpSimpleOnly : zone is { Dhcp: false } ? F(Messages.Sdn_DhcpZoneOff, zone.Name) : null;
    }

    /// <summary>
    ///     Reason to refuse changing the bridge of a VLAN zone: one of its VNets would keep a number already taken on the new bridge.
    ///     <paramref name="zone" />: the zone with its new bridge. Null: possible.
    /// </summary>
    public static string? ZoneBridgeConflict(SdnPageDto page, SdnZoneDto zone)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(zone);
        if (zone.Type != "vlan")
            return null;
        var moved = page with { Zones = [.. page.Zones.Select(z => z.Name == zone.Name ? zone : z)] };
        foreach (var vnet in moved.Vnets.Where(v => v.Zone == zone.Name && v.Change != SdnChange.Deleted))
            if (TagOwner(moved, zone, vnet.Tag, vnet.Name) is { } taken)
                return F(Messages.Sdn_TagTaken, vnet.Tag, taken.Name, taken.Zone);
        return null;
    }

    /// <summary>Bridges of all the zones with a bridge (excluding deleted ones): what "Apply" pushes to the nodes.</summary>
    private static IEnumerable<string> ZoneBridges(SdnPageDto page) =>
        page.Zones.Where(z => z.Change != SdnChange.Deleted && UsesBridge(z.Type) && z.Bridge is not null).Select(z => z.Bridge!);

    /// <summary>
    ///     Reasons to refuse "Create and apply to all nodes" (checked again by the API and at job start): each error of the three
    ///     steps, offline or unreadable node, network of a node being changed, other changes waiting, SDN job running.
    /// </summary>
    public static IReadOnlyList<string> NewVnetRefusals(SdnPageDto page, SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(request);
        var vnet = VnetErrors(page, request);
        var subnet = SubnetErrors(page, request);
        var reasons = new[] { ZoneError(page, request), vnet.Tag, vnet.Name, vnet.Alias, subnet.Cidr, subnet.Gateway, subnet.Dhcp }
            .OfType<string>().Concat(UnreachableNodes(page.Nodes)).Concat(NodeNetworkRefusals(page))
            .Concat(MissingBridges(ZoneBridges(page), page.Nodes))
            .Distinct(StringComparer.Ordinal).ToList();
        if (OthersPendingRefusal(page, request) is { } others)
            reasons.Add(others);
        if (page.AuditMissing)
            reasons.Insert(0, Messages.Sdn_AuditMissing);
        if (page.RunningJobTitle is { } running)
            reasons.Add(F(Messages.Sdn_Busy, running));
        return reasons;
    }

    /// <summary>Name suggested for a new zone from its type ("vlans", "simple", "vxlan"): the first free one ("vlans2"…).</summary>
    public static string FreeZoneName(IEnumerable<string> taken, string type = "vlan")
    {
        var names = taken.ToHashSet(StringComparer.Ordinal);
        var stem = type switch { "simple" => "simple", "vxlan" => "vxlan", _ => DefaultZone };
        if (!names.Contains(stem))
            return stem;
        var i = 2;
        while (names.Contains(string.Create(CultureInfo.InvariantCulture, $"{stem}{i}")))
            i++;
        return string.Create(CultureInfo.InvariantCulture, $"{stem}{i}");
    }

    /// <summary>Reason to refuse a deletion: zone that holds VNets, VNet that holds subnets; null: possible.</summary>
    public static string? DeleteRefusal(SdnPageDto page, SdnKind kind, string name)
    {
        ArgumentNullException.ThrowIfNull(page);
        switch (kind)
        {
            case SdnKind.Zone:
                var vnets = page.Vnets.Where(v => v.Zone == name && v.Change != SdnChange.Deleted).Select(v => v.Name).ToList();
                return vnets.Count > 0 ? F(Messages.Sdn_ZoneInUse, name, ObjectList.Block(vnets)) : null;
            case SdnKind.Vnet:
                var subnets = page.Subnets.Where(s => s.Vnet == name && s.Change != SdnChange.Deleted).Select(s => s.Cidr).ToList();
                return subnets.Count > 0 ? F(Messages.Sdn_VnetInUse, name, ObjectList.Block(subnets)) : null;
            default:
                return null;
        }
    }

    /// <summary>VNet with cards of VMs or containers plugged into it ("103 web"): its bridge would disappear from all the nodes. Null: none.</summary>
    public static string? VnetGuestsRefusal(string vnet, IReadOnlyList<string> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count > 0 ? F(Messages.Sdn_VnetHasGuests, vnet, ObjectList.Block(guests)) : null;
    }

    /// <summary>
    ///     Fingerprint of the changes "Apply" shows (objects and values): the page sends it back, a change saved in the meantime by someone
    ///     else never leaves with it.
    /// </summary>
    public static string PendingFingerprint(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return TextRules.Sha256Hex(string.Join('\n', page.Zones.Where(z => z.Change != SdnChange.None).Select(z => JsonSerializer.Serialize(z))
            .Concat(page.Vnets.Where(v => v.Change != SdnChange.None).Select(v => JsonSerializer.Serialize(v)))
            .Concat(page.Subnets.Where(s => s.Change != SdnChange.None)
                .Select(s => JsonSerializer.Serialize(s with { FreeIps = null, TotalIps = null, FreeLow = false })))
            .Order(StringComparer.Ordinal)));
    }

    /// <summary>Name retyped to delete (common rule <see cref="ConfirmNameRules" />).</summary>
    public static bool IsConfirmed(string? typed, string name) => ConfirmNameRules.Matches(typed, name);

    /// <summary>State of a zone on a node (GET /nodes/{n}/sdn/zones): "available" (or "ok") = applied.</summary>
    public static bool IsApplied(string? status) => status is "available" or "ok";
}
