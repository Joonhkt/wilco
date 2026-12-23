using Wilco.Connecteur.Proxmox;
using System.Globalization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>Load that designates the VM to move from a saturated node.</summary>
internal enum NodeLoadKind
{
    Cpu,
    Ram
}

/// <summary>What the tests of an entry node say when no URL of the datacenter answers.</summary>
internal enum MuteVerdict
{
    /// <summary>IPMI says it is off: "Power on".</summary>
    PoweredOff,

    /// <summary>It answers ping but the API port is closed: pveproxy is stopped.</summary>
    ProxyDown,

    /// <summary>The API port is open but the API does not answer.</summary>
    PortOpen,

    /// <summary>On according to IPMI, but silent on the network: frozen.</summary>
    Frozen,

    /// <summary>Neither ping nor port, and no IPMI reading: off, network cut or firewall.</summary>
    Silent
}

/// <summary>Pure core of the "node" actions of Health: majority time zone, hungriest VM, entry URL to remove or promote.</summary>
internal static class NodeFixRules
{
    /// <summary>Most widespread time zone (on a tie, the first in alphabetical order); null without a node.</summary>
    public static string? MajorityTimezone(IReadOnlyDictionary<string, string> byNode)
    {
        ArgumentNullException.ThrowIfNull(byNode);
        return byNode.Values.GroupBy(z => z, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>Time zones tied for first (at least two), in alphabetical order; empty without a tie.</summary>
    public static IReadOnlyList<string> TiedTimezones(IReadOnlyDictionary<string, string> byNode)
    {
        ArgumentNullException.ThrowIfNull(byNode);
        var groups = byNode.Values.GroupBy(z => z, StringComparer.Ordinal).ToList();
        var top = groups.Count == 0 ? 0 : groups.Max(g => g.Count());
        var tied = groups.Where(g => g.Count() == top).Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        return tied.Count > 1 ? tied : [];
    }

    /// <summary>Target time zone: the one chosen in the window if it is still tied for first, otherwise the most widespread; null if the choice no longer applies.</summary>
    public static string? TargetTimezone(IReadOnlyDictionary<string, string> byNode, string? chosen, out bool stale)
    {
        var tied = TiedTimezones(byNode);
        stale = !string.IsNullOrEmpty(chosen) && !tied.Contains(chosen, StringComparer.Ordinal);
        return !stale && !string.IsNullOrEmpty(chosen) ? chosen : MajorityTimezone(byNode);
    }

    /// <summary>Nodes whose time zone is not <paramref name="timezone" />, in alphabetical order.</summary>
    public static IReadOnlyList<string> NodesToAlign(IReadOnlyDictionary<string, string> byNode, string timezone)
    {
        ArgumentNullException.ThrowIfNull(byNode);
        return [.. byNode.Where(n => !string.Equals(n.Value, timezone, StringComparison.Ordinal)).Select(n => n.Key).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Target of a migration launched by Health, always live: the node advised by the plan, unless it has a processor of another model
    ///     for a running "host" VM (cold only, the VM page says so); null: no node is suitable live.
    /// </summary>
    public static MigrationCandidate? HotTarget(MigrationPlanDto plan) => plan.Candidates.FirstOrDefault(c => c is { Recommended: true, CpuDiffers: false });

    /// <summary>The only advised node requires a cold migration (processor of another model): the reason to give, not "no room".</summary>
    public static bool ColdOnly(MigrationPlanDto plan) => plan.Candidates.Any(c => c is { Recommended: true, CpuDiffers: true });

    /// <summary>
    ///     Hungriest running VM of the node (neither template, nor locked): CPU = load x cores, RAM = used memory; null if there is none.
    /// </summary>
    public static GuestSummary? Heaviest(IEnumerable<GuestSummary> guests, string node, NodeLoadKind kind) => ByLoad(guests, node, kind) is [var first, ..] ? first : null;

    /// <summary>
    ///     Running VMs of the node (neither template, nor locked), hungriest first: if the first one has no room anywhere, Health tries
    ///     the following ones ("No node has room" no longer leaves the point without an action).
    /// </summary>
    public static IReadOnlyList<GuestSummary> ByLoad(IEnumerable<GuestSummary> guests, string node, NodeLoadKind kind)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g.Node == node && g.IsRunning && !g.IsTemplate && string.IsNullOrEmpty(g.Lock))
            .OrderByDescending(g => kind == NodeLoadKind.Ram ? g.MemUsed : g.CpuUsage * Math.Max(1, g.CpuCores)).ThenBy(g => g.VmId)];
    }

    /// <summary>
    ///     Running VM of the node (neither template, nor locked) that consumed the most at time <paramref name="time" /> (Unix seconds): the
    ///     nearest reading of its series (busy vCPUs or RAM bytes, "24 h" history), at most <paramref name="windowSeconds" />
    ///     from that time; without a reading or at zero, the VM is discarded; null if none is left (the caller then falls back to <see cref="Heaviest" />).
    /// </summary>
    public static GuestSummary? HeaviestAt(IEnumerable<(GuestSummary Guest, IReadOnlyList<UsageSample>? Series)> guests, string node, long time, long windowSeconds)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var best = guests.Where(g => g.Guest.Node == node && g.Guest.IsRunning && !g.Guest.IsTemplate && string.IsNullOrEmpty(g.Guest.Lock))
            .Select(g => (g.Guest, Used: (g.Series ?? []).Where(x => x.Used is > 0 && Math.Abs(x.Time - time) <= windowSeconds)
                .OrderBy(x => Math.Abs(x.Time - time)).Select(x => x.Used).FirstOrDefault() ?? 0))
            .Where(g => g.Used > 0).OrderByDescending(g => g.Used).ThenBy(g => g.Guest.VmId).FirstOrDefault();
        return best.Guest;
    }

