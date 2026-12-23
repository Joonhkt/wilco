using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Position of a node on the cluster map (260 × 210 coordinate space of a node's page).</summary>
/// <param name="Name">Node name.</param>
/// <param name="X">Center, x coordinate.</param>
/// <param name="Y">Center, y coordinate.</param>
/// <param name="Radius">Radius of the disc.</param>
/// <param name="Current">The node of the page (highlighted).</param>
/// <param name="NameX">Anchor point of the name, x coordinate: outside the circle, on the node's side.</param>
/// <param name="NameY">Anchor point of the name, y coordinate.</param>
/// <param name="NameSide">The name runs from the anchor point to the right (1), to the left (-1) or is centered on it (0).</param>
/// <param name="NameRise">The name is below the anchor point (1), above (-1) or centered on it (0).</param>
public sealed record ClusterSpot(string Name, double X, double Y, double Radius, bool Current, double NameX = 0, double NameY = 0, int NameSide = 0,
    int NameRise = 1);

/// <summary>
///     Node page, "map" view (pure core, tested): intensity of the VM tiles, level of a storage, cluster map, certificate closest
///     to expiry.
/// </summary>
public static partial class NodePlanRules
{
    /// <summary>
    ///     "Now" CPU and RAM tiles of a node: the status read this instant, otherwise the inventory; null when nothing is known (node
    ///     offline, or online without statistics for lack of Sys.Audit): "—", never a 0 % that would pass for an idle node.
    /// </summary>
    public static (double? Cpu, long? MemUsed, long MemTotal, int Threads) Now(NodeSummary node, NodeStatusDto? status)
    {
        ArgumentNullException.ThrowIfNull(node);
        var memTotal = status?.MemTotal > 0 ? status.MemTotal : node.MemTotal;
        var threads = status?.Threads > 0 ? status.Threads : node.CpuCores;
        if (status is null && (!node.Online || node.StatsUnavailable))
            return (null, null, memTotal, threads);
        return (status?.CpuUsage ?? node.CpuUsage, status?.MemTotal > 0 ? status.MemUsed : node.MemUsed, memTotal, threads);
    }

    /// <summary>
    ///     "VMs and CTs" tile of a node: same total as the maintenance wizard and the Datacenters map. Someone who only sees
    ///     part of the node reads the node total (others' VMs counted, never named) and their own share; otherwise only their VMs.
    /// </summary>
    public static (int Total, int Running, int? Mine) GuestsTile(NodeSummary node, bool whole, int visible, int visibleRunning)
    {
        ArgumentNullException.ThrowIfNull(node);
        return !whole && node.GuestCount > visible ? (node.GuestCount, node.RunningGuestCount, visible) : (visible, visibleRunning, null);
    }

    /// <summary>Width and height of the cluster map coordinate space.</summary>
    public const double MapWidth = 260;

    public const double MapHeight = 210;

    /// <summary>Room for a name (height, width), gap between a disc and its name, halo of the current node.</summary>
    public const double NameHeight = 16;

    public const double NameWidth = 48;

    /// <summary>Width of one character of the name in the coordinate space (font at most 4.6 % of the map width): a long name keeps all its room.</summary>
    private const double NameCharWidth = 7.2;
    private const double NameGap = 4;
    private const double Halo = 6;

    /// <summary>Usage level of a storage with the Health thresholds (in %): "ok", "warning" or "critical".</summary>
    public static string StorageLevel(double ratio, int warningPercent, int criticalPercent)
    {
        var percent = ratio * 100;
        if (criticalPercent > 0 && percent >= criticalPercent)
            return "critical";
        return warningPercent > 0 && percent >= warningPercent ? "warning" : "ok";
    }

    /// <summary>
    ///     Cluster map: the nodes sorted by name (natural order: pve-node-2 before pve-node-11) on a circle, clockwise from the bottom
    ///     left (a single one: in the center; two: side by side). Each node keeps the same place whatever page is open: only the node of
    ///     the page is enlarged and highlighted, so it is clear that the host has changed. The discs shrink as the cluster grows, so that
    ///     they do not touch. Each name is written outside the circle, on its node's side (left of a node on the left, above a node at
    ///     the top): it never goes under a neighboring node, even with 8 nodes or more.
    /// </summary>
    public static IReadOnlyList<ClusterSpot> ClusterLayout(IReadOnlyList<string> nodes, string current)
    {
        if (nodes.Count == 0)
            return [];

        // Fixed order, independent of the node of the page: a node's place depends only on its name.
        var ordered = nodes.OrderBy(NaturalKey, StringComparer.Ordinal).ToList();
        if (ordered.Count == 1)
        {
            var y = MapHeight / 2 - NameHeight / 2;
            return [new ClusterSpot(ordered[0], MapWidth / 2, y, 34, ordered[0] == current, MapWidth / 2, y + 34 + NameGap)];
        }

        var radius = ordered.Count == 2 ? 78 : 72;
        // Distance between two neighboring centers on the circle: a disc (diameter) takes 60 % of it, the rest leaves some air
        // between two neighboring nodes (8 nodes or more).
        var spacing = 2 * radius * Math.Sin(Math.PI / ordered.Count);
        var size = Math.Clamp(spacing * 0.3, 10, 28);
        // First node at 150° (bottom left, screen coordinates: y downward), the following ones clockwise.
        var first = ordered.Count == 2 ? Math.PI : 5 * Math.PI / 6;
        var big = size * 1.2;
        var angles = ordered.Select((name, i) => (Name: name, Angle: first + 2 * Math.PI * i / ordered.Count)).ToList();

        // Framing: discs, halo and names included, centered in the coordinate space. It is computed as if every node were that of the page
        // (enlarged size everywhere): the framing, and so each node's place, does not change from one page to another. Names keep their size
        // (they follow the map width, not this scale): the scale of the discs and the circle goes down step by step until everything fits.
        for (var scale = 1.0;; scale -= 0.02)
        {
            var spots = angles.Select(a => Place(a.Name, a.Angle, radius * scale, (a.Name == current ? big : size) * scale, big * scale, a.Name == current)).ToList();
            var boxes = spots.SelectMany(s => new[] { (s.X - big * scale - Halo, s.Y - big * scale - Halo, s.X + big * scale + Halo, s.Y + big * scale + Halo), NameBox(s) })
                .ToList();
            var (minX, minY) = (boxes.Min(b => b.Item1), boxes.Min(b => b.Item2));
            var (maxX, maxY) = (boxes.Max(b => b.Item3), boxes.Max(b => b.Item4));
            if ((maxX - minX > MapWidth - 8 || maxY - minY > MapHeight - 8) && scale > 0.3)
                continue;

            var (offsetX, offsetY) = ((MapWidth - (maxX - minX)) / 2 - minX, (MapHeight - (maxY - minY)) / 2 - minY);
            return spots.Select(s => s with
            {
                X = Math.Round(offsetX + s.X, 1), Y = Math.Round(offsetY + s.Y, 1), Radius = Math.Round(s.Radius, 1),
                NameX = Math.Round(offsetX + s.NameX, 1), NameY = Math.Round(offsetY + s.NameY, 1)
            }).ToList();
        }
    }

    /// <summary>
    ///     Node on the circle (circle center at the origin): its name is anchored outside the enlarged disc, in the direction of the node
    ///     as seen from the center; it runs outward from there, or is centered there when the node is almost vertical or horizontal
    ///     from the center.
    /// </summary>
    private static ClusterSpot Place(string name, double angle, double ring, double radius, double big, bool current)
    {
        var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
        var (x, y) = (ring * cos, ring * sin);
        return new ClusterSpot(name, x, y, radius, current, x + cos * (big + NameGap), y + sin * (big + NameGap), Side(cos), Side(sin));
    }

    /// <summary>
    ///     Room taken by a name (left, top, right, bottom) from its anchor point and direction, at the width of the name (at least
    ///     <see cref="NameWidth" />): the framing tightens the circle so that a long name is never clipped.
    /// </summary>
    public static (double Left, double Top, double Right, double Bottom) NameBox(ClusterSpot spot)
    {
        var width = Math.Max(NameWidth, spot.Name.Length * NameCharWidth);
        var left = spot.NameSide switch { 1 => spot.NameX, -1 => spot.NameX - width, _ => spot.NameX - width / 2 };
        var top = spot.NameRise switch { 1 => spot.NameY, -1 => spot.NameY - NameHeight, _ => spot.NameY - NameHeight / 2 };
        return (left, top, left + width, top + NameHeight);
    }

    /// <summary>Direction of the name on an axis: outward beyond 22.5° from the axis, centered otherwise.</summary>
    private static int Side(double component) => component switch
    {
        > 0.38 => 1,
        < -0.38 => -1,
        _ => 0
    };

    /// <summary>Links of the map: every pair up to 4 nodes (corosync connects them all), the ring beyond that (readable).</summary>
    public static IReadOnlyList<(int From, int To)> ClusterLinks(int count)
    {
        if (count < 2)
            return [];
        if (count == 2)
            return [(0, 1)];
        if (count <= 4)
            return [.. Enumerable.Range(0, count).SelectMany(i => Enumerable.Range(i + 1, count - i - 1).Select(j => (i, j)))];
        return [.. Enumerable.Range(0, count).Select(i => (i, (i + 1) % count))];
    }

    /// <summary>Certificate that expires first (null if no expiry date was read).</summary>
    public static NodeCertificateDto? NearestExpiry(IEnumerable<NodeCertificateDto> certificates) =>
        certificates.Where(c => c.DaysLeft is not null).OrderBy(c => c.DaysLeft).FirstOrDefault();

    /// <summary>Short name of a disk: "/dev/nvme0n1" → "nvme0n1".</summary>
    public static string ShortDevice(string devPath) =>
        devPath.StartsWith("/dev/", StringComparison.Ordinal) ? devPath[5..] : devPath;

    /// <summary>SVG coordinate (invariant culture: the French decimal comma would break the drawing).</summary>
    public static string Svg(double value) => InvariantNumber.Hundredths(value);

    /// <summary>
    ///     Most CPU-loaded VMs (vCPUs at their highest over the period of the maxima, otherwise the current value), heaviest first; each
    ///     one's bar shows the share of its allocated vCPUs ("7.9 / 8 vCPU"). Templates and VMs with no load excluded.
    /// </summary>
    public static IReadOnlyList<(GuestSummary Guest, double Value, double Ratio)> TopCpu(IEnumerable<GuestSummary> guests, int count) =>
        Top(guests, g => (g.CpuPeak ?? g.CpuUsage) * g.CpuCores, g => g.CpuCores, count);

    /// <summary>Most RAM-loaded VMs (bytes at their highest over the period of the maxima, otherwise the current value), like <see cref="TopCpu" />.</summary>
    public static IReadOnlyList<(GuestSummary Guest, double Value, double Ratio)> TopRam(IEnumerable<GuestSummary> guests, int count) =>
        Top(guests, g => g.MemPeak is { } peak ? peak * g.MemTotal : g.MemUsed, g => g.MemTotal, count);

    /// <summary>Ranking by <paramref name="value" />; the bar: the share of what is allocated to the VM (<paramref name="allocated" />).</summary>
    private static IReadOnlyList<(GuestSummary Guest, double Value, double Ratio)> Top(IEnumerable<GuestSummary> guests, Func<GuestSummary, double> value,
        Func<GuestSummary, double> allocated, int count) =>
    [
        .. guests.Where(g => !g.IsTemplate).Select(g => (Guest: g, Value: value(g))).Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value).ThenBy(x => x.Guest.VmId).Take(count)
            .Select(x => (x.Guest, x.Value, allocated(x.Guest) is > 0 and var total ? Math.Clamp(x.Value / total, 0, 1) : 0))
    ];

    /// <summary>Natural sort key: each run of digits padded to 10 digits (pve-node-2 before pve-node-11), case-insensitive.</summary>
    private static string NaturalKey(string name) =>
        DigitsRegex().Replace(name.ToLowerInvariant(), m => m.Value.PadLeft(10, '0'));

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsRegex();
}
