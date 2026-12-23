using System.Net;
using System.Net.Sockets;

namespace Entities.Services;

/// <summary>
///     Address of the server hosting wilco, shown under "wilco" in the links: the one forced in Settings, otherwise
///     the one read on a node through the SSH key ("client-ip": where the key connects from). The container does not know its host's address.
///     Pure core, tested.
/// </summary>
public static class WilcoAddressRules
{
    /// <summary>Prefix of the script's response to "client-ip".</summary>
    public const string ClientIpAnswer = "client-ip=";

    /// <summary>
    ///     IPv4 address (four numbers without leading zeros) or IPv6 (without zone), written as links write it; an IPv6 carrying an IPv4
    ///     (::ffff:198.51.100.2) is reduced to the IPv4. Null: empty, unreadable, loopback, unspecified address or multicast.
    /// </summary>
    public static string? Normalize(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text) || text.Contains('%', StringComparison.Ordinal))
            return null;
        if (!text.Contains(':', StringComparison.Ordinal))
            return NodeSshRules.IsRouteTarget(text) && IPAddress.TryParse(text, out var v4) && Usable(v4) ? v4.ToString() : null;
        if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
            return null;
        ip = NetworkAddress.Plain(ip);
        return Usable(ip) ? ip.ToString() : null;
    }

    /// <summary>Address read from the script's response to "client-ip" ("client-ip=…" line), or null if it is missing or invalid.</summary>
    public static string? ParseClientIp(string? output) =>
        (output ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .FirstOrDefault(l => l.StartsWith(ClientIpAnswer, StringComparison.Ordinal)) is { } line
            ? Normalize(line[ClientIpAnswer.Length..])
            : null;

    /// <summary>Address shown: the forced one if valid, otherwise the one read (null: none, nothing is shown).</summary>
    public static string? Choose(string? forced, string? read) => Normalize(forced) ?? Normalize(read);

    private static bool Usable(IPAddress ip) =>
        !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)
        && !ip.IsIPv6Multicast && !(ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] is >= 224);
}
