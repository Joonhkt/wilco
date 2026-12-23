using System.Net;
using System.Net.Sockets;

namespace Entities.Services;

/// <summary>
///     SSH address of a Docker host tied to its VM: only a known IP of this VM, and of it alone, is accepted (otherwise a test VM
///     could target the Docker host of a production VM, the wilco key being the same everywhere, and bypass scope and arming).
/// </summary>
public static partial class DockerRules
{
    /// <summary>
    ///     Is <paramref name="address" /> an IP of the VM (<paramref name="mine" />) that no other VM of the datacenter carries
    ///     (<paramref name="others" />: docker0 bridge, alias added in the guest)? A host name, an abbreviated IP ("10.1"): no.
    /// </summary>
    /// <remarks>
    ///     <paramref name="others" />: IPs of the other VMs of ALL datacenters and addresses of the other saved Docker hosts
    ///     (compared with the VM's datacenter only, a production host IP added in the guest would pass). Loopback, link-local and
    ///     null address never: they do not designate the VM as seen from wilco.
    /// </remarks>
    public static bool IsKnownAddress(string? address, IEnumerable<string> mine, IEnumerable<string>? others = null) =>
        Canonical(address) is { } ip && !IsLocalOnly(ip) && KnownAddresses(mine, others).Contains(ip, StringComparer.Ordinal);

    private static bool IsLocalOnly(string canonical)
    {
        var ip = IPAddress.Parse(canonical);
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal;
        var bytes = ip.GetAddressBytes();
        return bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254);
    }

    /// <summary>IPs of the VM that no other carries, in their canonical form, in order (IPv4 first): those that can be entered.</summary>
    public static IReadOnlyList<string> KnownAddresses(IEnumerable<string> mine, IEnumerable<string>? others = null)
    {
        ArgumentNullException.ThrowIfNull(mine);
        var shared = (others ?? []).Select(Canonical).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return
        [
            .. mine.Select(Canonical).OfType<string>().Where(ip => !shared.Contains(ip)).Distinct(StringComparer.Ordinal)
                .OrderBy(ip => ip.Contains(':', StringComparison.Ordinal) ? 1 : 0)
        ];
    }

    /// <summary>
    ///     compose.yaml read at an address ("URL" of the New stack): wilco itself connects, never to an address that only targets
    ///     itself (loopback, link-local including the metadata of a cloud at 169.254.169.254, null address, broadcast): its internal
    ///     services could be read that way through the dialog. The private network is only allowed if it is listed (<see cref="IsAllowedPrivate" />).
    /// </summary>
    public static bool IsFetchableAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var ip = NetworkAddress.Plain(address);
        // Common rule of outbound requests (metadata 100.100.100.200, 168.63.129.16, fd00:ec2::254, NAT64).
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast) || OutboundAddressRules.IsForbidden(ip))
            return false;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return !(ip.IsIPv6LinkLocal || ip.IsIPv6Multicast);
        var bytes = ip.GetAddressBytes();
        // 0.0.0.0/8 ("this host"), 169.254/16 (link-local), 224/4 (multicast) and beyond.
        return bytes[0] != 0 && !(bytes[0] == 169 && bytes[1] == 254) && bytes[0] < 224;
    }

    /// <summary>
    ///     Private network (RFC 1918: 10/8, 172.16/12, 192.168/16, RFC 6598 shared: 100.64/10, IPv6 ULA: fc00::/7),
    ///     mapped IPv4 included.
    /// </summary>
    public static bool IsPrivateAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var ip = NetworkAddress.Plain(address);
        var bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (bytes[0] & 0xFE) == 0xFC;
        return bytes[0] == 10 || (bytes[0] == 172 && (bytes[1] & 0xF0) == 16) || (bytes[0] == 192 && bytes[1] == 168) || (bytes[0] == 100 && (bytes[1] & 0xC0) == 64);
    }

    /// <summary>
    ///     Private address allowed for the compose.yaml of a new stack (setting "operations.docker.adresses-permises"): the requested name
    ///     (<paramref name="host" />, that of the redirect if there is one) is listed, or the address is in a listed network (CIDR or single IP).
    ///     Empty or unreadable list: nothing private is allowed.
    /// </summary>
    public static bool IsAllowedPrivate(string? host, IPAddress address, string? allowList)
    {
        ArgumentNullException.ThrowIfNull(address);
        var ip = NetworkAddress.Plain(address);
        var name = (host ?? "").Trim().TrimEnd('.');
        foreach (var entry in AllowListEntries(allowList))
        {
            if (TryNetwork(entry, out var network))
            {
                if (network.Contains(ip))
                    return true;
            }
            else if (string.Equals(entry.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>First entry of the list that is neither a host name, nor an IP, nor a CIDR network ("10.20.0.0/16"); null if everything reads.</summary>
    public static string? AllowListError(string? allowList) =>
        AllowListEntries(allowList).FirstOrDefault(e => !TryNetwork(e, out _) && Uri.CheckHostName(e.TrimEnd('.')) != UriHostNameType.Dns);

    /// <summary>Entries of the list, separated by commas, semicolons or spaces.</summary>
    private static IEnumerable<string> AllowListEntries(string? allowList) =>
        (allowList ?? "").Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>CIDR network ("10.20.0.0/16", "fd00::/8") or single IP (network of one address).</summary>
    private static bool TryNetwork(string entry, out IPNetwork network)
    {
        if (entry.Contains('/', StringComparison.Ordinal))
            return IPNetwork.TryParse(entry, out network);
        if (IPAddress.TryParse(entry, out var ip) && (ip.AddressFamily != AddressFamily.InterNetwork || entry.Count(c => c == '.') == 3))
        {
            ip = NetworkAddress.Plain(ip);
            network = new IPNetwork(ip, ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        network = default;
        return false;
    }

    /// <summary>Interface of a container bridge (docker0, br-…, veth…): its IPs are the same from one VM to another, never that of the VM.</summary>
    public static bool IsBridgeInterface(string? name) =>
        name is not null && (name.StartsWith("docker", StringComparison.Ordinal) || name.StartsWith("br-", StringComparison.Ordinal)
                                                                                || name.StartsWith("veth", StringComparison.Ordinal));

    /// <summary>IP in canonical form ("10.0.0.5", compressed IPv6, mapped IPv4 brought back to IPv4, without "/24" prefix); null otherwise.</summary>
    private static string? Canonical(string? text)
    {
        var value = (text ?? "").Trim().Split('/')[0];
        if (value.Length == 0 || !IPAddress.TryParse(value, out var ip))
            return null;
        if (ip.AddressFamily == AddressFamily.InterNetwork && value.Count(c => c == '.') != 3)
            return null;
        ip = NetworkAddress.Plain(ip);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            ip.ScopeId = 0;
        return ip.ToString();
    }
}
