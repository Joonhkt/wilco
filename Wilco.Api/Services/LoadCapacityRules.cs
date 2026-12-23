using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Mcp;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>What the capacity of a datacenter reads: series already read by the report (node and guest RRD), hardware, Ceph, settings.</summary>
internal sealed record LoadCapacityInput(IReadOnlyList<PeakNode> Nodes, IReadOnlyList<PeakGuest> Guests, IReadOnlyList<NodePeak> Peaks,
    IReadOnlyDictionary<string, NodeHardwareSpecs?> Specs, LoadCephDto Ceph, LoadTraceDto Trace, TimeZoneInfo Zone, LoadCapacityThresholds Thresholds, DateTimeOffset? ReadAt = null,
    IReadOnlyList<StorageSummary>? Storages = null, bool NodeFiltered = false);

/// <summary>Facts of a node reused by the limiting factors and the indicators (shares in %, swap in bytes).</summary>
internal sealed record LoadNodeFacts(string Node, double? ThreadsPercent, double? PsiP95, double? RamAllocatedPercent, double? RamP95, double? SwapPeak,
    double? IowaitP95, double? PowerPercent = null, LoadTraceDto? PowerTrace = null);

/// <summary>
///     Load report in terms of capacity (pure core, no I/O): fill by host and cluster, verdicts, projection, N-1, simultaneous
///     load. VMs (groups, builds, saturation) are in <see cref="LoadCapacityVmRules" />, the limiting factors in
///     <see cref="LoadLimitRules" />.
/// </summary>
internal static class LoadCapacityRules
{
    /// <summary>A 30-day month, unit of the projection and of the hours per month.</summary>
    internal const double MonthSeconds = 30 * 86400d;

