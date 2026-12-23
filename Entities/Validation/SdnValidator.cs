using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>SDN page: zones, VNets, subnets and "New VNet", shared by the UI and the API (which always revalidates).</summary>
public static class SdnValidator
{
    public const int AliasMax = 64;
    public const int VlanMax = 4094;
    public const int VxlanMax = 16777215;

    /// <summary>Zone types created from wilco; the others (evpn…) are shown, not created.</summary>
    public static readonly IReadOnlyList<string> CreatableZoneTypes = ["simple", "vlan", "qinq", "vxlan"];

    public static string? Name(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.SdnName().IsMatch(value) ? Messages.Validation_Sdn_Name : null;

    public static string? Bridge(string? value) =>
        string.IsNullOrWhiteSpace(value) || !RegexPatterns.SdnBridge().IsMatch(value) ? Messages.Validation_Sdn_Bridge : null;

    /// <summary>Zone: name and type at creation; bridge of a VLAN zone, peers of a VXLAN zone, MTU.</summary>
    public static string? Zone(SdnZoneRequest request, bool create, string? existingType = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var type = create ? request.Type : existingType ?? request.Type;
        return (create ? Name(request.Name) ?? (CreatableZoneTypes.Contains(type) ? null : Messages.Validation_Sdn_ZoneType) : null)
               ?? (type is "vlan" or "qinq" ? Bridge(request.Bridge) : null)
               ?? (type == "vxlan" ? Peers(request.Peers) : null)
               ?? (type == "qinq" ? Tag(request.Tag, "vlan") ?? (request.VlanProtocol is null or "802.1q" or "802.1ad" ? null : Messages.Validation_Sdn_VlanProtocol) : null)
               ?? (request.Nodes is null || request.Nodes.All(n => n is not null && RegexPatterns.NodeName().IsMatch(n)) ? null : Messages.Validation_Sdn_Nodes)
               ?? (request.Mtu is null or (>= 576 and <= 65520) ? null : Messages.Validation_Sdn_Mtu);
    }

    /// <summary>VXLAN peers: at least one IP address, separated by commas or spaces.</summary>
    public static string? Peers(string? value)
    {
        var peers = NetworkAddress.Split(value);
        return peers.Count == 0 || peers.Any(p => NetworkAddress.Ip(p) is null) ? Messages.Validation_Sdn_Peers : null;
    }

    /// <summary>VNet: name at creation, zone, number (VLAN 1-4094, VXLAN 1-16777215, none in a simple zone), alias.</summary>
    public static string? Vnet(SdnVnetRequest request, bool create, string? zoneType)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (create ? Name(request.Name) : null)
               ?? (Name(request.Zone) is null ? null : Messages.Validation_Sdn_Zone)
               ?? Tag(request.Tag, zoneType)
               ?? Alias(request.Alias);
    }

    public static string? Tag(int? tag, string? zoneType) => zoneType switch
    {
        "vlan" or "qinq" => tag is >= 1 and <= VlanMax ? null : Messages.Validation_Sdn_VlanTag,
        "vxlan" or "evpn" => tag is >= 1 and <= VxlanMax ? null : Messages.Validation_Sdn_VxlanTag,
        "simple" => tag is null ? null : Messages.Validation_Sdn_NoTag,
        _ => tag is null or (>= 1 and <= VxlanMax) ? null : Messages.Validation_Sdn_VxlanTag
    };

    public static string? Alias(string? alias) =>
        string.IsNullOrEmpty(alias) || (alias.Length <= AliasMax && RegexPatterns.SdnAlias().IsMatch(alias)) ? null : Messages.Validation_Sdn_Alias;

    /// <summary>Subnet: network (network address), gateway and DHCP range in this network.</summary>
    public static string? Subnet(SdnSubnetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Network address (no host bit): compared as addresses, not as texts ("2001:DB8:10::/64" is the same as "2001:db8:10::/64").
        if (!NetworkAddress.TryParse(request.Cidr, out var address, out var network) || !request.Cidr.Contains('/', StringComparison.Ordinal)
                                                                                     || !address.Equals(network.BaseAddress))
            return Messages.Validation_Sdn_Cidr;
        if (!string.IsNullOrWhiteSpace(request.Gateway) && !Usable(request.Gateway, network))
            return Messages.Validation_Sdn_Gateway;
        var start = string.IsNullOrWhiteSpace(request.DhcpStart) ? null : request.DhcpStart;
        var end = string.IsNullOrWhiteSpace(request.DhcpEnd) ? null : request.DhcpEnd;
        if (start is null && end is null)
            return null;
        if (start is null || end is null || !Usable(start, network) || !Usable(end, network)
            || Compare(NetworkAddress.Ip(start)!, NetworkAddress.Ip(end)!) > 0)
            return Messages.Validation_Sdn_Dhcp;
        return null;
    }

    /// <summary>Address of the network and usable: in IPv4 (network of /30 or larger), neither the network address nor the broadcast can serve as gateway or DHCP bound.</summary>
    private static bool Usable(string ip, IPNetwork network)
    {
        if (!Inside(ip, network))
            return false;
        if (network.BaseAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || network.PrefixLength > 30)
            return true;
        var bytes = NetworkAddress.Ip(ip)!.GetAddressBytes();
        var hostMask = uint.MaxValue >> network.PrefixLength;
        var host = ((uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3]) & hostMask;
        return host != 0 && host != hostMask;
    }

    private static bool Inside(string ip, IPNetwork network) => NetworkAddress.Ip(ip) is { } address && network.Contains(address);

    private static int Compare(IPAddress a, IPAddress b)
    {
        var x = a.GetAddressBytes();
        var y = b.GetAddressBytes();
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            if (x[i] != y[i])
                return x[i].CompareTo(y[i]);
        }

        return x.Length.CompareTo(y.Length);
    }
}
