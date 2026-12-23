using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Search of a VM by word (pure core): the word in the name, the number or a tag. Shared by the inventory, the choice of the VMs of a
///     backup, the scheduler and MCP (list_guests), which add their own fields to it (node, IP, system).
/// </summary>
public static class GuestSearchRules
{
    /// <summary>Words searched ("docker 01" → "docker", "01"): all must be found in the VM.</summary>
    public static string[] Words(string? search) =>
        (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Is the word in the name, the number (start or fragment) or a tag of the VM? Case ignored, like the Inventory.</summary>
    public static bool Matches(GuestSummary guest, string word)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(word);
        return guest.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
               || guest.VmId.ToString(CultureInfo.InvariantCulture).Contains(word, StringComparison.Ordinal)
               || guest.Tags.Any(t => t.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Is the word in the name of the VM's pool? (Typing a customer's name finds their VMs in the Inventory.)</summary>
    public static bool MatchesPool(GuestSummary guest, string word)
    {
        ArgumentNullException.ThrowIfNull(guest);
        ArgumentNullException.ThrowIfNull(word);
        return !string.IsNullOrEmpty(guest.Pool) && guest.Pool.Contains(word, StringComparison.OrdinalIgnoreCase);
    }
}
