using System.Globalization;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Inventory checked in the background (pure core, tested): the "list" of a datacenter is what changes the display of the inventory without
///     being a figure (VMs present, name, node, state, type, template, lock, tags, pool, HA; nodes and their state). The figures (CPU, RAM,
///     uptime…) move at each reading and are only pushed at the interval of the figures.
/// </summary>
public static class InventoryChangeRules
{
    /// <summary>Fingerprint of the list: equal as long as no VM nor node has changed other than by its figures.</summary>
    public static string ListSignature(IEnumerable<GuestSummary> guests, IEnumerable<NodeSummary> nodes)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(nodes);
        var text = new StringBuilder();
        foreach (var g in guests.OrderBy(g => g.VmId))
        {
            text.Append(CultureInfo.InvariantCulture,
                    $"{g.VmId}|{g.Type}|{g.Name}|{g.Node}|{g.Status}|{g.IsTemplate}|{g.Lock}|{g.Pool}|{g.HaState}|")
                .AppendJoin(',', g.Tags.Order(StringComparer.Ordinal)).Append('\n');
        }

        foreach (var n in nodes.OrderBy(n => n.Name, StringComparer.Ordinal))
            text.Append(CultureInfo.InvariantCulture, $"node|{n.Name}|{n.Status}\n");
        return text.ToString();
    }

    /// <summary>
    ///     Must the page be notified after a check: the list has changed, or the figures pushed last time are at
    ///     least <paramref name="statsInterval" /> old. First check (nothing known): no, the page already has the reading it displays.
    /// </summary>
    public static bool ShouldNotify(string? previousSignature, string signature, DateTimeOffset? lastPushed, DateTimeOffset now, TimeSpan statsInterval) =>
        previousSignature is not null && (previousSignature != signature || lastPushed is null || now - lastPushed.Value >= statsInterval);
}
