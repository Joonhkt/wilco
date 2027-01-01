using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>IP card of a VM page: the public address (if there is one), the agent's (main private one), then the others.</summary>
/// <param name="Public">First non-private address set on the VM (IPv4 first), null if there is none.</param>
/// <param name="Agent">First private address (IPv4 first), the one through which the VM is reached on the internal network.</param>
/// <param name="Others">All the others, in the agent's order ("+N ▾").</param>
public sealed record GuestIpCard(GuestIpAddress? Public, GuestIpAddress? Agent, IReadOnlyList<GuestIpAddress> Others)
{
    /// <summary>Addresses shown on the card, public first.</summary>
    public IReadOnlyList<GuestIpAddress> Shown => new[] { Public, Agent }.OfType<GuestIpAddress>().ToList();
}

/// <summary>
///     Classification of a VM's addresses (pure core, tested). Private: RFC 1918 (10/8, 172.16/12, 192.168/16), CGNAT (100.64/10),
///     link-local (169.254/16, fe80::/10), loopback (127/8, ::1), unspecified, IPv6 ULA (fc00::/7). Any other address is public (the public
///     IP is set on the VM, read by the QEMU agent).
/// </summary>
public static class GuestIpRules
{
    /// <summary>
    ///     Why a VM or a container has no address to show: stopped, otherwise for a VM the QEMU agent (missing or right missing); a container
    ///     has no QEMU agent, it just has no address read.
    /// </summary>
    public static string NoAddressReason(GuestType type, bool running) => (type == GuestType.Lxc, running) switch
    {
        (true, true) => Messages.GuestIp_NoneContainer,
        (true, false) => Messages.GuestIp_StoppedContainer,
        (false, true) => Messages.GuestIp_NoneAgent,
        _ => Messages.GuestIp_StoppedVm
    };

    /// <summary>Private address (or unreadable: never shown as public).</summary>
    public static bool IsPrivate(string address)
    {
        if (!IPAddress.TryParse(address, out var ip))
            return true;
        ip = NetworkAddress.Plain(ip);
        // The scope ("::1%1") counts in the comparison of two addresses: compared without it.
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.ScopeId != 0)
            ip = new IPAddress(ip.GetAddressBytes());
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None))
            return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast;

        var b = ip.GetAddressBytes();
        return b[0] == 10
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] is >= 64 and <= 127)
               || (b[0] == 169 && b[1] == 254)
               || b[0] == 0
               || b[0] >= 224;
    }

    /// <summary>IP card: public (IPv4 first), agent (private, IPv4 first), others in the order received.</summary>
    public static GuestIpCard Card(IReadOnlyList<GuestIpAddress> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var distinct = addresses.GroupBy(a => a.Address, StringComparer.Ordinal).Select(g => g.First()).ToList();
        var ordered = distinct.OrderBy(a => IsV4(a.Address) ? 0 : 1).ToList();
        var publicAddress = ordered.FirstOrDefault(a => !IsPrivate(a.Address));
        var agent = ordered.FirstOrDefault(a => IsPrivate(a.Address) && IPAddress.TryParse(a.Address, out _));
        return new GuestIpCard(publicAddress, agent, distinct.Where(a => a != publicAddress && a != agent).ToList());
    }

    /// <summary>
    ///     Addresses read on the VM itself (QEMU agent, interfaces of a container), apart from the page: running VM, container or enabled agent.
    ///     Otherwise there is nothing to wait for (VM stopped, agent disabled).
    /// </summary>
    public static bool ReadsLive(GuestType type, bool running, bool? agent) => running && (type == GuestType.Lxc || agent == true);

    /// <summary>
    ///     Enabled QEMU agent that does not answer: running VM, option enabled, addresses read (no longer loading) and none found, which the IP
    ///     card words as "QEMU agent missing or right missing"; the agent tile then says "enabled, not answering".
    /// </summary>
    public static bool AgentSilent(GuestType type, bool running, bool? agent, bool reading, int addresses) =>
        type == GuestType.Qemu && running && agent == true && !reading && addresses == 0;

    private static bool IsV4(string address) => IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;
}
