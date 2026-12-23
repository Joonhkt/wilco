using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Entities.Services;

/// <summary>
///     Lab network (pure core): VLAN specific to each environment, address to give to connect by RDP, .rdp file.
/// </summary>
public static class LaboNetwork
{
    /// <summary>Smallest free VLAN of the range [<paramref name="start" />, <paramref name="end" />], null if the range is used up.</summary>
    /// <param name="start">First VLAN of the range.</param>
    /// <param name="end">Last VLAN of the range.</param>
    /// <param name="used">VLANs already assigned (environments not deleted).</param>
    public static int? NextVlan(int start, int end, IEnumerable<int?> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        var taken = used.OfType<int>().ToHashSet();
        for (var vlan = start; vlan <= end; vlan++)
        {
            if (!taken.Contains(vlan))
                return vlan;
        }

        return null;
    }

    /// <summary>
    ///     Usable address to reach a VM: neither APIPA (169.254.0.0/16, Windows without DHCP), nor loopback (127.0.0.0/8, ::1), nor
    ///     null address, nor link-local IPv6 (fe80::/10).
    /// </summary>
    public static bool Usable(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !IPAddress.TryParse(address.Trim(), out var ip))
            return false;
        ip = NetworkAddress.Plain(ip);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !ip.IsIPv6LinkLocal && !ip.IsIPv6Multicast;
        var bytes = ip.GetAddressBytes();
        return !(bytes[0] == 169 && bytes[1] == 254) && bytes[0] != 127;
    }

    /// <summary>Usable addresses, IPv4 first, in their order (without duplicates).</summary>
    public static IReadOnlyList<string> UsableAddresses(IEnumerable<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return addresses.Where(Usable).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a.Contains(':', StringComparison.Ordinal) ? 1 : 0).ToList();
    }

    /// <summary>Address to put in the .rdp file and to display: the first usable one, IPv4 first; null if none.</summary>
    public static string? ConnectAddress(IEnumerable<string> addresses) => UsableAddresses(addresses) is [var first, ..] ? first : null;

    /// <summary>
    ///     Explicit local account (".\Administrateur"): on a computer joined to a domain, an account without a prefix would be looked up in the
    ///     domain. An already qualified account ("DOMAIN\account", "account@domain") is kept as is.
    /// </summary>
    public static string LocalAccount(string user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Contains('\\', StringComparison.Ordinal) || user.Contains('@', StringComparison.Ordinal) ? user : ".\\" + user;
    }

    /// <summary>.rdp file of a lab VM (direct connection, when the computer sees the lab network).</summary>
    public static string RdpFile(string address, string user, string name)
    {
        ArgumentNullException.ThrowIfNull(address);
        var host = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;
        return string.Create(CultureInfo.InvariantCulture,
            $"full address:s:{host}:3389\r\nusername:s:{LocalAccount(user)}\r\nprompt for credentials:i:1\r\nscreen mode id:i:2\r\n" +
            $"desktopwidth:i:1600\r\ndesktopheight:i:900\r\nsession bpp:i:32\r\nauthentication level:i:2\r\nalternate shell:s:\r\n" +
            $"title:s:{name}\r\n");
    }
}
