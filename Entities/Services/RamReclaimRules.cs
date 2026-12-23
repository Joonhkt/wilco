using System.Globalization;
using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>Facts of a VM read for the analysis (config, status/current, agent), without writing anything.</summary>
/// <remarks>
///     BalloonConfig: <c>balloon</c> key of the config as is: absent = balloon active, "0" = disabled.
///     HostBytes: RAM of the VM seen by the host (<c>memhost</c> of PVE 9), null if Proxmox does not give it.
///     ActualBytes: RAM given to the guest by the balloon (<c>balloon</c> of status/current).
///     GuestTotalBytes: total RAM seen by the guest (<c>ballooninfo.total_mem</c>), null without driver.
///     GuestFreeBytes: free RAM seen by the guest (<c>ballooninfo.free_mem</c>), null without driver.
/// </remarks>
public sealed record RamReclaimFacts(int VmId, string Name, string Node, string Status, bool IsTemplate, string? Lock, string? OsType, IReadOnlyList<string> Tags,
    long MemoryMb, string? BalloonConfig, bool AgentEnabled, bool AgentAnswers, long? HostBytes, long? ActualBytes, long? GuestTotalBytes, long? GuestFreeBytes,
    bool BalloonStatsStale = false);

/// <summary>Margin kept in each VM: share of the used RAM, and a minimum in MB.</summary>
public sealed record RamReclaimMargins(int Percent, long MinMb);

/// <summary>
///     "Free host RAM", pure core: what a VM can give back (RAM seen by the host minus used inside the VM and margin),
///     why a VM is ignored, its steps, its fixed commands in the VM, and its report. Only running VMs with an active balloon, with a driver
///     and an agent that answer are touched; the assigned RAM never changes, the balloon is always given back at the end.
/// </summary>
public static class RamReclaimRules
{
    /// <summary>
    ///     Key of the kept facts of a VM: datacenter, number, node, state and lock; a VM migrated, started, stopped or locked
    ///     since is read again.
    /// </summary>
    public static string FactsKey(string datacenterId, int vmId, string node, string? status, string? lockName) =>
        string.Create(CultureInfo.InvariantCulture, $"{datacenterId}|{vmId}|{node}|{status}|{lockName}");

    /// <summary>The <paramref name="key" /> key is about this VM (forgotten after its step, whatever its node).</summary>
    public static bool FactsKeyOf(string key, string datacenterId, int vmId) =>
        key.StartsWith(string.Create(CultureInfo.InvariantCulture, $"{datacenterId}|{vmId}|"), StringComparison.Ordinal);

    /// <summary>Tag of a VM whose cache must never be dropped (balloon only).</summary>
    public const string NoCacheTag = "wilco-sans-vidage";

    /// <summary>Lowest target of a balloon, like the VM page.</summary>
    public const long FloorMb = BalloonRules.MinimumFloorMb;

    /// <summary>Drop of the cache of a Linux VM then reading of its memory (level 1 to 3, bounded): fixed command of the catalog.</summary>
    public static string DropCommand(int level) =>
        string.Create(CultureInfo.InvariantCulture, $"sync; echo {Math.Clamp(level, 1, 3)} > /proc/sys/vm/drop_caches; cat /proc/meminfo");

    /// <summary>True if the command is exactly one of the fixed commands of the tool (level 1, 2 or 3 drop followed by the reading).</summary>
    public static bool IsFixedCommand(string? command) => command is not null && Enumerable.Range(1, 3).Any(level => DropCommand(level) == command);

    /// <summary>Balloon active: key absent or different from "0".</summary>
    public static bool BalloonEnabled(string? balloonConfig) => balloonConfig?.Trim() != "0";

    /// <summary>QEMU agent enabled in the config ("1", "enabled=1,fstrim_cloned_disks=1"…).</summary>
    public static bool AgentEnabled(string? agentConfig)
    {
        var first = (agentConfig ?? "").Split(',', 2)[0].Trim();
        return first is "1" or "enabled=1";
    }