    public static LoadCapacityDto Build(LoadCapacityInput input)
    {
        var t = input.Thresholds;
        var groups = new LoadVmGroups(t.DevPatterns, t.CiPatterns);
        var step = input.Trace.StepSeconds;
        var hosts = input.Nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => Host(n, input, t)).ToList();
        var axes = ClusterAxes(input, t);
        // Node filter: the N-1 of a subset of the cluster would be wrong (tile missing, "fits" on two nodes only): not computed.
        var n1 = input.NodeFiltered ? null : N1(input.Nodes, input.Guests, input.Trace);
        var concurrency = new List<LoadConcurrencyDto>
        {
            Concurrency(null, input.Guests, input.Nodes, ClusterCores(input.Nodes, input.Specs), t, input.Zone, input.Trace)
        };
        concurrency.AddRange(input.Nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => Concurrency(n.Name, [.. input.Guests.Where(g => g.Node == n.Name)],
            [n], PhysicalCores(input.Specs.GetValueOrDefault(n.Name)), t, input.Zone, input.Trace)));
        var saturated = LoadCapacityVmRules.Saturated(input.Guests, groups, t, step);
        var power = LoadPowerRules.Build(input.Nodes.Select(n => n.Name), input.Specs, input.ReadAt);
        var facts = input.Nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => Facts(n, input, concurrency, hosts, power)).ToList();
        var (verdict, text) = Verdict(axes);
        return new LoadCapacityDto
        {
            N1NodeFiltered = input.NodeFiltered, Thresholds = t, Axes = axes, Verdict = verdict, VerdictText = text, Hosts = hosts, N1 = n1,
            CpuSplit = LoadCapacityVmRules.Split(input.Nodes, input.Guests, input.Specs, groups, input.Trace with { Sources = [LoadSource.GuestRrd, LoadSource.Hardware] }),
            Concurrency = concurrency, Builds = LoadCapacityVmRules.Builds(input.Guests, groups, t, step, input.Zone, input.Trace with { Sources = [LoadSource.GuestRrd, LoadSource.Setting] }),
            SaturatedVms = saturated, Limits = LoadLimitRules.Limits(facts, saturated, n1, t, input.Trace, input.Ceph), Power = power, Contention = LoadContentionRules.Build(input.Nodes, input.Guests, t, input.Trace),
            Health = LoadLimitRules.Health(facts, n1, input.Specs, t), Caveats = Caveats(input.Trace.Cf)
        };
    }

    // --- Remplissage ---

    /// <summary>Sum, at each step, of the used shares and capacities of the nodes, then the share (%); a step without capacity is discarded.</summary>
    internal static IReadOnlyList<(long Time, double Value)> Ratio(IEnumerable<IReadOnlyList<RrdRow>> nodes, Func<RrdRow, (double Used, double Total)?> pick)
    {
        var sums = new SortedDictionary<long, (double Used, double Total)>();
        foreach (var row in nodes.SelectMany(r => r))
        {
            if (pick(row) is not { Total: > 0 } p)
                continue;
            var s = sums.GetValueOrDefault(row.Time);
            sums[row.Time] = (s.Used + p.Used, s.Total + p.Total);
        }

        return [.. sums.Where(p => p.Value.Total > 0).Select(p => (p.Key, p.Value.Used / p.Value.Total * 100))];
    }

    /// <summary>Smallest number of points of the previous period from which to draw a p95.</summary>
    internal const int MinPreviousPoints = 5;

    /// <summary>
    ///     Delta with the previous period: p95 of the previous period, read on the same nodes, subtracted from that of the tile (CPU, RAM, IOwait;
    ///     never storage, which is the current reading). Nothing without a previous period or with too few points.
    /// </summary>
    internal static LoadCapacityDto WithDeltas(LoadCapacityDto capacity, IReadOnlyList<PeakNode>? previous)
    {
        if (previous is not { Count: > 0 })
            return capacity;
        var rows = previous.Select(n => n.Rows).ToList();
        LoadFillDto Apply(LoadFillDto fill)
        {
            var pick = fill.Axis switch { LoadAxis.Cpu => (Func<RrdRow, (double, double)?>)Cpu, LoadAxis.Ram => Ram, LoadAxis.Iowait => Io, _ => null };
            if (pick is null || fill.P95 is not { } now)
                return fill;
            var points = Ratio(rows, pick);
            return points.Count < MinPreviousPoints ? fill : fill with { DeltaPoints = now - McpMetricsRules.Percentile(points.Select(p => p.Value), 0.95) };
        }

        return capacity with { Axes = [.. capacity.Axes.Select(Apply)] };
    }

    internal static (double, double)? Cpu(RrdRow r) => r["cpu"] is { } c && r["maxcpu"] is { } m ? (c * m, m) : null;

    /// <summary>
    ///     Used RAM against total RAM; the ZFS ARC (<c>arcsize</c>, when the RRD gives it) is counted in the node's used RAM but
    ///     is freed under pressure: it is removed, and shown separately in memory.
    /// </summary>
    internal static (double, double)? Ram(RrdRow r) =>
        r["memused"] is { } u && r["memtotal"] is { } m ? (r["arcsize"] is { } arc and > 0 ? Math.Max(0, u - arc) : u, m) : null;
    internal static (double, double)? Root(RrdRow r) => r["rootused"] is { } u && r["roottotal"] is { } m ? (u, m) : null;

    /// <summary>IOwait: average of the nodes at the same step (each node counts for 1).</summary>
    internal static (double, double)? Io(RrdRow r) => r["iowait"] is { } w ? (w, 1) : null;

    /// <summary>Fill of an axis: average, p95, peak, last point, verdict, projection and quantity missing below the targeted fill.</summary>
    internal static LoadFillDto Fill(LoadAxis axis, IReadOnlyList<(long Time, double Value)> points, double? total, LoadCapacityThresholds t, LoadTraceDto trace)
    {
        var io = axis == LoadAxis.Iowait;
        if (points.Count == 0)
        {
            return new LoadFillDto
            {
                Axis = axis, Total = io ? null : total, VerdictText = Messages.Load_Capacity_NoData, ProjectionText = io ? "" : Trend(axis, null), Trace = trace
            };
        }

        var values = points.Select(p => p.Value).ToList();
        var p95 = McpMetricsRules.Percentile(values, 0.95);
        var shortOf = p95 > LoadCapacityTopDisplay.Threshold(axis, t);
        var used = io || total is not > 0 ? (double?)null : total.Value * p95 / 100;
        var months = io ? null : MonthsToFull(points, t.TrendDays);
        var last = values[^1];
        return new LoadFillDto
        {
            Axis = axis, Average = values.Average(), P95 = p95, Max = values.Max(), Last = values[^1], Used = used, Total = io ? null : total,
            Verdict = shortOf ? LoadVerdict.Short : LoadVerdict.Enough, VerdictText = VerdictText(axis, shortOf), MonthsToFull = months,
            ProjectionText = io ? "" : Trend(axis, AlreadyFull(points) ? 0 : months), Missing = used is { } u && total is { } tot ? Missing(u, tot, t.TargetPercent) : null,
            Points = [.. points.Select(p => new LoadPointDto { Time = DateTimeOffset.FromUnixTimeSeconds(p.Time), Value = p.Value })], Trace = trace
        };
    }

    /// <summary>
    ///     "Already full": p95 of the last 10 % of the period (at least 3 points) at 100 % or more, whatever the trend; an isolated peak
    ///     is not enough.
    /// </summary>
    internal static bool AlreadyFull(IReadOnlyList<(long Time, double Value)> points)
    {
        var tail = points.Skip(points.Count - Math.Max(3, (int)Math.Ceiling(points.Count / 10d))).Select(p => p.Value).ToList();
        return tail.Count >= 3 && McpMetricsRules.Percentile(tail, 0.95) >= 100;
    }

    /// <summary>Quantity to add for <paramref name="used" /> to go back below <paramref name="targetPercent" />; null if it already is.</summary>
    internal static double? Missing(double used, double total, double targetPercent)
    {
        if (targetPercent <= 0)
            return null;
        var missing = used / (targetPercent / 100) - total;
        return missing > 0 ? missing : null;
    }

    /// <summary>
    ///     Months before 100 % by simple linear regression over the period; null ("trend unknown") below 3 points, below
    ///     <paramref name="minDays" /> of history or if the slope is not positive; 0 if the line is already at 100 %.
    /// </summary>
    internal static double? MonthsToFull(IReadOnlyList<(long Time, double Value)> points, int minDays)
    {
        if (points.Count < 3 || points[^1].Time - points[0].Time < minDays * 86400L)
            return null;
        var meanX = points.Average(p => (double)p.Time);
        var meanY = points.Average(p => p.Value);
        var sxy = points.Sum(p => (p.Time - meanX) * (p.Value - meanY));
        var sxx = points.Sum(p => (p.Time - meanX) * (p.Time - meanX));
        if (sxx <= 0 || sxy <= 0)
            return null;
        var slope = sxy / sxx;
        var now = meanY + slope * (points[^1].Time - meanX);
        return now >= 100 ? 0 : (100 - now) / slope / MonthSeconds;
    }

    private static string AxisName(LoadAxis axis) => axis switch
    {
        LoadAxis.Cpu => Messages.Load_Axis_Cpu,
        LoadAxis.Ram => Messages.Load_Axis_Ram,
        _ => Messages.Load_Axis_Storage
    };

    private static string AxisTitle(LoadAxis axis) => axis == LoadAxis.Storage ? Messages.Load_Axis_Disks : AxisName(axis);

    private static string VerdictText(LoadAxis axis, bool shortOf) => axis == LoadAxis.Iowait
        ? shortOf ? Messages.Load_Capacity_IowaitSlow : Messages.Load_Capacity_IowaitNormal
        : F(shortOf ? Messages.Load_Capacity_Short : Messages.Load_Capacity_Enough, AxisName(axis));

    private static string Trend(LoadAxis axis, double? months) => months is 0
        ? F(Messages.Load_Capacity_AlreadyFull, AxisTitle(axis))
        : months is { } m
        ? F(Messages.Load_Capacity_Full, AxisTitle(axis), Math.Max(1, Math.Round(m)))
        : F(Messages.Load_Capacity_TrendUnknown, AxisTitle(axis));

    /// <summary>Verdict of a set of axes: the first one that is short, otherwise "Enough capacity", without measure "No measurement".</summary>
    internal static (LoadVerdict Verdict, string Text) Verdict(IReadOnlyList<LoadFillDto> axes)
    {
        if (axes.FirstOrDefault(a => a.Verdict == LoadVerdict.Short) is { } first)
            return (LoadVerdict.Short, first.VerdictText);
        return axes.Any(a => a.Verdict == LoadVerdict.Enough) ? (LoadVerdict.Enough, Messages.Load_Capacity_AllEnough) : (LoadVerdict.Unknown, Messages.Load_Capacity_NoData);
    }

    private static double? Last(IReadOnlyList<RrdRow> rows, string field) => rows.Select(r => r[field]).LastOrDefault(v => v is not null);

    private static LoadCapacityHostDto Host(PeakNode node, LoadCapacityInput input, LoadCapacityThresholds t)
    {
        var trace = input.Trace;
        IReadOnlyList<IReadOnlyList<RrdRow>> rows = [node.Rows];
        var axes = new List<LoadFillDto>
        {
            Fill(LoadAxis.Cpu, Ratio(rows, Cpu), Last(node.Rows, "maxcpu"), t, trace),
            Fill(LoadAxis.Ram, Ratio(rows, Ram), Last(node.Rows, "memtotal"), t, trace),
            input.Ceph.Hosts.FirstOrDefault(h => h.Name == node.Name && h.Total > 0) is { } osd
                ? CephFill(osd.Used, osd.Total, input.Ceph.ReadAt, t, trace)
                : StorageFill([.. VmStorages(input.Storages).Where(s => s.Node == node.Name)], rows, Last(node.Rows, "roottotal"), input, t),
            Fill(LoadAxis.Iowait, Ratio(rows, Io), null, t, trace)
        };
        var (verdict, text) = Verdict(axes);
        return new LoadCapacityHostDto { Node = node.Name, Axes = axes, Verdict = verdict, VerdictText = text };
    }

    /// <summary>
    ///     Storages holding VMs (disks or containers, active, excluding Ceph which has its own computation); null if the inventory was not read.
    ///     A shared storage is seen by each node: it is counted once per datacenter by <see cref="StorageFill" />.
    /// </summary>
    internal static IReadOnlyList<StorageSummary> VmStorages(IReadOnlyList<StorageSummary>? storages) =>
        storages is null
            ? []
            : [.. storages.Where(s => s.Active && s.Total > 0 && s.Type is not ("rbd" or "cephfs")
                && s.Content.Split(',', StringSplitOptions.TrimEntries).Any(c => c is "images" or "rootdir"))];

    /// <summary>
    ///     Fill of the VM storages: total and used per storage, a shared storage counted once; a single point (inventory
    ///     reading), hence "trend unknown". Inventory not read: host system disk, as before; read but without VM storage: unknown.
    /// </summary>
    private static LoadFillDto StorageFill(IReadOnlyList<StorageSummary> storages, IReadOnlyList<IReadOnlyList<RrdRow>> rows, double? rootTotal,
        LoadCapacityInput input, LoadCapacityThresholds t)
    {
        if (input.Storages is null)
            return Fill(LoadAxis.Storage, Ratio(rows, Root), rootTotal, t, input.Trace);
        var at = (input.ReadAt ?? input.Trace.To ?? DateTimeOffset.UnixEpoch).ToUnixTimeSeconds();
        var distinct = storages.GroupBy(s => s.Shared ? s.Storage : s.Node + "/" + s.Storage).Select(g => g.First()).ToList();
        var trace = new LoadTraceDto { Sources = [LoadSource.Inventory], From = input.ReadAt, To = input.ReadAt };
        var total = distinct.Sum(s => (double)s.Total);
        return total > 0 ? Fill(LoadAxis.Storage, [(at, distinct.Sum(s => (double)s.Used) / total * 100)], total, t, trace) : Fill(LoadAxis.Storage, [], null, t, trace);
    }

    /// <summary>Ceph storage: a single point, at reading time (no history, hence no trend).</summary>
    private static LoadFillDto CephFill(double used, double total, DateTimeOffset? readAt, LoadCapacityThresholds t, LoadTraceDto trace)
    {
        var at = (readAt ?? trace.To ?? DateTimeOffset.UnixEpoch).ToUnixTimeSeconds();
        return Fill(LoadAxis.Storage, [(at, used / total * 100)], total, t, new LoadTraceDto { Sources = [LoadSource.Ceph], From = readAt, To = readAt });
    }

    private static List<LoadFillDto> ClusterAxes(LoadCapacityInput input, LoadCapacityThresholds t)
    {
        var nodes = input.Nodes;
        var ceph = input.Ceph;
        var trace = input.Trace;
        var rows = nodes.Select(n => n.Rows).ToList();
        double? Sum(string field) => nodes.Select(n => Last(n.Rows, field)).OfType<double>().DefaultIfEmpty().Sum() is var s && s > 0 ? s : null;
        return
        [
            Fill(LoadAxis.Cpu, Ratio(rows, Cpu), Sum("maxcpu"), t, trace),
            Fill(LoadAxis.Ram, Ratio(rows, Ram), Sum("memtotal"), t, trace),
            ceph is { Installed: true, RawTotal: > 0, RawUsed: { } rawUsed } ? CephFill(rawUsed, ceph.RawTotal.Value, ceph.ReadAt, t, trace)
                : ceph is { Installed: true, RawTotal: > 0 }
                    ? Fill(LoadAxis.Storage, [], ceph.RawTotal, t, new LoadTraceDto { Sources = [LoadSource.Ceph], From = ceph.ReadAt, To = ceph.ReadAt })
                    : StorageFill(VmStorages(input.Storages), rows, Sum("roottotal"), input, t),
            Fill(LoadAxis.Iowait, Ratio(rows, Io), null, t, trace)
        ];
    }

    // --- If a node fails ---

    /// <summary>
    ///     Loss of the biggest node (most RAM, then threads): used RAM of the hosts (peak of their sum, like the RAM gauge; at
    ///     least that of the running guests, allocated for a guest without a point read) against the RAM of the others, threads
    ///     used at p95 by the hosts against their threads. Null below two nodes.
    /// </summary>
    internal static LoadN1Dto? N1(IReadOnlyList<PeakNode> nodes, IReadOnlyList<PeakGuest> guests, LoadTraceDto trace)
    {
        var sizes = nodes.Select(n => (n.Name, Ram: Last(n.Rows, "memtotal") ?? 0, Threads: Last(n.Rows, "maxcpu") ?? 0)).ToList();
        if (sizes.Count < 2)
            return null;
        var biggest = sizes.OrderByDescending(s => s.Ram).ThenByDescending(s => s.Threads).ThenBy(s => s.Name, StringComparer.Ordinal).First();
        var threads = sizes.Sum(s => s.Threads);
        var ram = sizes.Sum(s => s.Ram);
        var threadsLeft = threads - biggest.Threads;
        var ramLeft = ram - biggest.Ram;
        var host = LoadAnalysisRules.HostSeries(nodes);
        double? cpuUsed = host.Count > 0 ? McpMetricsRules.Percentile(host.Values, 0.95) : null;
        // RAM to relocate: that of the hosts (guests, reclaimable ARC excluded, Ceph, swap), never less than that of the running guests.
        var ramAllocated = Math.Max(HostRamPeak(nodes), RunningRamUsed(guests));
        double? cpuPercent = cpuUsed is { } c && threadsLeft > 0 ? c / threadsLeft * 100 : null;
        double? ramPercent = ramLeft > 0 ? ramAllocated / ramLeft * 100 : null;
        double? cpuMissing = cpuUsed is { } cu && cu > threadsLeft ? cu - threadsLeft : null;
        double? ramMissing = ramAllocated > ramLeft ? ramAllocated - ramLeft : null;
        return new LoadN1Dto
        {
            Node = biggest.Name, Fits = cpuMissing is null && ramMissing is null, Threads = threads, ThreadsLeft = threadsLeft, CpuUsedP95 = cpuUsed,
            VcpuRunning = guests.Where(g => g.Running).Sum(g => g.VCpus), CpuPercent = cpuPercent, CpuMissing = cpuMissing, RamTotal = ram, RamLeft = ramLeft,
            RamAllocatedRunning = ramAllocated, RamPercent = ramPercent, RamMissing = ramMissing,
            Trace = trace with { Sources = [LoadSource.NodeRrd, LoadSource.Inventory] }
        };
    }

    /// <summary>
    ///     Peak of the RAM used by all the hosts (sum at each step of their <c>memused</c>, ZFS ARC removed as on the RAM gauge): what
    ///     would have to fit on the remaining nodes, the share of the failing host included; 0 without a point read.
    /// </summary>
    internal static double HostRamPeak(IReadOnlyList<PeakNode> nodes) =>
        nodes.SelectMany(n => n.Rows).Select(r => (r.Time, Used: Ram(r)?.Item1))
            .Where(p => p.Used is not null).GroupBy(p => p.Time).Select(g => g.Sum(p => p.Used!.Value)).DefaultIfEmpty().Max();

    /// <summary>
    ///     RAM used by the running guests ("VM RAM = used RAM" rule): peak of the sum of their <c>mem</c> field per step;
    ///     a running guest without a <c>mem</c> point counts for its allocated RAM.
    /// </summary>
    internal static double RunningRamUsed(IReadOnlyList<PeakGuest> guests)
    {
        var running = guests.Where(g => g.Running).ToList();
        var withMem = running.Where(g => g.Rows.Any(r => r["mem"] is not null)).ToList();
        var peak = withMem.SelectMany(g => g.Rows.Where(r => r["mem"] is not null).Select(r => (r.Time, Mem: r["mem"]!.Value)))
            .GroupBy(p => p.Time).Select(t => t.Sum(p => p.Mem)).DefaultIfEmpty().Max();
        return peak + running.Except(withMem).Sum(g => (double)g.MemAllocated);
    }

    // --- Simultaneous load ---

    /// <summary>Business hour: configured day (1 = Monday) and local hour within [start, end[.</summary>
    internal static bool IsWorkTime(long unix, LoadCapacityThresholds t, TimeZoneInfo zone)
    {
        var local = LoadAnalysisRules.Local(unix, zone);
        var day = local.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)local.DayOfWeek;
        return t.WorkDays.Contains(day) && local.Hour >= t.WorkStartHour && local.Hour < t.WorkEndHour;
    }

    /// <summary>Sum of the used vCPUs per step (24 h and business hours: peak, p95, p99) and host threads used at p95.</summary>
    internal static LoadConcurrencyDto Concurrency(string? node, IReadOnlyList<PeakGuest> guests, IReadOnlyList<PeakNode> nodes, double? cores,
        LoadCapacityThresholds t, TimeZoneInfo zone, LoadTraceDto trace)
    {
        var sum = LoadAnalysisRules.Sum(guests);
        var work = sum.Where(p => IsWorkTime(p.Key, t, zone)).Select(p => p.Value).ToList();
        var host = LoadAnalysisRules.HostSeries(nodes);
        double? hostP95 = host.Count > 0 ? McpMetricsRules.Percentile(host.Values, 0.95) : null;
        var threads = nodes.Select(n => Last(n.Rows, "maxcpu")).OfType<double>().Sum();
        return new LoadConcurrencyDto
        {
            Node = node, Threads = threads > 0 ? threads : null, Cores = cores, Peak = sum.Count > 0 ? sum.Values.Max() : 0,
            P95 = sum.Count > 0 ? McpMetricsRules.Percentile(sum.Values, 0.95) : 0, P99 = sum.Count > 0 ? McpMetricsRules.Percentile(sum.Values, 0.99) : 0,
            WorkPeak = work.Count > 0 ? work.Max() : null, WorkP95 = work.Count > 0 ? McpMetricsRules.Percentile(work, 0.95) : null,
            WorkP99 = work.Count > 0 ? McpMetricsRules.Percentile(work, 0.99) : null, HostThreadsP95 = hostP95,
            ThreadsPercent = hostP95 is { } h && threads > 0 ? h / threads * 100 : null, CoresPercent = hostP95 is { } hc && cores is > 0 ? hc / cores.Value * 100 : null,
            Trace = trace with { Sources = [LoadSource.GuestRrd, LoadSource.NodeRrd, LoadSource.Hardware] }
        };
    }

    /// <summary>Physical cores of a host (cores per socket × sockets); null without hardware read.</summary>
    internal static double? PhysicalCores(NodeHardwareSpecs? specs) => specs?.Cpu is { Cores: > 0 } cpu ? cpu.Cores * Math.Max(1, cpu.Sockets) : null;

    private static double? ClusterCores(IReadOnlyList<PeakNode> nodes, IReadOnlyDictionary<string, NodeHardwareSpecs?> specs)
    {
        var cores = nodes.Select(n => PhysicalCores(specs.GetValueOrDefault(n.Name))).ToList();
        return cores.Count > 0 && cores.All(c => c is not null) ? cores.Sum() : null;
    }

    private static LoadNodeFacts Facts(PeakNode node, LoadCapacityInput input, IReadOnlyList<LoadConcurrencyDto> concurrency, IReadOnlyList<LoadCapacityHostDto> hosts, LoadPowerDto? power)
    {
        var nodePower = power?.Nodes.FirstOrDefault(p => p.Node == node.Name);
        var psi = node.Rows.Select(r => r["pressurecpusome"]).OfType<double>().ToList();
        var memTotal = Last(node.Rows, "memtotal");
        var allocated = input.Guests.Where(g => g.Node == node.Name && g.Running).Sum(g => g.MemAllocated);
        var peak = input.Peaks.FirstOrDefault(p => p.Node == node.Name);
        var ram = hosts.FirstOrDefault(h => h.Node == node.Name)?.Axes.FirstOrDefault(a => a.Axis == LoadAxis.Ram);
        var io = node.Rows.Select(r => r["iowait"]).OfType<double>().ToList();
        return new LoadNodeFacts(node.Name, concurrency.FirstOrDefault(c => c.Node == node.Name)?.ThreadsPercent,
            psi.Count > 0 ? McpMetricsRules.Percentile(psi, 0.95) : null, memTotal is > 0 ? allocated / memTotal.Value * 100 : null, ram?.P95,
            peak?.SwapPeak ?? node.Rows.Select(r => r["swapused"]).OfType<double>().DefaultIfEmpty().Max(),
            io.Count > 0 ? McpMetricsRules.Percentile(io, 0.95) * 100 : null, nodePower is null ? null : LoadPowerRules.Percent(nodePower), nodePower?.Trace);
    }

    private static IReadOnlyList<string> Caveats(string cf) =>
        cf == "MAX"
            ? [Messages.Load_Capacity_Caveat_Step, Messages.Load_Capacity_Caveat_Migration, Messages.Load_Capacity_Caveat_Estimates, Messages.Load_Capacity_Caveat_Max]
            : [Messages.Load_Capacity_Caveat_Step, Messages.Load_Capacity_Caveat_Migration, Messages.Load_Capacity_Caveat_Estimates];
}
