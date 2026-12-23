using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Entities.Services;

/// <summary>Addresses and networks of the Network report (pure core, tested): CIDR, network of an address, common prefix.</summary>
public static class NetworkAddress
{
    /// <summary>IPv4 seen by an IPv6 socket ("::ffff:10.0.0.5") brought back to 10.0.0.5; any other address is returned as is.</summary>
    public static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>
    ///     Single IP address ("198.51.100.1"); null if it is not one. An IPv4 is written as four numbers: "10.0.100" or "10", which
    ///     .NET would accept (10.0.100.0, 0.0.0.10), are refused.
    /// </summary>
    public static IPAddress? Ip(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var trimmed = text.Trim();
        if (!trimmed.Contains(':', StringComparison.Ordinal) && trimmed.Split('.') is var parts
                                                             && (parts.Length != 4 || parts.Any(p => p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit))))
            return null;
        // "198.51.100.010": .NET may read the leading zero as octal (198.51.100.8); only the canonical form passes.
        return IPAddress.TryParse(trimmed, out var ip) && (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ip.ToString() == trimmed) ? ip : null;
    }

    /// <summary>
    ///     "198.51.100.11/24": the address and its network (198.51.100.0/24); a single address gives a one-address network (/32, /128). False if
    ///     the text is neither.
    /// </summary>
    public static bool TryParse(string? cidr, out IPAddress address, out IPNetwork network)
    {
        address = IPAddress.None;
        network = default;
        if (string.IsNullOrWhiteSpace(cidr))
            return false;

        var parts = cidr.Trim().Split('/');
        if (parts.Length > 2 || Ip(parts[0]) is not { } ip)
            return false;

        var max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = max;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix > max))
            return false;

        address = ip;
        network = new IPNetwork(Masked(ip, prefix), prefix);
        return true;
    }

    /// <summary>Network of an address in CIDR ("198.51.100.11/24" → "198.51.100.0/24"); null if unreadable.</summary>
    public static string? NetworkOf(string? cidr) => TryParse(cidr, out _, out var network) ? network.ToString() : null;

    /// <summary>Address in its canonical form (IPv6 in lowercase, compressed); the trimmed text as is if it is not one.</summary>
    public static string Canonical(string address) => IPAddress.TryParse(address.Trim(), out var ip) ? Plain(ip).ToString() : address.Trim();

    /// <summary>
    ///     Network written in its canonical form ("2001:DB8:10::/64" → "2001:db8:10::/64") when it has no host bit; any other text is returned
    ///     trimmed, as is (the validator will refuse it).
    /// </summary>
    public static string CanonicalNetwork(string cidr) =>
        TryParse(cidr, out var address, out var network) && cidr.Contains('/', StringComparison.Ordinal) && address.Equals(network.BaseAddress)
            ? network.ToString()
            : cidr.Trim();

    /// <summary>Host of a URL: a bare IPv6 is put in brackets ("fd00::1" → "[fd00::1]"), everything else is returned as is.</summary>
    public static string UrlHost(string address) => address.Contains(':', StringComparison.Ordinal) && !address.StartsWith('[') ? $"[{address}]" : address;

    /// <summary>Address without its prefix length ("198.51.100.12/24" → "198.51.100.12").</summary>
    public static string Bare(string ip) => ip.Split('/')[0].Trim();

    /// <summary>Addresses without their prefix, empty ones removed, each one once (case ignored).</summary>
    public static IReadOnlyList<string> Bares(IEnumerable<string> ips)
    {
        ArgumentNullException.ThrowIfNull(ips);
        return [.. ips.Select(Bare).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Does the network contain the address?</summary>
    public static bool Contains(string? network, string? ip) =>
        TryParse(network, out _, out var net) && Ip(ip) is { } address && net.Contains(address);

    /// <summary>Do two networks overlap (one contains the other)?</summary>
    public static bool Overlaps(string? a, string? b) =>
        TryParse(a, out _, out var left) && TryParse(b, out _, out var right) &&
        (left.Contains(right.BaseAddress) || right.Contains(left.BaseAddress));

    /// <summary>Number of leading bits common to two addresses of the same family (0 otherwise).</summary>
    public static int CommonPrefix(IPAddress a, IPAddress b)
    {
        if (a.AddressFamily != b.AddressFamily)
            return 0;
        var left = a.GetAddressBytes();
        var right = b.GetAddressBytes();
        var bits = 0;
        for (var i = 0; i < left.Length; i++)
        {
            var diff = left[i] ^ right[i];
            if (diff == 0)
            {
                bits += 8;
                continue;
            }

            bits += System.Numerics.BitOperations.LeadingZeroCount((uint)diff) - 24;
            break;
        }

        return bits;
    }

    /// <summary>Networks entered by hand: separated by commas, semicolons or spaces.</summary>
    public static IReadOnlyList<string> Split(string? text) =>
        (text ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>Host of an endpoint address ("https://198.51.100.20:8007" → "198.51.100.20"), or the text as is.</summary>
    public static string HostOf(string urlOrHost)
    {
        var text = urlOrHost.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return uri.Host.Trim('[', ']');
        var colon = text.LastIndexOf(':');
        return colon > 0 && text.IndexOf(':', StringComparison.Ordinal) == colon ? text[..colon] : text;
    }

    private static IPAddress Masked(IPAddress ip, int prefix)
    {
        var bytes = ip.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }

        return new IPAddress(bytes);
    }
}
