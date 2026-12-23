using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>State of a node on its brick (Datacenters page): the badge and the edging of the brick.</summary>
public enum NodeBrickState
{
    /// <summary>Online, nothing urgent (pending updates are not enough to flag it).</summary>
    Online,

    /// <summary>To look at: restart required or local HA agent in maintenance.</summary>
    Attention,

    /// <summary>Offline.</summary>
    Offline
}

/// <summary>Summary of all the datacenters of the Datacenters page (navy panel at the top of the page).</summary>
public sealed record DatacentersSummary
{
    public int NodesOnline { get; init; }
    public int NodesTotal { get; init; }

    /// <summary>Running VMs and containers, excluding templates (a template never runs).</summary>
    public int GuestsRunning { get; init; }

    public int GuestsTotal { get; init; }

    /// <summary>Offline nodes, "datacenter / node" in page order.</summary>
    public IReadOnlyList<string> OfflineNodes { get; init; } = [];

    /// <summary>Datacenters that did not answer: their nodes and VMs are not counted.</summary>
    public IReadOnlyList<string> Unreachable { get; init; } = [];
}

/// <summary>Datacenters page (global summary, card of each datacenter and bricks of its nodes), interface side: pure core, tested.</summary>
public static class DatacenterCardRules
{
    /// <summary>Order of the cards: by datacenter number (1, 2, 3, as in the operation numbers), then by name.</summary>
    public static IReadOnlyList<DatacenterNodesDto> Ordered(IEnumerable<DatacenterNodesDto> datacenters) =>
        [.. datacenters.OrderBy(d => d.Datacenter.Number).ThenBy(d => d.Datacenter.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>
    ///     Datacenters that the home totals (CPU, RAM, storage) do not count, because they were not read: "without Lyon Lab
    ///     (unreachable)", shown next to the badges; null when all are counted. Never a silent partial total.
    /// </summary>
    public static string? NotCounted(IEnumerable<DatacenterHealth> datacenters)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        var names = datacenters.Where(d => !d.Reachable).Select(d => d.Datacenter.Name).ToList();
        return names.Count == 0
            ? null
            : string.Format(CultureInfo.CurrentCulture, names.Count == 1 ? Messages.Dashboard_NotCountedOne : Messages.Dashboard_NotCounted, string.Join(", ", names));
    }

    /// <summary>Number of shades of the card roofs (yellow, turquoise, pink: the colors of the three spaces), taken in turn.</summary>
    public const int RoofTones = 3;

    /// <summary>Port of the Proxmox VE API and interface, implied in the card footers.</summary>
    private const int ProxmoxPort = 8006;

    /// <summary>Online nodes and running VMs of all reachable datacenters, offline nodes and unreachable datacenters.</summary>
    public static DatacentersSummary Summarize(IEnumerable<DatacenterNodesDto> datacenters)
    {
        ArgumentNullException.ThrowIfNull(datacenters);
        var list = datacenters.ToList();
        var reachable = list.Where(d => d.Health.Reachable).ToList();
        return new DatacentersSummary
        {
            NodesOnline = reachable.Sum(d => d.Totals.NodesOnline),
            NodesTotal = reachable.Sum(d => d.Totals.NodesTotal),
            GuestsRunning = reachable.Sum(d => d.Totals.GuestsRunning),
            GuestsTotal = reachable.Sum(d => d.Totals.GuestsTotal),
            OfflineNodes = reachable.SelectMany(d => d.Nodes.Where(n => !n.Summary.Online).Select(n => $"{d.Datacenter.Name} / {n.Summary.Name}")).ToList(),
            Unreachable = list.Where(d => !d.Health.Reachable).Select(d => d.Datacenter.Name).ToList()
        };
    }

    /// <summary>Health badge of a card: critical if there is a critical point, warning if there are only warnings, null otherwise.</summary>
    public static HealthSeverity? Worst(int critical, int warning) =>
        critical > 0 ? HealthSeverity.Critical
        : warning > 0 ? HealthSeverity.Warning
        : null;

    /// <summary>
    ///     State of a node brick: offline; to look at if it has to restart or if its HA agent is in maintenance (the same
    ///     rules as the edging of the hosts table, <see cref="NodeRules.Attention" />); online otherwise.
    /// </summary>
    public static NodeBrickState BrickState(NodeOverviewDto node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return NodeRules.Attention(node) switch
        {
            HealthSeverity.Critical => NodeBrickState.Offline,
            HealthSeverity.Warning => NodeBrickState.Attention,
            _ => NodeBrickState.Online
        };
    }

    /// <summary>Local HA agent to flag on the brick: any state other than active or idle (maintenance, lost lock…).</summary>
    public static bool LrmWorthShowing(string? lrmState) => lrmState is not null and not "active" and not "idle";

    /// <summary>
    ///     Stroke of a load ring drawn on a circumference of 100 (<c>stroke-dasharray</c> attribute): the filled part, clamped
    ///     from 0 to 100, then the circumference.
    /// </summary>
    // Integer percent: a refresh that does not change the displayed percent does not touch the stroke, the ring is not redrawn.
    public static string RingDash(double fraction) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Round(Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * 100, MidpointRounding.AwayFromZero):0} 100");

    /// <summary>Integer percentage displayed at the center of a ring: 0.383 → "38".</summary>
    public static string RingValue(double fraction) =>
        Math.Round(Math.Clamp(double.IsNaN(fraction) ? 0 : fraction, 0, 1) * 100, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Shade of the card roof at this place in the page (1, 2 or 3, in turn).</summary>
    public static int RoofTone(int index) => (Math.Abs(index) % RoofTones) + 1;

    /// <summary>
    ///     Host name of an API URL for the card footer ("https://pve-paris-01.example.local:8006" → "pve-paris-01.example.local");
    ///     the port is only kept if it is not the Proxmox VE one (8006). An unreadable URL is returned as is.
    /// </summary>
    public static string Host(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            return url.Trim();
        return uri.IsDefaultPort || uri.Port == ProxmoxPort ? uri.Host : $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
    }
}
