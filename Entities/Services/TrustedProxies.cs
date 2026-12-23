using System.Net;

namespace Entities.Services;

/// <summary>Proxies whose X-Forwarded-* headers are trusted (audit IP address, scheme, host).</summary>
public static class TrustedProxies
{
    /// <summary>Loopback (IPv4 and IPv6), always trusted by default.</summary>
    private static readonly string[] _Loopback = ["127.0.0.0/8", "::1/128"];

    /// <summary>
    ///     Proxies trusted by the API. Empty setting: the internal network of the stack (subnets of the API interfaces, that is,
    ///     the Docker network where the UI calls it) and the loopback; another private address is no longer trusted.
    ///     Filled-in setting: this list, and it alone.
    /// </summary>
    public static (IReadOnlyList<System.Net.IPNetwork> Networks, IReadOnlyList<IPAddress> Addresses) Resolve(string? setting,
        IEnumerable<(IPAddress Address, int PrefixLength)> localInterfaces)
    {
        if (!string.IsNullOrWhiteSpace(setting))
            return Parse(setting);
        var networks = new List<System.Net.IPNetwork>();
        foreach (var entry in _Loopback)
            networks.Add(System.Net.IPNetwork.Parse(entry));
        foreach (var (address, prefix) in localInterfaces)
            if (NetworkOf(address, prefix) is { } network && !networks.Contains(network))
                networks.Add(network);
        return (networks, []);
    }

    /// <summary>
    ///     Addresses and prefixes of the interfaces of this container or machine (excluding loopback and link-local addresses) that go out
    ///     through a gateway (<see cref="Routed" />).
    /// </summary>
    public static IEnumerable<(IPAddress Address, int PrefixLength)> LocalInterfaces() =>
        Routed(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(i => i.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(i =>
            {
                var properties = i.GetIPProperties();
                var routed = properties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                return properties.UnicastAddresses.Select(a => (a.Address, a.PrefixLength, routed));
            })
            .Where(a => !IPAddress.IsLoopback(a.Address) && !a.Address.IsIPv6LinkLocal)
            .ToList());

    /// <summary>
    ///     Networks trusted by default: those of the interfaces that have a gateway, that is, the "internal" network of the stack where the UI
    ///     calls the API. Docker "internal" networks (database, portail-sync) have none: a compromised portal can no longer
    ///     falsify the audit address or the limits there with an X-Forwarded-For. No routed interface (machine without a gateway): all, as before.
    /// </summary>
    public static IReadOnlyList<(IPAddress Address, int PrefixLength)> Routed(IReadOnlyCollection<(IPAddress Address, int PrefixLength, bool HasGateway)> interfaces)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        var routed = interfaces.Where(i => i.HasGateway).ToList();
        return [.. (routed.Count > 0 ? routed : interfaces).Select(i => (i.Address, i.PrefixLength))];
    }

    /// <summary>First entry of the list that is neither an IP address nor a CIDR network; null if everything parses (or the list is empty).</summary>
    public static string? Error(string? list) =>
        TextRules.CommaList(list)
            .FirstOrDefault(e => e.Contains('/', StringComparison.Ordinal) ? !System.Net.IPNetwork.TryParse(e, out _) : !IPAddress.TryParse(e, out _));

    /// <summary>The network of an address and its prefix ("172.18.0.5", 16 → 172.18.0.0/16); null if the prefix is wrong.</summary>
    internal static System.Net.IPNetwork? NetworkOf(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        if (prefixLength < 0 || prefixLength > bytes.Length * 8)
            return null;
        for (var i = 0; i < bytes.Length; i++)
        {
            var kept = Math.Clamp(prefixLength - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - kept));
        }

        return new System.Net.IPNetwork(new IPAddress(bytes), prefixLength);
    }

    /// <summary>
    ///     Addresses and CIDR networks of a comma-separated list. Empty list: loopback only. Unreadable entry: ignored.
    /// </summary>
    public static (IReadOnlyList<System.Net.IPNetwork> Networks, IReadOnlyList<IPAddress> Addresses) Parse(string? list)
    {
        var networks = new List<System.Net.IPNetwork>();
        var addresses = new List<IPAddress>();
        foreach (var entry in TextRules.CommaList(list))
        {
            if (entry.Contains('/', StringComparison.Ordinal) && System.Net.IPNetwork.TryParse(entry, out var network))
                networks.Add(network);
            else if (IPAddress.TryParse(entry, out var address))
                addresses.Add(address);
        }

        if (networks.Count == 0 && addresses.Count == 0)
            addresses.AddRange([IPAddress.Loopback, IPAddress.IPv6Loopback]);
        return (networks, addresses);
    }
}
