using Entities.Models;

namespace Entities.Services;

/// <summary>A pool or a disk of a node, as the live curves follow it.</summary>
public readonly record struct LiveStorageKey(string Node, string Name, LiveStorageKind Kind)
{
    /// <summary>Title of a curve: the name alone for a node, "node · name" for a datacenter.</summary>
    public string Title(bool withNode) => withNode ? $"{Node} · {Name}" : Name;
}

/// <summary>
///     Curves of non-Ceph storage (read by SSH on the nodes), pure core: the pools and disks seen in the readings, their series, and
///     the total of the node or of the datacenter for the tile. An unreachable reading, or one without this element, gives a hole.
/// </summary>
public static class LiveStoragePlot
{
    /// <summary>
    ///     Pools and disks seen in the readings (of one node, or of all), pools before disks then by name; empty without a reading. The name
    ///     of a node first: that of the datacenter sorts them by node.
    /// </summary>
    public static IReadOnlyList<LiveStorageKey> Keys(IEnumerable<LiveSampleDto> samples, string? node = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return
        [
            .. samples.Where(s => s.Reachable).SelectMany(s => s.Nodes.Where(n => node is null || n.Node == node)
                    .SelectMany(n => (n.Storage ?? []).Select(m => new LiveStorageKey(n.Node, m.Name, m.Kind))))
                .Distinct()
                .OrderBy(k => k.Node, StringComparer.Ordinal).ThenBy(k => k.Kind).ThenBy(k => k.Name, StringComparer.Ordinal)
        ];
    }

    /// <summary>Series of a pool or of a disk.</summary>
    public static IReadOnlyList<LivePoint> Series(IEnumerable<LiveSampleDto> samples, LiveStorageKey key, Func<LiveStorageMeasures, double?> pick)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return
        [
            .. samples.Select(s => new LivePoint(s.At, s.Reachable
                && s.Nodes.FirstOrDefault(n => n.Node == key.Node)?.Storage?.FirstOrDefault(m => m.Name == key.Name && m.Kind == key.Kind) is { } m
                    ? pick(m)
                    : null))
        ];
    }

    /// <summary>
    ///     Total of a node (or of all) at each reading: the sum of its disks, which see everything that ZFS and LVM write; its pools
    ///     only when iostat gave nothing (counting both would count twice). Hole without a reading.
    /// </summary>
    public static IReadOnlyList<LivePoint> Total(IEnumerable<LiveSampleDto> samples, Func<LiveStorageMeasures, double?> pick, string? node = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(pick);
        return [.. samples.Select(s => new LivePoint(s.At, s.Reachable ? Sum(s.Nodes.Where(n => node is null || n.Node == node), pick) : null))];
    }

    /// <summary>
    ///     No reading: the node (or a node) answers without iostat, and nothing else is read for its disks. Said by the tooltip
    ///     "iostat missing on the node"; false when there are measurements or when the last reading is unreachable.
    /// </summary>
    public static IReadOnlyList<string> MissingIostat(IReadOnlyList<LiveSampleDto> samples, string? node = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return samples.Count == 0 || !samples[^1].Reachable
            ? []
            : [.. samples[^1].Nodes.Where(n => (node is null || n.Node == node) && n.IostatMissing).Select(n => n.Node).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Nodes without iostat that the script tried to equip without success, with the reason; says "sysstat could not be
    ///     installed" rather than "iostat missing". Same conditions as <see cref="MissingIostat" />.
    /// </summary>
    public static IReadOnlyList<string> IostatFailures(IReadOnlyList<LiveSampleDto> samples, string? node = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return samples.Count == 0 || !samples[^1].Reachable
            ? []
            : [.. samples[^1].Nodes.Where(n => (node is null || n.Node == node) && n.IostatMissing && !string.IsNullOrWhiteSpace(n.IostatError))
                .OrderBy(n => n.Node, StringComparer.Ordinal).Select(n => $"{n.Node} ({n.IostatError})")];
    }

    private static double? Sum(IEnumerable<LiveNodePoint> nodes, Func<LiveStorageMeasures, double?> pick)
    {
        double? total = null;
        foreach (var n in nodes)
        {
            var items = n.Storage ?? [];
            var disks = items.Where(m => m.Kind == LiveStorageKind.Disk).ToList();
            foreach (var value in (disks.Count > 0 ? disks : items).Select(pick).OfType<double>())
                total = (total ?? 0) + value;
        }

        return total;
    }
}
