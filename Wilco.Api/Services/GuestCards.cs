using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Configurations of VMs and containers read to know who uses a bridge or a VNet, with the ones that could not be read: before a network is
///     removed or renamed, a VM left unread is never taken for a VM that does not use it.
/// </summary>
internal static class GuestCards
{
    /// <summary>Configurations of these guests (a few at a time, <paramref name="parallelism" />) and the names of the unread ones.</summary>
    public static async Task<(IReadOnlyList<(GuestSummary Guest, JsonElement Config)> Read, IReadOnlyList<string> Unread)> ReadAsync(ProxmoxClient reader,
        IEnumerable<GuestSummary> guests, long parallelism, CancellationToken ct)
    {
        var list = guests.OrderBy(g => g.VmId).ToList();
        var configs = await BoundedReads.WhenAllAsync(list, parallelism, guest => TolerantReads.OptionalAsync(reader,
            $"nodes/{Uri.EscapeDataString(guest.Node)}/{(guest.Type == GuestType.Lxc ? "lxc" : "qemu")}/{guest.VmId}/config", ct), ct);
        var pairs = list.Select((g, i) => (Guest: g, Config: configs[i])).ToList();
        return ([.. pairs.Where(p => p.Config.ValueKind == JsonValueKind.Object)],
            [.. pairs.Where(p => p.Config.ValueKind != JsonValueKind.Object).Select(p => Name(p.Guest))]);
    }

    public static string Name(GuestSummary guest) => $"{guest.VmId} {guest.Name}".Trim();

    /// <summary>Refusal naming the guests whose cards could not be read; null: all read.</summary>
    public static string? Refusal(IReadOnlyList<string> unread) => unread.Count == 0 ? null : F(Messages.Network_GuestsUnread, ObjectList.Values(unread));
}
