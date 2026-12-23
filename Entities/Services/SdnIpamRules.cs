using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Addresses of a VNet (IPAM), tested pure core: first free address of an IPv4 subnet (neither network, nor broadcast, nor
///     gateway, nor taken), check of a reservation and of a release (only a manually reserved address).
/// </summary>
public static class SdnIpamRules
{
    /// <summary>The IPv4 subnets walked through do not go beyond this number of addresses (a /16 at most).</summary>
    private const int MaxScan = 65536;

    /// <summary>First free address of the first IPv4 subnet that has one; null otherwise.</summary>
    public static string? FirstFree(IEnumerable<SdnSubnetDto> subnets, IEnumerable<SdnIpDto> taken)
    {
        ArgumentNullException.ThrowIfNull(subnets);
        ArgumentNullException.ThrowIfNull(taken);
        var used = taken.Select(t => NetworkAddress.Bare(t.Ip)).ToHashSet(StringComparer.Ordinal);
        foreach (var subnet in subnets)
        {
            if (subnet.Gateway is { } gateway)
                used.Add(NetworkAddress.Bare(gateway));
            foreach (var host in Hosts(subnet.Cidr))
            {
                if (!used.Contains(host))
                    return host;
            }
        }

        return null;
    }

    /// <summary>Usable addresses of an IPv4 network (without network or broadcast), in order; nothing for IPv6 or an unreadable network.</summary>
    private static IEnumerable<string> Hosts(string? cidr)
    {
        if (!NetworkAddress.TryParse(cidr, out _, out var network) || network.BaseAddress.AddressFamily != AddressFamily.InterNetwork || network.PrefixLength > 30)
            yield break;
        var start = (uint)ToNumber(network.BaseAddress);
        var size = Math.Min(1L << (32 - network.PrefixLength), MaxScan);
        for (var i = 1L; i < size - 1; i++)
            yield return FromNumber(start + (uint)i).ToString();
    }

    /// <summary>The address is a usable address (neither network nor broadcast) of an IPv4 subnet; computed, without walking through the subnet.</summary>
    private static bool IsHost(string? cidr, string ip)
    {
        if (!NetworkAddress.TryParse(cidr, out _, out var network) || network.BaseAddress.AddressFamily != AddressFamily.InterNetwork || network.PrefixLength > 30
            || NetworkAddress.Ip(ip) is not { AddressFamily: AddressFamily.InterNetwork } address || !network.Contains(address))
            return false;
        var size = 1L << (32 - network.PrefixLength);
        var offset = ToNumber(address) - (long)ToNumber(network.BaseAddress);
        return offset > 0 && offset < size - 1;
    }

    /// <summary>
    ///     Reservation refused (null: allowed): IPv4 address in a subnet of the VNet, neither the network nor the broadcast, nor already in the IPAM;
    ///     readable MAC if given.
    /// </summary>
    public static string? ReserveError(SdnIpRequest request, IEnumerable<SdnSubnetDto> subnets, IEnumerable<SdnIpDto> taken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ip = request.Ip.Trim();
        var known = subnets.ToList();
        if (NetworkAddress.Ip(ip) is not { AddressFamily: AddressFamily.InterNetwork } || !known.Any(s => IsHost(s.Cidr, ip)))
            return Messages.Validation_SdnIp;
        if (!string.IsNullOrWhiteSpace(request.Mac) && !IsMac(request.Mac.Trim()))
            return Messages.Validation_SdnMac;
        if (known.Any(s => s.Gateway is { Length: > 0 } gateway && NetworkAddress.Bare(gateway) == ip))
            return F(Messages.Sdn_IpGateway, ip);
        return taken.Any(t => NetworkAddress.Bare(t.Ip) == ip) ? F(Messages.Sdn_IpTaken, ip) : null;
    }

    /// <summary>Release refused (null: allowed): the address must be in the IPAM and manually reserved.</summary>
    public static string? ReleaseError(string ip, IEnumerable<SdnIpDto> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var entry = taken.FirstOrDefault(t => NetworkAddress.Bare(t.Ip) == ip.Trim());
        return entry is null ? F(Messages.Sdn_IpUnknown, ip) : entry.Releasable ? null : F(Messages.Sdn_IpNotReleasable, ip);
    }

    /// <summary>
    ///     Release refused (null: allowed). Listed zone: as <see cref="ReleaseError(string, IEnumerable{SdnIpDto})" />. Zone not
    ///     listed by Proxmox (without DHCP) and address absent from the list: IPv4 address of a subnet of the VNet, never its gateway, readable
    ///     MAC if given; Proxmox itself refuses an address it does not have.
    /// </summary>
    public static string? ReleaseError(SdnIpRequest request, IEnumerable<SdnSubnetDto> subnets, IEnumerable<SdnIpDto> taken, bool unlisted)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ip = request.Ip.Trim();
        var listed = taken.ToList();
        if (!unlisted || listed.Any(t => NetworkAddress.Bare(t.Ip) == ip))
            return ReleaseError(ip, listed);
        var inVnet = subnets.ToList();
        if (NetworkAddress.Ip(ip) is not { AddressFamily: AddressFamily.InterNetwork } || !inVnet.Any(s => IsHost(s.Cidr, ip)))
            return Messages.Validation_SdnIp;
        if (!string.IsNullOrWhiteSpace(request.Mac) && !IsMac(request.Mac.Trim()))
            return Messages.Validation_SdnMac;
        return inVnet.Any(s => s.Gateway is { } gateway && NetworkAddress.Bare(gateway) == ip) ? F(Messages.Sdn_IpNotReleasable, ip) : null;
    }

    /// <summary>MAC "BC:24:11:3A:5C:01" (two hexadecimal digits per byte, six bytes).</summary>
    public static bool IsMac(string value) =>
        value.Split(':') is { Length: 6 } parts && parts.All(p => p.Length == 2 && p.All(Uri.IsHexDigit));

    private static long ToNumber(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
    }

    private static IPAddress FromNumber(uint value) => new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
}