    public static bool IsWindows(string? osType) => osType is { Length: > 0 } && osType[0] == 'w';

    /// <summary>Reason to set the VM aside, in the order of the "Ignored VMs" panel; null: the VM is a candidate.</summary>
    public static RamReclaimSkip? Skip(RamReclaimFacts f)
    {
        if (f.Status != GuestStatuses.Running)
            return RamReclaimSkip.Stopped;
        if (f.IsTemplate || !string.IsNullOrEmpty(f.Lock))
            return RamReclaimSkip.TemplateOrLocked;
        if (!BalloonEnabled(f.BalloonConfig))
            return RamReclaimSkip.BalloonDisabled;
        if (!f.AgentEnabled || !f.AgentAnswers)
            return RamReclaimSkip.NoAgent;
        // Balloon that does not answer ("le ballon n'a pas répondu en 60 s"): driver absent (no ballooninfo), silent (measures
        // never or no longer updated) or inconsistent measures: ignored, never offered.
        return f.BalloonStatsStale || f.GuestTotalBytes is not > 0 || f.GuestFreeBytes is not >= 0 || f.GuestFreeBytes > f.GuestTotalBytes
            ? RamReclaimSkip.NoBalloonDriver
            : null;
    }

    /// <summary>
    ///     Silent measures of the balloon driver: Proxmox <c>ballooninfo.last_update</c> absent or zero (never sent), or older than
    ///     <paramref name="maxAgeSeconds" /> ("Free host RAM: silent balloon driver" setting). A date in the future (shifted clocks) counts as fresh.
    /// </summary>
    public static bool BalloonStatsStaleAt(long? lastUpdateUnixSeconds, DateTimeOffset now, long maxAgeSeconds) =>
        lastUpdateUnixSeconds is not > 0 || now.ToUnixTimeSeconds() - lastUpdateUnixSeconds.Value > Math.Max(0, maxAgeSeconds);

    /// <summary>
    ///     VM reading still good to serve: made less than <paramref name="seconds" /> ago ("Free host RAM: how long VM reads are
    ///     kept" setting); 0: never; a reading dated in the future (shifted clocks) is not used.
    /// </summary>
    public static bool FactsFresh(DateTimeOffset readAt, DateTimeOffset now, long seconds) =>
        seconds > 0 && now >= readAt && (now - readAt).TotalSeconds < seconds;

    /// <summary>RAM the host gives the VM: memhost if Proxmox gives it, otherwise the balloon RAM, otherwise the assigned RAM.</summary>
    public static long ProxmoxUsedBytes(RamReclaimFacts f) =>
        f.HostBytes is > 0 ? f.HostBytes.Value : f.ActualBytes is > 0 ? f.ActualBytes.Value : f.MemoryMb * ByteUnits.Mib;

    /// <summary>RAM used inside the VM according to the balloon driver (total minus free), 0 without driver.</summary>
    public static long GuestUsedBytes(RamReclaimFacts f) =>
        f is { GuestTotalBytes: { } total, GuestFreeBytes: { } free } && total > free ? total - free : 0;

    /// <summary>Margin kept: the set share of the used RAM, at least the minimum; doubled for Windows (more cautious estimate).</summary>
    public static long MarginBytes(long usedBytes, bool windows, RamReclaimMargins margins)
    {
        var margin = Math.Max(usedBytes / 100 * Math.Clamp(margins.Percent, 0, 100), Math.Max(0, margins.MinMb) * ByteUnits.Mib);
        return windows ? margin * 2 : margin;
    }

    /// <summary>Temporary balloon target (MB): used + margin, rounded up to the next MB, bounded to the floor and the assigned RAM.</summary>
    public static long TargetMb(long usedBytes, long memoryMb, bool windows, RamReclaimMargins margins)
    {
        var wanted = (Math.Max(0, usedBytes) + MarginBytes(usedBytes, windows, margins) + ByteUnits.Mib - 1) / ByteUnits.Mib;
        return Math.Clamp(wanted, Math.Min(FloorMb, memoryMb), Math.Max(memoryMb, 1));
    }

