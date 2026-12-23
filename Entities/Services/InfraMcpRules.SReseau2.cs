using System.Globalization;
using System.Text;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: SDN": zone, VNet and subnet edited (what is omitted keeps its value, like the prefilled
///     window), name of the object and of its value in an arming request, pending changes and preview of "Apply".
/// </summary>
public static partial class InfraMcpRules
{
    private static string? KeepText(string? given, string? now) => given is null ? now : given.Trim() is { Length: > 0 } t ? t : null;

    /// <summary>Zone created (only what is given) or edited (its current values, an omitted value keeps its own, empty text removes it).</summary>
    public static SdnZoneRequest SdnZone(SdnZoneDto? current, string name, string? type, string? bridge, string? peers, int? mtu, int? tag,
        string? vlanProtocol, IReadOnlyList<string>? nodes, string? ipam, string? dns, string? reverseDns, string? dnsZone, bool? dhcp) => new()
    {
        Name = current?.Name ?? name.Trim(), Type = current?.Type ?? type?.Trim() ?? "vlan", Bridge = KeepText(bridge, current?.Bridge),
        Peers = KeepText(peers, current?.Peers), Mtu = mtu ?? current?.Mtu, Tag = tag ?? current?.Tag, VlanProtocol = KeepText(vlanProtocol, current?.VlanProtocol),
        Nodes = nodes is null ? current?.Nodes ?? [] : [.. nodes.Select(n => n.Trim()).Where(n => n.Length > 0)],
        Ipam = KeepText(ipam, current is null ? "pve" : current.Ipam), Dns = KeepText(dns, current?.Dns), ReverseDns = KeepText(reverseDns, current?.ReverseDns),
        DnsZone = KeepText(dnsZone, current?.DnsZone), Dhcp = dhcp ?? current?.Dhcp ?? false
    };

    /// <summary>VNet created or edited (an omitted value keeps its own; number 0: none).</summary>
    public static SdnVnetRequest SdnVnet(SdnVnetDto? current, string name, string? zone, int? tag, string? alias) => new()
    {
        Name = current?.Name ?? name.Trim(), Zone = zone?.Trim() ?? current?.Zone ?? "", Tag = tag is 0 ? null : tag ?? current?.Tag,
        Alias = KeepText(alias, current?.Alias)
    };

    /// <summary>Subnet created or edited (network unchanged when editing; an omitted value keeps its own, empty text removes it).</summary>
    public static SdnSubnetRequest SdnSubnet(SdnSubnetDto? current, string? cidr, string? gateway, bool? snat, string? dhcpStart, string? dhcpEnd)
    {
        var range = current is { DhcpRanges.Count: > 0 } ? current.DhcpRanges[0] : null;
        return new SdnSubnetRequest
        {
            Cidr = current?.Cidr ?? cidr?.Trim() ?? "", Gateway = KeepText(gateway, current?.Gateway), Snat = snat ?? current?.Snat ?? false,
            DhcpStart = KeepText(dhcpStart, range?.Start), DhcpEnd = KeepText(dhcpEnd, range?.End)
        };
    }

    /// <summary>Written zone, named in the request with each written value.</summary>
    public static string SdnZoneName(SdnZoneRequest zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return Named($"zone {zone.Name} type={zone.Type}", ("bridge", zone.Bridge), ("peers", zone.Peers), ("mtu", zone.Mtu), ("tag", zone.Tag),
            ("protocol", zone.VlanProtocol), ("nodes", zone.Nodes.Count > 0 ? string.Join('+', zone.Nodes) : null), ("ipam", zone.Ipam), ("dns", zone.Dns),
            ("reverse-dns", zone.ReverseDns), ("dns-zone", zone.DnsZone), ("dhcp", zone.Dhcp ? "dnsmasq" : null));
    }

