using System.Net;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Pure core of the inventory search over all the IP addresses of a VM (QEMU agent, interfaces of a container, configuration):
///     full address ("198.51.100.12", equality), start of address ("198.51.100.", "172.21"), piece taken at a dot ("3.12", like the
///     F1 search: "110.112" finds 172.21.110.112) or network in CIDR ("198.51.100.0/24", same
///     computation as the Network report: <see cref="NetworkAddress.Contains" />). A number alone ("10") is not an address: it searches the
///     VM names and numbers.
/// </summary>
public static partial class InventoryIpSearch
{
    /// <summary>The searched text targets an IP address (full, start of address or network).</summary>
    public static bool IsIpQuery(string? term)
    {
        var text = (term ?? "").Trim();
        if (text.Length == 0)
            return false;
        if (text.Contains('/', StringComparison.Ordinal))
            return NetworkAddress.TryParse(text, out _, out _);
        if (text.Contains(':', StringComparison.Ordinal))
            return IPAddress.TryParse(text, out _);
        return PrefixRegex().IsMatch(text);
    }

    /// <summary>
    ///     First address of the VM that matches the search, null if none (or if the text does not target an address). <paramref name="startsWith" />:
    ///     a full address also searches "starts with" ("192.0.2.2" finds 192.0.2.21), see <see cref="StartsWithFallback{T}" />.
    /// </summary>
    public static string? Match(string? term, IEnumerable<string> ips, bool startsWith = false)
    {
        ArgumentNullException.ThrowIfNull(ips);
        var text = (term ?? "").Trim();
        if (!IsIpQuery(text))
            return null;
        foreach (var ip in NetworkAddress.Bares(ips))
        {
            if (Matches(text, ip) || (startsWith && CompleteRegex().IsMatch(text) && ip.StartsWith(text, StringComparison.Ordinal)))
                return ip;
        }

        return null;
    }

    /// <summary>
    ///     Full address searched in a list: equality first; if no VM has this address, "starts with" over all their
    ///     addresses. True: pass <c>startsWith</c> to <see cref="Match" /> for each VM.
    /// </summary>
    public static bool StartsWithFallback<T>(string? term, IEnumerable<T> items, Func<T, IEnumerable<string>> ips)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(ips);
        var text = (term ?? "").Trim();
        return CompleteRegex().IsMatch(text) && !items.Any(i => Match(text, ips(i)) is not null);
    }

    private static bool Matches(string text, string ip)
    {
        if (text.Contains('/', StringComparison.Ordinal))
            return NetworkAddress.Contains(text, ip);
        if (text.Contains(':', StringComparison.Ordinal) || CompleteRegex().IsMatch(text))
            return string.Equals(text, ip, StringComparison.OrdinalIgnoreCase);
        return ip.StartsWith(text, StringComparison.Ordinal) || ip.Contains("." + text, StringComparison.Ordinal);
    }

    /// <summary>Start of an IPv4 address: at least two numbers ("172.21", "198.51.100.").</summary>
    [GeneratedRegex(@"^\d{1,3}\.(\d{1,3}\.?){0,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex PrefixRegex();

    /// <summary>Full IPv4 address (four numbers).</summary>
    [GeneratedRegex(@"^\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CompleteRegex();
}
