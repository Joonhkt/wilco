using Entities.Models;

namespace Entities.Services;

/// <summary>Windows of the live curves: 5, 15 or 60 minutes, the longest being the one the memory keeps.</summary>
public static class LiveWindows
{
    public static IReadOnlyList<int> Allowed { get; } = [5, 15, 60];

    /// <summary>Duration kept in memory for each series: the longest window.</summary>
    public static TimeSpan Retention { get; } = TimeSpan.FromMinutes(60);

    /// <summary>Known window, null otherwise.</summary>
    public static int? Normalize(int? minutes) => minutes is { } value && Allowed.Contains(value) ? value : null;

    /// <summary>Known window read in a setting ("15"), null otherwise.</summary>
    public static int? Parse(string? text) =>
        int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? Normalize(value) : null;

    /// <summary>Retained window: that of the person, otherwise that of Settings, otherwise the shortest.</summary>
    public static int Effective(int? chosen, int? fallback) => Normalize(chosen) ?? Normalize(fallback) ?? Allowed[0];

    /// <summary>Readings of the window that ends at <paramref name="now" />, in time order.</summary>
    public static IReadOnlyList<LiveSampleDto> Cut(IEnumerable<LiveSampleDto> samples, DateTimeOffset now, int minutes)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var from = now - TimeSpan.FromMinutes(minutes);
        return [.. samples.Where(s => s.At > from && s.At <= now).OrderBy(s => s.At)];
    }
}

/// <summary>Throughputs derived from cumulative counters (bytes read, received…): nothing without a previous reading,
/// nor when the counter goes back (reboot).</summary>
public static class LiveRates
{
    public static double? PerSecond(long? previous, long? current, double seconds) =>
        previous is { } before && current is { } now && now >= before && seconds > 0 ? (now - before) / seconds : null;

    /// <summary>
    ///     Disk of a node: the sum of that of its VMs (Proxmox gives none per node). 0 without VMs; null if none has a throughput
    ///     yet (first reading).
    /// </summary>
    public static (double? Read, double? Write) NodeDisk(IEnumerable<LiveGuestPoint> guests, string node)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var on = guests.Where(g => string.Equals(g.Node, node, StringComparison.Ordinal)).Select(g => g.Measures).ToList();
        if (on.Count == 0)
            return (0, 0);
        return (Sum(on.Select(m => m.DiskRead)), Sum(on.Select(m => m.DiskWrite)));
    }

    private static double? Sum(IEnumerable<double?> values)
    {
        var known = values.OfType<double>().ToList();
        return known.Count == 0 ? null : known.Sum();
    }
}

/// <summary>
///     What a page receives from a reading (pure core): its subscriptions only. A datacenter gives its nodes and its Ceph, a node only its own
///     measurements, a VM its own; an unreachable reading goes through as is (the page says so). Nothing for the page: null.
/// </summary>
public static class LiveFilter
{
    public static LiveSampleDto? For(LiveSampleDto sample, IReadOnlyCollection<LiveTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(targets);
        var mine = targets.Where(t => string.Equals(t.DatacenterId, sample.DatacenterId, StringComparison.Ordinal)).ToList();
        if (mine.Count == 0)
            return null;
        if (!sample.Reachable)
            return sample;

        var whole = mine.Any(t => t.Kind == LiveTargetKind.Datacenter);
        var nodes = mine.Where(t => t.Kind == LiveTargetKind.Node).Select(t => t.Node).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var guests = mine.Where(t => t.Kind == LiveTargetKind.Guest).Select(t => t.VmId).OfType<int>().ToHashSet();
        var details = mine.Where(t => t.Kind == LiveTargetKind.Guest && t.Detail).Select(t => t.VmId).OfType<int>().ToHashSet();
        return sample with
        {
            // The most demanding VMs of a node, and the per-interface and per-disk series of a VM, only go to whoever asked for them.
            Nodes = [.. sample.Nodes.Where(n => whole || nodes.Contains(n.Node)).Select(n => nodes.Contains(n.Node) ? n : n with { Top = null })],
            Guests = [.. sample.Guests.Where(g => guests.Contains(g.VmId)).Select(g => details.Contains(g.VmId) ? g : g with { Nics = null, Disks = null })],
            Ceph = whole ? sample.Ceph : null
        };
    }
}