    /// <summary>
    ///     VM that reads and writes the most (diskread + diskwrite, bytes per second) on average over the last <paramref name="lastPoints" />
    ///     points of its history; unreadable history or zero rate: discarded; null if none is left.
    /// </summary>
    public static (GuestSummary Guest, double BytesPerSecond)? HeaviestIo(IEnumerable<(GuestSummary Guest, IReadOnlyList<RrdPoint>? Points)> guests, int lastPoints)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var best = guests.Select(g => (g.Guest, Rate: g.Points is null ? 0
                : g.Points.Where(p => p.DiskRead is not null || p.DiskWrite is not null).OrderBy(p => p.Time).TakeLast(Math.Max(1, lastPoints))
                    .Select(p => (p.DiskRead ?? 0) + (p.DiskWrite ?? 0)).DefaultIfEmpty(0).Average()))
            .Where(g => g.Rate > 0).OrderByDescending(g => g.Rate).ThenBy(g => g.Guest.VmId).FirstOrDefault();
        return best.Guest is null ? null : (best.Guest, best.Rate);
    }

    /// <summary>Most loaded disk or pool (read + write, bytes per second) of a "disk-io" reading; null without a reading or rate.</summary>
    public static (string Name, double BytesPerSecond)? BusiestDisk(StorageIoReading? reading)
    {
        var best = (reading?.Items ?? []).Select(i => (i.Name, Rate: (i.ReadBytes ?? 0) + (i.WriteBytes ?? 0))).Where(i => i.Rate > 0)
            .OrderByDescending(i => i.Rate).FirstOrDefault();
        return best.Name is null ? null : (best.Name, best.Rate);
    }

    /// <summary>Rate in MB/s, one decimal.</summary>
    public static string MegaBytes(double bytesPerSecond) => (bytesPerSecond / 1_000_000).ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>List of URLs without <paramref name="url" />.</summary>
    public static IReadOnlyList<string> Without(IEnumerable<string> urls, string url) => [.. urls.Where(u => !string.Equals(u, url, StringComparison.Ordinal))];

    /// <summary>
    ///     Primary URL dead: the first backup URL that answers becomes the primary one, the old one becomes a backup. Null if the
    ///     primary answers or if none answers.
    /// </summary>
    public static (string Api, IReadOnlyList<string> Fallbacks)? Promote(string api, IReadOnlyList<string> fallbacks, IEnumerable<EntryPointProbe> probes)
    {
        ArgumentNullException.ThrowIfNull(fallbacks);
        var list = probes.ToList();
        if (list.FirstOrDefault(p => p.Index == 0) is not { Error: not null })
            return null;
        if (list.Where(p => p.Index > 0 && p.Error is null).OrderBy(p => p.Index).FirstOrDefault() is not { } alive)
            return null;
        return (alive.Url, [api, .. Without(fallbacks, alive.Url)]);
    }

    /// <summary>
    ///     Verdict on a silent entry node: <paramref name="ping" /> null if ICMP is impossible from this server;
    ///     <paramref name="power" /> <see cref="HostPowerState.Unknown" /> without a readable management card.
    /// </summary>
    public static MuteVerdict MuteVerdictOf(bool? ping, bool portOpen, HostPowerState power)
    {
        if (power == HostPowerState.Off)
            return MuteVerdict.PoweredOff;
        if (portOpen)
            return MuteVerdict.PortOpen;
        if (ping == true)
            return MuteVerdict.ProxyDown;
        return power == HostPowerState.On ? MuteVerdict.Frozen : MuteVerdict.Silent;
    }

    /// <summary>Node with a management card that the host of a URL designates (same name, or short name of a full name); null if there is none.</summary>
    public static string? CardNodeFor(string host, IEnumerable<string> nodesWithCard)
    {
        ArgumentNullException.ThrowIfNull(nodesWithCard);
        return nodesWithCard.Order(StringComparer.Ordinal).FirstOrDefault(n =>
            host.Equals(n, StringComparison.OrdinalIgnoreCase) || host.StartsWith(n + ".", StringComparison.OrdinalIgnoreCase));
    }
}
