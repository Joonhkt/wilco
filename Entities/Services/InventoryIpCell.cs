using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>What the IP cell of an inventory row shows.</summary>
public enum InventoryIpKind
{
    /// <summary>Nothing (VM stopped, or no known address).</summary>
    None,

    /// <summary>An IP address.</summary>
    Ip,

    /// <summary>The VM number, found by the search.</summary>
    VmId,

    /// <summary>A MAC address, found by the search; <see cref="InventoryIpCell.Card" /> gives its card.</summary>
    Mac
}

/// <summary>
///     IP cell of a row: the text, whether it is public ("pub" badge), the part highlighted by the search (start and length, 0:
///     nothing), and the other addresses ("+1" and the list on hover).
/// </summary>
public sealed record InventoryIpCell(InventoryIpKind Kind, string Text, bool IsPublic, int MarkStart, int MarkLength, IReadOnlyList<string> Others)
{
    public static readonly InventoryIpCell Empty = new(InventoryIpKind.None, "", false, 0, 0, []);

    /// <summary>Card of the found MAC ("net0"), empty outside a search by MAC.</summary>
    public string Card { get; init; } = "";

    /// <summary>Text before the highlighted part, the highlighted part, and the rest.</summary>
    public (string Before, string Marked, string After) Parts =>
        MarkLength <= 0 ? (Text, "", "") : (Text[..MarkStart], Text.Substring(MarkStart, MarkLength), Text[(MarkStart + MarkLength)..]);
}

/// <summary>
///     IP cell of the inventory (pure core, tested), in place of the VM number: the public address set on the VM ("pub"
///     badge), otherwise that of the agent; nothing for a stopped VM. The search prevails: the found address (even if it is not the one
///     usually shown), or the VM number when searching for a number that it contains, with the found part highlighted.
/// </summary>
public static class InventoryIpCells
{
    public static InventoryIpCell Build(string? search, int vmId, bool running, IReadOnlyList<string> ips, IReadOnlyList<GuestMac>? macs = null)
    {
        ArgumentNullException.ThrowIfNull(ips);
        var term = (search ?? "").Trim();

        // Search by MAC: the found MAC and its card, even for a stopped VM.
        if (macs is not null && InventoryMacSearch.Match(term, macs) is { } mac)
            return new InventoryIpCell(InventoryIpKind.Mac, mac.Mac, false, 0, InventoryMacSearch.MarkLength(term, mac.Mac), []) { Card = mac.Card };

        var all = NetworkAddress.Bares(ips).ToList();

        // Row displayed by the "starts with" fallback (no VM has the exact address): its address that starts with the text.
        if ((InventoryIpSearch.Match(term, all) ?? InventoryIpSearch.Match(term, all, startsWith: true)) is { } hit)
        {
            // Start of address: the start highlighted; full address or network: the whole address.
            var prefix = !term.Contains('/', StringComparison.Ordinal) && hit.StartsWith(term, StringComparison.OrdinalIgnoreCase);
            return new InventoryIpCell(InventoryIpKind.Ip, hit, !GuestIpRules.IsPrivate(hit), 0, prefix ? term.Length : hit.Length, Except(all, hit));
        }

        var id = vmId.ToString(CultureInfo.InvariantCulture);
        if (term.Length > 0 && term.All(char.IsAsciiDigit) && id.Contains(term, StringComparison.Ordinal))
            return new InventoryIpCell(InventoryIpKind.VmId, id, false, id.IndexOf(term, StringComparison.Ordinal), term.Length, []);

        if (!running || all.Count == 0)
            return InventoryIpCell.Empty;

        var card = GuestIpRules.Card([.. all.Select(a => new GuestIpAddress(a, null))]);
        var shown = (card.Public ?? card.Agent)?.Address ?? all[0];
        return new InventoryIpCell(InventoryIpKind.Ip, shown, card.Public is not null, 0, 0, Except(all, shown));
    }

    private static List<string> Except(List<string> all, string shown) => [.. all.Where(a => !string.Equals(a, shown, StringComparison.OrdinalIgnoreCase))];
}
