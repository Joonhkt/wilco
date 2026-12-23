using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Lab: VLAN and fixed IPs of the VMs of an environment (pure core). The VLAN comes from the role of the person ("Lab: VLAN by
///     profile" setting), the IP is taken among the free ones of the "VM IPs" range of New VM, outside the DHCP range and the gateway.
/// </summary>
public static class LaboIpRules
{
    /// <summary>
    ///     "Role: VLAN" lines of the setting, in the written order, separated by ";" or a line break. An unreadable line (empty role,
    ///     VLAN outside 2 to 4094) is ignored.
    /// </summary>
    public static IReadOnlyList<(string Role, int Vlan)> ParseProfileVlans(string? text)
    {
        var lines = new List<(string, int)>();
        foreach (var part in (text ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var cut = part.LastIndexOf(':');
            if (cut <= 0 || !int.TryParse(part[(cut + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var vlan) || vlan is < 2 or > 4094)
                continue;
            if (part[..cut].Trim() is { Length: > 0 } role)
                lines.Add((role, vlan));
        }

        return lines;
    }

    /// <summary>VLAN of the first role of the list that the person has (case has no effect); null if none matches.</summary>
    public static int? ProfileVlan(string? text, IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var mine = roles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (role, vlan) in ParseProfileVlans(text))
        {
            if (mine.Contains(role))
                return vlan;
        }

        return null;
    }

    /// <summary>
    ///     Why this last number cannot be given to a lab VM (outside the range, DHCP range, gateway, address taken), or null.
    ///     The rules of <see cref="NewVmRules.OctetRefusal" />, without the VM number derived from the IP: the lab takes its number separately.
    /// </summary>
    public static string? Refusal(string prefix, int octet, int gateway, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlySet<string> usedIps)
    {
        ArgumentNullException.ThrowIfNull(usedIps);
        if (range.Refusal(octet) is { } outside)
            return outside;
        if (octet >= dhcpStart && octet <= dhcpEnd)
            return "dhcp";
        if (octet == gateway)
            return "gateway";
        return usedIps.Contains(NewVmRules.Ip(prefix, octet)) ? "taken" : null;
    }

    /// <summary>
    ///     The first free last numbers of the VNet, going up, at most <paramref name="max" /> (candidates that the ping can still rule out);
    ///     <paramref name="takenVmIds" />: VM numbers taken or reserved, including the one New VM derives from an IP (an address whose number is
    ///     taken is ruled out).
    /// </summary>
    public static IReadOnlyList<int> FreeOctets(NewVmVnetDto vnet, VmIpRange range, int dhcpStart, int dhcpEnd, IReadOnlySet<string> usedIps, int max,
        IReadOnlySet<int>? takenVmIds = null)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        return
        [
            .. range.Octets().Where(o => Refusal(vnet.Prefix, o, vnet.Gateway, range, dhcpStart, dhcpEnd, usedIps) is null
                                         && !(NewVmRules.VmIdFromIp(NewVmRules.Ip(vnet.Prefix, o)) is { } id && takenVmIds?.Contains(id) == true)).Take(Math.Max(0, max))
        ];
    }

    /// <summary>cloud-init "ipconfig0" value of a fixed address: "ip=10.0.120.51/24,gw=10.0.120.254".</summary>
    public static string IpConfig(NewVmVnetDto vnet, int octet)
    {
        ArgumentNullException.ThrowIfNull(vnet);
        var (address, gateway) = NewVmRules.StaticAddress(vnet, octet);
        return CloudInitRules.IpConfig(CloudInitAddressMode.Static, address, gateway)!;
    }
}