    /// <summary>What the VM can give back: RAM seen by the host minus the target, never negative.</summary>
    public static long RecoverableBytes(long proxmoxUsedBytes, long targetMb) => Math.Max(0, proxmoxUsedBytes - targetMb * ByteUnits.Mib);

    /// <summary>Method: Windows, exclusion tag or missing SSH key → balloon only; otherwise cache dropped then balloon.</summary>
    public static RamReclaimMethod Method(bool windows, bool cacheExcluded, bool cacheDropAvailable) =>
        windows || cacheExcluded || !cacheDropAvailable ? RamReclaimMethod.BalloonOnly : RamReclaimMethod.CacheThenBalloon;

    /// <summary>An analyzed VM: candidate with its reclaimable amount, or ignored with its reason (zero reclaimable).</summary>
    public static RamReclaimVmDto Analyse(RamReclaimFacts f, RamReclaimMargins margins, bool cacheDropAvailable)
    {
        var windows = IsWindows(f.OsType);
        var excluded = f.Tags.Contains(NoCacheTag, StringComparer.OrdinalIgnoreCase);
        var skip = Skip(f);
        var used = GuestUsedBytes(f);
        var proxmox = f.Status == GuestStatuses.Running ? ProxmoxUsedBytes(f) : 0;
        var target = TargetMb(used, f.MemoryMb, windows, margins);
        var recoverable = skip is null ? RecoverableBytes(proxmox, target) : 0;
        return new RamReclaimVmDto(f.VmId, f.Name, f.Node, windows, f.Status, f.MemoryMb, proxmox, used, recoverable, target,
            Method(windows, excluded, cacheDropAvailable), skip, excluded);
    }

    /// <summary>Ticked by default: candidate, with at least the reclaimable threshold (and something to give back).</summary>
    public static bool Checked(RamReclaimVmDto vm, long thresholdBytes) => vm.Skip is null && vm.RecoverableBytes > 0 && vm.RecoverableBytes >= thresholdBytes;

