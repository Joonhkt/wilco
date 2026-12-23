using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the inventory search by MAC address: a MAC pasted from a switch, the UniFi or the DHCP, full or
///     its start, with colons or hyphens ("aa:bb:cc", "AA-BB-CC-11"). A text without a separator is not a MAC ("bc24"
///     searches the names), except the 12 digits of a full MAC.
/// </summary>
public static partial class InventoryMacSearch
{
    /// <summary>The searched text targets a MAC address (at least two groups separated by ":" or "-", or 12 hexadecimal digits).</summary>
    public static bool IsMacQuery(string? term)
    {
        var text = (term ?? "").Trim();
        return text.Length > 0 && (SeparatedRegex().IsMatch(text) || FullRegex().IsMatch(text));
    }

    /// <summary>Text reduced to its hexadecimal digits in lowercase ("AA-bb:01" → "aabb01").</summary>
    public static string Normalize(string? text) =>
        new([.. (text ?? "").Where(char.IsAsciiHexDigit).Select(char.ToLowerInvariant)]);

    /// <summary>First card of the VM whose MAC starts with the searched text, null if none (or if the text does not target a MAC).</summary>
    public static GuestMac? Match(string? term, IEnumerable<GuestMac> macs)
    {
        ArgumentNullException.ThrowIfNull(macs);
        if (!IsMacQuery(term))
            return null;
        var wanted = Normalize(term);
        return wanted.Length == 0 ? null : macs.FirstOrDefault(m => Normalize(m.Mac).StartsWith(wanted, StringComparison.Ordinal));
    }

    /// <summary>Length of the start of the displayed MAC that matches the text ("aa:bb" in "AA:BB:CC:11:22:33": 5), for highlighting.</summary>
    public static int MarkLength(string? term, string mac)
    {
        var wanted = Normalize(term).Length;
        var seen = 0;
        for (var i = 0; i < mac.Length; i++)
        {
            if (char.IsAsciiHexDigit(mac[i]) && ++seen == wanted)
                return i + 1;
        }

        return mac.Length;
    }

    [GeneratedRegex(@"^[0-9a-fA-F]{1,2}([:-][0-9a-fA-F]{0,2}){1,5}$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatedRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex FullRegex();
}