    /// <summary>Written VNet, named in the request with its zone, its number and its alias.</summary>
    public static string SdnVnetName(SdnVnetRequest vnet)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        return Named($"vnet {vnet.Name}", ("zone", vnet.Zone), ("tag", vnet.Tag), ("alias", vnet.Alias));
    }

    /// <summary>Written subnet, named in the request: its VNet, its network and each written value.</summary>
    public static string SdnSubnetName(string vnet, SdnSubnetRequest subnet)
    {
        ArgumentNullException.ThrowIfNull(subnet);
        return Named($"subnet {vnet} {subnet.Cidr}", ("gw", subnet.Gateway), ("snat", subnet.Snat ? "1" : null),
            ("dhcp", subnet.DhcpStart is { Length: > 0 } s ? $"{s}-{subnet.DhcpEnd}" : null));
    }

    /// <summary>"New VNet" named in the request: the zone (created or not), the VNet, its number and its subnet.</summary>
    public static string SdnNewVnetName(SdnNewVnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var zone = request.NewZone is { } created ? $"new-zone={created.Name}/{created.Type}/{created.Bridge ?? created.Peers}" : $"zone={request.Zone}";
        return Named($"vnet {request.Vnet} {zone}", ("tag", request.Tag), ("alias", request.Alias), ("cidr", request.Cidr), ("gw", request.Gateway),
            ("dhcp", request.DhcpStart is { Length: > 0 } s ? $"{s}-{request.DhcpEnd}" : null));
    }

    /// <summary>Pending SDN changes, one per object: "zone z1: New" (zones, VNets then subnets, by name).</summary>
    public static IReadOnlyList<string> SdnPending(SdnPageDto page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return
        [
            .. page.Zones.Where(z => z.Change != SdnChange.None).OrderBy(z => z.Name, StringComparer.Ordinal).Select(z => $"zone {z.Name} : {z.Change}"),
            .. page.Vnets.Where(v => v.Change != SdnChange.None).OrderBy(v => v.Name, StringComparer.Ordinal).Select(v => $"vnet {v.Name} : {v.Change}"),
            .. page.Subnets.Where(s => s.Change != SdnChange.None).OrderBy(s => s.Vnet, StringComparer.Ordinal).ThenBy(s => s.Cidr, StringComparer.Ordinal)
                .Select(s => $"subnet {s.Vnet} {s.Cidr} : {s.Change}")
        ];
    }

    /// <summary>Identifier of the preview of the pending changes for this tool (apply_sdn) on this datacenter.</summary>
    public static string SdnPreviewId(string tool, string datacenterId, SdnPageDto page) => McpPreviewRules.Id(tool, datacenterId, SdnPending(page), null, false);

    /// <summary>Changes applied or reverted, named in the request: their list and the identifier of the preview.</summary>
    public static string SdnPendingName(SdnPageDto page, string previewId) =>
        ArmingName(string.Join(" · ", SdnPending(page).Prepend(previewId)));

    /// <summary>Preview of "Apply": the sentence (nothing is done, previewId to give back), then one pending change per line.</summary>
    public static string SdnPreview(SdnPageDto page, string previewId, bool stale, int limit)
    {
        var pending = SdnPending(page);
        // No pending change: nothing to apply, no previewId to give back.
        if (pending.Count == 0)
            return Messages.Mcp_SReseau_SdnNothing;
        var head = string.Format(C, stale ? Messages.Mcp_SReseau_SdnStale : Messages.Mcp_SReseau_SdnPreview, previewId);
        return head + Environment.NewLine + Lines(pending, p => p, limit);
    }

    private static string Named(string head, params (string Key, object? Value)[] values)
    {
        var text = new StringBuilder(head);
        foreach (var (key, value) in values)
            if (value is not null && (value is not string s || s.Length > 0))
                text.Append(' ').Append(key).Append('=').Append(Convert.ToString(value, CultureInfo.InvariantCulture));
        return ArmingName(text.ToString());
    }
}