    /// <summary>Nodes of the analysis, most reclaimable first (then name); a node without a VM does not appear.</summary>
    public static IReadOnlyList<RamReclaimNodeDto> Nodes(IReadOnlyList<NodeSummary> nodes, IReadOnlyList<RamReclaimVmDto> vms) =>
        vms.GroupBy(v => v.Node, StringComparer.Ordinal)
            .Select(g =>
            {
                var node = nodes.FirstOrDefault(n => n.Name == g.Key);
                var running = g.Where(v => v.Status == GuestStatuses.Running).ToList();
                return new RamReclaimNodeDto(g.Key, node?.MemTotal ?? 0, node?.MemUsed ?? 0, running.Sum(v => v.ProxmoxUsedBytes),
                    running.Where(v => v.Skip is null).Sum(v => v.GuestUsedBytes), g.Sum(v => v.RecoverableBytes),
                    g.Count(v => v.Skip == RamReclaimSkip.BalloonDisabled), g.Count(v => v.Skip is null));
            })
            .OrderByDescending(n => n.RecoverableBytes).ThenBy(n => n.Node, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    ///     Share of the datacenter RAM: the displayed reclaimable amount (filtered or not) compared with the RAM of ALL the
    ///     nodes of the analysis, never of the only node chosen in the filter.
    /// </summary>
    public static double DatacenterShare(IEnumerable<RamReclaimNodeDto> allNodes, long recoverableBytes) =>
        DisplayFormat.Ratio(recoverableBytes, allNodes.Sum(n => n.TotalBytes));

    /// <summary>Steps of a VM, in order: cache (Linux), balloon inflated, balloon given back.</summary>
    public static IReadOnlyList<RamReclaimPhase> Phases(RamReclaimMethod method) =>
        method == RamReclaimMethod.CacheThenBalloon
            ? [RamReclaimPhase.Cache, RamReclaimPhase.Inflate, RamReclaimPhase.Restore]
            : [RamReclaimPhase.Inflate, RamReclaimPhase.Restore];

    /// <summary>
    ///     Order of the job steps: one round per node (the 1st VM of each node, then the 2nd…), most reclaimable first within each node,
    ///     so that the nodes progress together.
    /// </summary>
    public static IReadOnlyList<RamReclaimVmDto> Order(IEnumerable<RamReclaimVmDto> vms)
    {
        var byNode = vms.GroupBy(v => v.Node, StringComparer.Ordinal)
            .OrderByDescending(g => g.Sum(v => v.RecoverableBytes)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(v => v.RecoverableBytes).ThenBy(v => v.VmId).ToList()).ToList();
        var result = new List<RamReclaimVmDto>();
        for (var i = 0; byNode.Any(g => i < g.Count); i++)
            result.AddRange(byNode.Where(g => i < g.Count).Select(g => g[i]));
        return result;
    }

    /// <summary>RAM used according to /proc/meminfo (MemTotal − MemAvailable, in bytes); null if either is missing.</summary>
    public static long? MeminfoUsedBytes(string? meminfo)
    {
        long? total = null, available = null;
        foreach (var line in (meminfo ?? "").Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length != 2)
                continue;
            var value = parts[1].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (value.Length == 0 || !long.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
                continue;
            if (parts[0].Trim() == "MemTotal")
                total = kb * ByteUnits.Kib;
            else if (parts[0].Trim() == "MemAvailable")
                available = kb * ByteUnits.Kib;
        }

        return total is { } t && available is { } a && t >= a ? t - a : null;
    }

    /// <summary>The balloon has reached its target (RAM given to the guest at most the target).</summary>
    public static bool Reached(long? actualBytes, long targetMb) => actualBytes is { } actual && actual <= targetMb * ByteUnits.Mib;

    /// <summary>Report: nothing given back = failure; less than the set share of the forecast = partial; otherwise done.</summary>
    public static RamReclaimOutcome Outcome(long plannedBytes, long recoveredBytes, int donePercent)
    {
        if (recoveredBytes <= 0)
            return RamReclaimOutcome.Failed;
        return plannedBytes > 0 && recoveredBytes < plannedBytes / 100 * Math.Clamp(donePercent, 0, 100) ? RamReclaimOutcome.Partial : RamReclaimOutcome.Done;
    }

    /// <summary>"Free" on the RAM tile of the node: above the set threshold (GB).</summary>
    /// <summary>
    ///     Node RAM "after" stable: nothing recovered, dropped by at least half a point since "before", or measuring delay elapsed; otherwise
    ///     "measuring" (the node has not yet read its RAM again).
    /// </summary>
    public static bool NodeAfterSettled(double before, double? after, long recoveredBytes, TimeSpan elapsed, TimeSpan timeout) =>
        recoveredBytes <= 0 || elapsed >= timeout || after is { } a && before - a >= 0.005;

    public static bool ShowNodeButton(long recoverableBytes, long thresholdGb) => recoverableBytes > 0 && recoverableBytes >= thresholdGb * ByteUnits.Gib;

    /// <summary>Nodes of "?node=" of the dedicated page ("pve1,pve2"), without duplicates or empty ones; none: all nodes.</summary>
    public static IReadOnlySet<string> ParseNodes(string? query) =>
        TextRules.CommaList(query).ToHashSet(StringComparer.Ordinal);

    /// <summary>Threshold of "?seuil=" of the dedicated page, in GB (0 to 64); null: that of the settings.</summary>
    public static int? ParseThreshold(string? query) =>
        int.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out var gb) ? Math.Clamp(gb, 0, 64) : null;
}
