using System.Net;
using System.Net.Sockets;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Free IPs of an IPv4 subnet (Subnets tab): usable addresses (neither network nor broadcast) minus the gateway, the DHCP
///     range and the addresses already taken (<see cref="RelocationRules.FreeIp" /> follows the same rules).
/// </summary>
public static class SdnSubnetRules
{
    /// <summary>Free and total; null if the network is unreadable, IPv6 or too small (/31, /32).</summary>
    public static (int Free, int Total)? Free(string? cidr, string? gateway, IReadOnlyList<SdnDhcpRange> dhcp, IReadOnlySet<string> taken)
    {
        ArgumentNullException.ThrowIfNull(dhcp);
        ArgumentNullException.ThrowIfNull(taken);
        if (!NetworkAddress.TryParse(cidr, out _, out var net) || net.BaseAddress.AddressFamily != AddressFamily.InterNetwork || net.PrefixLength > 30)
            return null;
        var mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength);
        var start = ToUInt(net.BaseAddress) & mask;
        var broadcast = start | ~mask;
        var total = (long)(broadcast - start - 1);
        var blocked = new HashSet<uint>();
        if (NetworkAddress.Ip(gateway) is { AddressFamily: AddressFamily.InterNetwork } gw && net.Contains(gw))
            blocked.Add(ToUInt(gw));
        foreach (var range in dhcp)
        {
            if (NetworkAddress.Ip(range.Start) is not { } from || NetworkAddress.Ip(range.End) is not { } to)
                continue;
            for (var value = Math.Max(ToUInt(from), start + 1); value <= Math.Min(ToUInt(to), broadcast - 1); value++)
                blocked.Add(value);
        }

        foreach (var ip in taken)
        {
            if (NetworkAddress.Ip(ip) is { AddressFamily: AddressFamily.InterNetwork } address && net.Contains(address) && ToUInt(address) is var v && v > start && v < broadcast)
                blocked.Add(v);
        }

        return ((int)(total - blocked.Count), (int)total);
    }

    /// <summary>Text "12 / 254".</summary>
    public static string Text(int free, int total) => $"{free} / {total}";

    /// <summary>Below the threshold: less than <paramref name="percent" /> % of addresses free.</summary>
    public static bool IsLow(int free, int total, int percent) => total > 0 && free * 100d / total < percent;

    private static uint ToUInt(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}