/// <summary>
///     The VMs of a node that take the most CPU and RAM, live (pure core): the reading keeps 5 of each kind, the node page
///     and its detail window rank them. Bar: the share of what is assigned to the VM.
/// </summary>
public static class LiveTops
{
    /// <summary>Number of VMs shown per list.</summary>
    public const int Count = 5;

    /// <summary>The most CPU-demanding ones (used vCPUs), without those that take none.</summary>
    public static IReadOnlyList<(LiveTopGuest Guest, double Value, double Ratio)> Cpu(IEnumerable<LiveTopGuest>? top, int count = Count) =>
        Rank(top, g => g.Cpu, g => g.Cores, count);

    /// <summary>The most RAM-demanding ones (used bytes), without those that take none.</summary>
    public static IReadOnlyList<(LiveTopGuest Guest, double Value, double Ratio)> Ram(IEnumerable<LiveTopGuest>? top, int count = Count) =>
        Rank(top, g => g.MemUsed, g => g.MemTotal, count);

    /// <summary>What the reading keeps for a node: the first <see cref="Count" /> in CPU and in RAM, combined (at most 10 VMs).</summary>
    public static IReadOnlyList<LiveTopGuest> Keep(IEnumerable<LiveTopGuest> running) =>
    [
        .. Cpu(running).Select(t => t.Guest).Concat(Ram(running).Select(t => t.Guest)).DistinctBy(g => g.VmId)
    ];

    /// <summary>
    ///     List of the last reachable reading that has this node; null without a reading (the page then keeps its figures) or when the datacenter
    ///     no longer answers (nothing current to say).
    /// </summary>
    public static IReadOnlyList<LiveTopGuest>? Latest(IReadOnlyList<LiveSampleDto> samples, string node)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0 || !samples[^1].Reachable)
            return null;
        return samples[^1].Nodes.FirstOrDefault(n => n.Node == node)?.Top;
    }

    private static IReadOnlyList<(LiveTopGuest Guest, double Value, double Ratio)> Rank(IEnumerable<LiveTopGuest>? top, Func<LiveTopGuest, double> value,
        Func<LiveTopGuest, double> allocated, int count) =>
    [
        .. (top ?? []).Select(g => (Guest: g, Value: value(g))).Where(x => x.Value > 0)
            .OrderByDescending(x => x.Value).ThenBy(x => x.Guest.VmId).Take(count)
            .Select(x => (x.Guest, x.Value, allocated(x.Guest) is > 0 and var total ? Math.Clamp(x.Value / total, 0, 1) : 0))
    ];
}

/// <summary>
///     In-memory history of a datacenter: its readings of the last 60 minutes at most (<see cref="LiveWindows.Retention" />), each
///     series only being in it as long as it is read. Not shared between threads: the caller protects it.
/// </summary>
public sealed class LiveHistory
{
    private readonly Queue<LiveSampleDto> _Samples = new();

    public int Count => _Samples.Count;

    /// <summary>Adds a reading and forgets those that fall out of the memory.</summary>
    public void Add(LiveSampleDto sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        _Samples.Enqueue(sample);
        Trim(sample.At);
    }

    /// <summary>Forgets the readings older than the memory, at <paramref name="now" />.</summary>
    public void Trim(DateTimeOffset now)
    {
        while (_Samples.TryPeek(out var oldest) && oldest.At <= now - LiveWindows.Retention)
            _Samples.Dequeue();
    }

    /// <summary>Readings kept for these subscriptions, from the oldest to the most recent; those that have nothing for them are discarded.</summary>
    public IReadOnlyList<LiveSampleDto> For(IReadOnlyCollection<LiveTarget> targets) =>
        [.. _Samples.Select(s => LiveFilter.For(s, targets)).OfType<LiveSampleDto>().Where(s => !s.Reachable || s.Nodes.Count > 0 || s.Guests.Count > 0 || s.Ceph is not null)];
}
