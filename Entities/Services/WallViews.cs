using Entities.Models;

namespace Entities.Services;

/// <summary>A client for the scope of a block: its code, its company name and its Proxmox pool in its datacenter.</summary>
public sealed record WallClient(string Code, string Name, string DatacenterId, string Pool);

/// <summary>What a wall reads, already within the perimeter of whoever watches it (or of the display link).</summary>
public sealed record WallInputs
{
    public IReadOnlyList<DatacenterHealth> Datacenters { get; init; } = [];

    /// <summary>Datacenter numbers (those of the blocks) by identifier.</summary>
    public IReadOnlyDictionary<string, int> Numbers { get; init; } = new Dictionary<string, int>();

    public IReadOnlyList<NodeSummary> Nodes { get; init; } = [];
    public IReadOnlyList<GuestSummary> Guests { get; init; } = [];

    /// <summary>Ceph installed: its used share (0 to 1) per datacenter.</summary>
    public IReadOnlyDictionary<string, double> Ceph { get; init; } = new Dictionary<string, double>();

    /// <summary>Storage: its used share (0 to 1) per datacenter, when there is no Ceph.</summary>
    public IReadOnlyDictionary<string, double> Storage { get; init; } = new Dictionary<string, double>();

    public IReadOnlyList<HealthFindingDto> Findings { get; init; } = [];

    /// <summary>Clients with an incident (names, in display order).</summary>
    public IReadOnlyList<string> IncidentClients { get; init; } = [];

    /// <summary>Lines of the In progress block for a given number of lines; null: empty block.</summary>
    public Func<int, IReadOnlyList<WallOngoingRow>>? Ongoing { get; init; }

    /// <summary>Ceph health ("HEALTH_OK", "HEALTH_WARN", "HEALTH_ERR") of the datacenters where Ceph is installed, by identifier.</summary>
    public IReadOnlyDictionary<string, string> CephHealth { get; init; } = new Dictionary<string, string>();

    /// <summary>Probes read in Gatus; null: unreadable (Gatus not configured or unreachable). Never served on a display link.</summary>
    public IReadOnlyList<GatusEndpointDto>? Probes { get; init; }

    /// <summary>Tracked Proxmox and PBS tasks (failures of the last 24 h are counted and listed), and their label.</summary>
    public IReadOnlyList<TaskDto> Tasks { get; init; } = [];

    public Func<TaskDto, string> TaskLabel { get; init; } = t => t.Type;

    /// <summary>Now (the failures of the last 24 hours).</summary>
    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Curves, disks and services read separately; null: not read (current bars, no Disk or Stopped service badge).</summary>
    public WallExtras? Extras { get; init; }

    /// <summary>Wall memory between two readings ("since", trend, "New"); null: no tracking.</summary>
    public WallTracker? Tracker { get; init; }

    /// <summary>Key of the wall in <see cref="Tracker" /> (one tracking per wall and per perimeter).</summary>
    public string TrackScope { get; init; } = "";

    /// <summary>Duration of "New" (s).</summary>
    public int NewSeconds { get; init; } = 60;

    public int Failures { get; init; }
    public int TaskCount { get; init; }
    public int PageSeconds { get; init; } = 30;
    public int WarningPercent { get; init; } = 80;
    public int CriticalPercent { get; init; } = 90;
    public int RefreshSeconds { get; init; } = 30;

    /// <summary>Known clients ("client" scope of blocks); empty: a block limited to clients finds none.</summary>
    public IReadOnlyList<WallClient> Clients { get; init; } = [];

    /// <summary>Kinds of blocks served; null: all (display link: <see cref="WallLinkRules.PublicKinds" />).</summary>
    public IReadOnlySet<WallBlockKind>? Kinds { get; init; }
}

/// <summary>Computation of a ready-to-display wall (pure core, shared by /wall and by the TV of a display link).</summary>
public static class WallViews
{
    /// <summary>
    ///     Used share of Ceph (0 to 1) per datacenter where it is installed and read: the same reading for the signed-in wall and the TV of a
    ///     display link (a datacenter card says "Ceph 54%" on both sides, not "storage" on the TV).
    /// </summary>
    public static Dictionary<string, double> CephUsage(IEnumerable<CephDatacenterDto> ceph) => ceph
        .Where(c => c.Installed && c.Capacity is { Total: > 0 })
        .GroupBy(c => c.Datacenter.Id, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => DisplayFormat.Ratio(g.First().Capacity!.Used, g.First().Capacity!.Total), StringComparer.Ordinal);

    public static WallViewDto Build(WallDto wall, WallInputs inputs) => Build(wall, inputs, Modules.ModuleCatalog.WallBlock);

    /// <summary>Same computation with the module blocks read by <paramref name="modules" /> (tests: a module that is not in the assembly).</summary>
    public static WallViewDto Build(WallDto wall, WallInputs inputs, Func<string?, Modules.ModuleWallBlock?> modules)
    {
        // A page whose blocks are all outside the served kinds (display link) disappears from the rotation. Column wall:
        // list order (column, rank); earlier grid: reading order.
        var served = wall.Blocks.Select((b, i) => (Block: b, Index: i)).Where(p => Served(p.Block, inputs, modules));
        if (wall.Pages is null)
            served = served.OrderBy(p => p.Block.Page).ThenBy(p => p.Block.Y).ThenBy(p => p.Block.X);
        var list = served.ToList();
        var used = list.Select(p => p.Block.Page).Distinct().Order().ToList();
        var blocks = list.Select(p => (Block: p.Block with { Page = used.IndexOf(p.Block.Page) }, p.Index)).ToList();
        IReadOnlyList<int>? columns = wall.Pages is { } pages
            ? [.. (used.Count == 0 ? [0] : used).Select(p => p < pages.Count ? pages[p].Columns : WallColumns.DefaultColumns)]
            : null;
        var dtos = blocks.Select(p => p.Block).ToList();
        return new WallViewDto(wall.Title, wall.ForceDark, Math.Max(5, wall.RefreshSeconds ?? inputs.RefreshSeconds), WallGrid.Rows(dtos),
            inputs.Datacenters.Count, inputs.Datacenters.Count(d => !d.Reachable),
            blocks.Select(p => Block(p.Block, inputs, modules) with
            {
                Index = p.Index, Column = p.Block.Column, Size = p.Block.Size, Collapsed = p.Block.Collapsed,
                Title = TextRules.NullIfBlank(p.Block.Title)
            }).ToList(),
            WallGrid.Pages(dtos), Math.Max(5, inputs.PageSeconds), columns);
    }

    /// <summary>
    ///     Served block: of an allowed kind (display link: <see cref="WallLinkRules.PublicKinds" />); module block: declared (module removed:
    ///     no longer served) and, on a display link, declared public.
    /// </summary>
    private static bool Served(WallBlockDto block, WallInputs inputs, Func<string?, Modules.ModuleWallBlock?> modules) =>
        (inputs.Kinds?.Contains(block.Kind) ?? true)
        && (block.Kind != WallBlockKind.Module || modules(block.Module) is { } declared && (inputs.Kinds is null || declared.Public));

    private static WallBlockView Block(WallBlockDto block, WallInputs inputs, Func<string?, Modules.ModuleWallBlock?> modules)
    {
        var view = new WallBlockView(block.Kind, block.X, block.Y, block.W, block.H, block.Page);
        switch (block.Kind)
        {
            case WallBlockKind.Datacenters:
                view = view with { Measure = block.Measure ?? WallMetric.Ram, HideDetail = block.HideDetail };
                var shown = inputs.Datacenters
                    .Where(d => block.DatacenterIds is null || block.DatacenterIds.Contains(inputs.Numbers.GetValueOrDefault(d.Datacenter.Id))).ToList();
                var hidden = block.MaxRows is { } limit && shown.Count > limit ? shown.Count - limit : 0;
                return view with
                {
                    Datacenters = (hidden > 0 ? shown.Take(block.MaxRows!.Value) : shown).Select(d => Datacenter(d, inputs, block)).ToList(),
                    HiddenDatacenters = hidden,
                    Warning = (block.WarningPercent ?? inputs.WarningPercent) / 100.0,
                    Critical = (block.CriticalPercent ?? inputs.CriticalPercent) / 100.0
                };
            case WallBlockKind.HealthAlerts:
                var scoped = ScopedFindings(block, inputs).ToList();
                var criticals = scoped.Where(f => f.Severity == HealthSeverity.Critical).ToList();
                return view with
                {
                    Criticals = criticals.Count, CriticalTitles = criticals.Take(block.MaxRows ?? 3).Select(f => f.Title).ToList(),
                    Warnings = block.CriticalOnly ? 0 : scoped.Count(f => f.Severity == HealthSeverity.Warning)
                };
            case WallBlockKind.RunningVms:
                var vms = inputs.Guests.Where(g => !g.IsTemplate && GuestInScope(block, inputs, g)).ToList();
                return view with { RunningVms = vms.Count(g => g.IsRunning), StoppedVms = block.WithStopped ? vms.Count(g => g.IsStopped) : null };
            case WallBlockKind.ClientIncidents:
                var incidents = block.Clients is { } codes
                    ? inputs.IncidentClients.Where(n => inputs.Clients.Any(c => codes.Contains(c.Code) && c.Name == n)).ToList()
                    : inputs.IncidentClients;
                return view with { Incidents = incidents.Count, IncidentClients = incidents.Take(block.MaxRows ?? 3).ToList() };
            case WallBlockKind.VmList:
                return VmList(view, block, inputs);
            case WallBlockKind.Chart:
                return Chart(view, block, inputs);
            case WallBlockKind.Ongoing:
                return view with { Ongoing = inputs.Ongoing?.Invoke(block.MaxRows ?? 4) ?? [], Failures = inputs.Failures, TaskCount = inputs.TaskCount };
            case WallBlockKind.Problems:
                return Problems(view, block, inputs);
            case WallBlockKind.ProblemCount:
                return Count(view with { Count = block.Count ?? WallCount.Problems }, block, inputs);
            case WallBlockKind.NodeRam:
            case WallBlockKind.NodeCpu:
            case WallBlockKind.NodeIoWait:
                return NodeBars(view, block, inputs);
            case WallBlockKind.NodeLoss:
                return NodeLoss(view, block, inputs);
            case WallBlockKind.FailedBackups:
                return Findings(view, block, inputs, f => f.Check is "backups-late" or "backups-missing");
            case WallBlockKind.Certificates:
                return Findings(view, block, inputs, f => f.Check?.Contains("certificate", StringComparison.Ordinal) == true);
            case WallBlockKind.CephState:
                return Ceph(view, block, inputs);
            case WallBlockKind.Probes:
                return Probes(view, block, inputs);
            case WallBlockKind.FailedTasks:
                return FailedTasks(view, block, inputs);
            case WallBlockKind.Module:
                return ModuleBlock(view with { Module = block.Module }, block, inputs, modules(block.Module));
            default:
                return view;
        }
    }

    // Datacenters of a block: the chosen ones (by number), otherwise all those of the perimeter.
    private static bool InScope(WallBlockDto block, WallInputs inputs, string datacenterId) =>
        block.DatacenterIds is null || block.DatacenterIds.Contains(inputs.Numbers.GetValueOrDefault(datacenterId));

    /// <summary>Node within the block scope: its datacenter, and its name among the chosen nodes.</summary>
    private static bool NodeInScope(WallBlockDto block, WallInputs inputs, string datacenterId, string node) =>
        InScope(block, inputs, datacenterId) && (block.Nodes is null || block.Nodes.Contains(node, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    ///     VM within the block scope: datacenter, node, one of the tags, one of the pools, one of the clients (the client's pool in its
    ///     datacenter); each empty criterion lets everything through.
    /// </summary>
    public static bool GuestInScope(WallBlockDto block, WallInputs inputs, GuestSummary guest) =>
        NodeInScope(block, inputs, guest.DatacenterId, guest.Node)
        && (block.Tags is null || guest.Tags.Any(t => block.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)))
        && (block.Pools is null || guest.Pool is { } pool && block.Pools.Contains(pool, StringComparer.Ordinal))
        && (block.Clients is null || inputs.Clients.Any(c => block.Clients.Contains(c.Code, StringComparer.Ordinal) && c.DatacenterId == guest.DatacenterId
            && c.Pool == guest.Pool));

    // Health points of the block's datacenters; "all" takes everything, like the Health page: a point of a PBS server or without a datacenter
    // carries a name that is not that of a datacenter (it was not included: 15 instead of 16).
    private static IEnumerable<HealthFindingDto> ScopedFindings(WallBlockDto block, WallInputs inputs)
    {
        if (block.DatacenterIds is null)
            return inputs.Findings;
        var names = inputs.Datacenters.Where(d => InScope(block, inputs, d.Datacenter.Id)).Select(d => d.Datacenter.Name).ToHashSet(StringComparer.Ordinal);
        return inputs.Findings.Where(f => f.DatacenterName is not null && names.Contains(f.DatacenterName));
    }

    private static WallLevel LevelOf(int count, bool critical) => count == 0 ? WallLevel.Ok : critical ? WallLevel.Critical : WallLevel.Warning;

    private static string Dc(WallInputs inputs, string id) =>
        inputs.Datacenters.FirstOrDefault(d => d.Datacenter.Id == id)?.Datacenter.Name ?? id;

    /// <summary>
    ///     Problem machines of the block, the worst first: one badge per faulty measure (CPU, RAM, Disk read by the agent), VM that should
    ///     be running and is stopped, or service read in the VM that has disappeared. Thresholds per measure: the measure's, otherwise the
    ///     block's, otherwise the one from Settings.
    /// </summary>
    public static IReadOnlyList<WallMachineView> ProblemMachines(WallBlockDto block, WallInputs inputs)
    {
        var (cpuWarning, cpuCritical) = Thresholds(block.CpuWarning, block.CpuCritical, block, inputs);
        var (ramWarning, ramCritical) = Thresholds(null, null, block, inputs);
        var (diskWarning, diskCritical) = Thresholds(block.DiskWarning, block.DiskCritical, block, inputs);
        var list = new List<WallMachineView>();
        // Monitored measures: all by default; "hide stopped ones" removes the Stopped badge.
        bool Watch(WallMeasure measure) => (block.Measures is null || block.Measures.Contains(measure)) && !(block.HideStopped && measure == WallMeasure.Stopped);
        foreach (var guest in inputs.Guests.Where(g => !g.IsTemplate && GuestInScope(block, inputs, g)))
        {
            var pills = new List<WallPill>();
            var key = WallExtras.GuestKey(guest.DatacenterId, guest.VmId);
            if (guest.IsRunning)
            {
                if (Watch(WallMeasure.Cpu) && guest.CpuUsage >= cpuWarning)
                    pills.Add(new WallPill(WallMeasure.Cpu, Percent(guest.CpuUsage), guest.CpuUsage >= cpuCritical));
                var ram = DisplayFormat.Ratio(guest.MemUsed, guest.MemTotal);
                if (Watch(WallMeasure.Ram) && guest.MemTotal > 0 && ram >= ramWarning)
                    pills.Add(new WallPill(WallMeasure.Ram, Percent(ram), ram >= ramCritical));
                if (Watch(WallMeasure.Disk) && inputs.Extras?.Disks.TryGetValue(key, out var disk) == true && disk >= diskWarning)
                    pills.Add(new WallPill(WallMeasure.Disk, Percent(disk), disk >= diskCritical));
                if (Watch(WallMeasure.ServiceStopped) && inputs.Extras?.ServicesStopped.Contains(key) == true)
                    pills.Add(new WallPill(WallMeasure.ServiceStopped, 0, true));
            }
            if (Watch(WallMeasure.Stopped) && (guest.IsStopped && guest.HaState == "started" || guest.HaState == "error"))
                pills.Add(new WallPill(WallMeasure.Stopped, 0, true));
            if (pills.Count > 0)
                list.Add(new WallMachineView(guest.Name, guest.Pool, Dc(inputs, guest.DatacenterId), pills) { Key = key });
        }

        return [.. list.OrderByDescending(m => m.Pills.Count(p => p.Critical)).ThenByDescending(m => m.Pills.Max(p => p.Percent))
            .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
    }

    // Thresholds (fractions) of a measure: its own, otherwise those of the block, otherwise those of Settings.
    private static (double Warning, double Critical) Thresholds(int? warning, int? critical, WallBlockDto block, WallInputs inputs) =>
        ((warning ?? block.WarningPercent ?? inputs.WarningPercent) / 100.0, (critical ?? block.CriticalPercent ?? inputs.CriticalPercent) / 100.0);

    /// <summary>Chosen sort of the block; in case of a tie, the input severity order is kept.</summary>
    public static IReadOnlyList<WallMachineView> Sorted(IReadOnlyList<WallMachineView> machines, WallSort sort) => sort switch
    {
        WallSort.Longest => [.. machines.OrderByDescending(m => m.SinceMinutes ?? 0)],
        WallSort.Newest => [.. machines.OrderBy(m => m.SinceMinutes ?? int.MaxValue)],
        WallSort.Name => [.. machines.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)],
        _ => machines
    };

    // "Since", trend and "New" from the wall's memory; without memory, the machines stay as they are.
    private static IReadOnlyList<WallMachineView> Tracked(IReadOnlyList<WallMachineView> machines, WallBlockDto block, WallInputs inputs)
    {
        if (inputs.Tracker is not { } tracker)
            return machines;
        var scores = machines.ToDictionary(m => m.Key, m => m.Pills.Where(p => p.Measure is WallMeasure.Cpu or WallMeasure.Ram or WallMeasure.Disk).Select(p => p.Percent)
            .DefaultIfEmpty(0).Max(), StringComparer.Ordinal);
        var seen = tracker.Observe($"{inputs.TrackScope}#{block.Page}.{block.Column}.{block.X}.{block.Y}.{block.Kind}", scores, inputs.Now, inputs.NewSeconds, Math.Max(1, inputs.RefreshSeconds / 2));
        return [.. machines.Select(m => seen.TryGetValue(m.Key, out var track)
            ? m with { SinceMinutes = WallTracker.Minutes(track.Since, inputs.Now), Trend = track.Trend, IsNew = track.IsNew } : m)];
    }

    private static int Whole(double fraction) => (int)Math.Round(fraction * 100, MidpointRounding.AwayFromZero);

    private static int Percent(double fraction) => (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100, MidpointRounding.AwayFromZero);

    private static WallBlockView Problems(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        var machines = Sorted(Tracked(ProblemMachines(block, inputs), block, inputs), block.Sort);
        var rows = block.MaxRows ?? 4;
        if (!block.Grouped)
            return view with { MachineCount = machines.Count, Machines = [.. machines.Take(rows)], HiddenMachines = Math.Max(0, machines.Count - rows) };
        var groups = machines.GroupBy(m => m.Datacenter).Select(g =>
            new WallMachineGroup(g.Key, g.Count(), [.. g.Take(rows)], Math.Max(0, g.Count() - rows)))
            .OrderByDescending(g => g.Machines.Count(m => m.Pills.Any(p => p.Critical))).ThenBy(g => g.Datacenter, StringComparer.OrdinalIgnoreCase).ToList();
        return view with { MachineCount = machines.Count, MachineGroups = groups, Grouped = true };
    }

    private static WallBlockView NodeBars(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        double? Value(NodeSummary n) => block.Kind switch
        {
            WallBlockKind.NodeRam => n.MemTotal > 0 ? DisplayFormat.Ratio(n.MemUsed, n.MemTotal) : null,
            WallBlockKind.NodeCpu => n.StatsUnavailable ? null : n.CpuUsage,
            _ => n.IoWaitPeak
        };
        var all = inputs.Nodes.Where(n => NodeInScope(block, inputs, n.DatacenterId, n.Name))
            .Select(n => new WallNodeBar(n.DatacenterName, n.Name, n.Online, n.Online ? Value(n) : null));
        var bars = (block.Sort == WallSort.Name
            ? all.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            : all.OrderByDescending(b => b.Value ?? -1).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var rows = block.MaxRows ?? 6;
        if (block.Kind != WallBlockKind.NodeRam && inputs.Extras is { } extras)
            view = Curves(view, block, inputs, extras);
        return view with
        {
            NodeBars = [.. bars.Take(rows)], HiddenNodes = Math.Max(0, bars.Count - rows),
            Warning = (block.WarningPercent ?? inputs.WarningPercent) / 100.0, Critical = (block.CriticalPercent ?? inputs.CriticalPercent) / 100.0
        };
    }

    // One-hour curves: CPU pressure = average of the block's nodes; IOwait = one curve per node (the busiest, at most MaxRows).
    private static WallBlockView Curves(WallBlockView view, WallBlockDto block, WallInputs inputs, WallExtras extras)
    {
        var to = inputs.Now;
        var from = to.AddHours(-1);
        var nodes = inputs.Nodes.Where(n => n.Online && NodeInScope(block, inputs, n.DatacenterId, n.Name)).ToList();
        var series = nodes.Select(n => (n.Name, Points: extras.Curves.GetValueOrDefault(WallExtras.NodeKey(n.DatacenterId, n.Name)) ?? []))
            .Where(s => WallCurves.Enough(s.Points.Count)).ToList();
        if (series.Count == 0)
            return view with { CurveWaiting = true };
        Func<WallCurvePoint, double?> pick = block.Kind == WallBlockKind.NodeCpu ? p => p.Cpu : p => p.IoWait;
        var curves = series.Select(s => new WallCurve(s.Name, WallCurves.Resample(s.Points.Select(p => (p.Time, pick(p))), from, to))).ToList();
        IReadOnlyList<WallCurve> shown = block.Kind == WallBlockKind.NodeCpu
            ? [new WallCurve("", WallCurves.Average([.. curves.Select(c => c.Values)]))]
            : [.. curves.OrderByDescending(c => c.Values.Max() ?? -1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Take(block.MaxRows ?? 3)];
        return view with { Curves = shown, CurveFrom = from, CurveTo = to };
    }

    // If a node fails: the biggest node (RAM, then cores) of each datacenter removed, what the others have to carry (current used RAM and CPU).
    private static WallBlockView NodeLoss(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        var warning = (block.WarningPercent ?? inputs.WarningPercent) / 100.0;
        var lines = new List<WallLossView>();
        foreach (var group in inputs.Nodes.Where(n => n.Online && !n.StatsUnavailable && n.MemTotal > 0 && InScope(block, inputs, n.DatacenterId)).GroupBy(n => n.DatacenterId))
        {
            var nodes = group.ToList();
            if (nodes.Count < 2)
                continue;
            // The chosen node when it is in this datacenter, otherwise the biggest.
            var lost = nodes.FirstOrDefault(n => block.LossNode is { } chosen && string.Equals(n.Name, chosen, StringComparison.OrdinalIgnoreCase))
                ?? nodes.OrderByDescending(n => n.MemTotal).ThenByDescending(n => n.CpuCores).ThenBy(n => n.Name, StringComparer.Ordinal).First();
            var others = nodes.Where(n => n != lost).ToList();
            var ram = nodes.Sum(n => n.MemUsed) / (double)others.Sum(n => n.MemTotal);
            var cores = others.Sum(n => n.CpuCores);
            var cpu = cores == 0 ? (double?)null : nodes.Sum(n => n.CpuUsage * n.CpuCores) / cores;
            var fits = ram <= 1 && (cpu ?? 0) <= 1;
            lines.Add(new WallLossView(Dc(inputs, group.Key), lost.Name, Whole(ram), cpu is { } c ? Whole(c) : null, fits,
                !fits ? WallLevel.Critical : ram >= warning ? WallLevel.Warning : WallLevel.Ok));
        }

        lines = [.. lines.OrderByDescending(l => l.Level).ThenBy(l => l.Datacenter, StringComparer.OrdinalIgnoreCase)];
        return view with { Loss = lines, Level = lines.Count == 0 ? WallLevel.Ok : lines.Max(l => l.Level), StatusCount = lines.Count(l => l.Level != WallLevel.Ok) };
    }

    /// <summary>Health points of a kind (backups, certificates) in the block's datacenters; a point without a datacenter is only taken for "all".</summary>
    private static WallBlockView Findings(WallBlockView view, WallBlockDto block, WallInputs inputs, Func<HealthFindingDto, bool> kind)
    {
        var found = ScopedFindings(block, inputs).Where(kind).OrderByDescending(f => f.Severity).ToList();
        var rows = block.MaxRows ?? WallGrid.ListCap;
        var count = found.Sum(f => Math.Max(1, f.Items.Count));
        return view with
        {
            StatusCount = count, Level = LevelOf(found.Count, found.Any(f => f.Severity == HealthSeverity.Critical)),
            Lines = [.. found.Take(rows).Select(f => new WallLine(f.Title, f.DatacenterName, f.Severity == HealthSeverity.Critical ? WallLevel.Critical : WallLevel.Warning))],
            HiddenLines = Math.Max(0, found.Count - rows)
        };
    }

    private static WallBlockView Ceph(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        var lines = inputs.CephHealth.Where(c => InScope(block, inputs, c.Key))
            .Select(c => (Id: c.Key, Name: Dc(inputs, c.Key), Level: c.Value switch { "HEALTH_OK" => WallLevel.Ok, "HEALTH_ERR" => WallLevel.Critical, _ => WallLevel.Warning }))
            .OrderByDescending(c => c.Level).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return view with
        {
            Level = lines.Count == 0 ? WallLevel.Ok : lines.Max(l => l.Level), StatusCount = lines.Count(l => l.Level != WallLevel.Ok),
            Lines = [.. lines.Select(l => new WallLine(l.Name, block.HideDetail || !inputs.Ceph.TryGetValue(l.Id, out var used) ? null : DisplayFormat.WholePercent(used), l.Level))],
            HideDetail = block.HideDetail
        };
    }

    private static WallBlockView Probes(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        if (inputs.Probes is not { } probes)
            return view with { Readable = false };
        var down = probes.Where(p => !p.Healthy && (block.Group is null || string.Equals(p.Group, block.Group, StringComparison.OrdinalIgnoreCase))).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = block.MaxRows ?? WallGrid.ListCap;
        return view with
        {
            StatusCount = down.Count, Level = LevelOf(down.Count, down.Count > 0),
            Lines = [.. down.Take(rows).Select(p => new WallLine(p.Name, p.Group.Length > 0 ? p.Group : null, WallLevel.Critical))],
            HiddenLines = Math.Max(0, down.Count - rows)
        };
    }

    /// <summary>
    ///     Module block: its pure computation receives what the wall reads, restricted to the block's datacenters; on a display link, without
    ///     probes or clients (never served on the TV), like the other blocks. A failing computation gives a "Not read" block, never the whole
    ///     wall in error.
    /// </summary>
    private static WallBlockView ModuleBlock(WallBlockView view, WallBlockDto block, WallInputs inputs, Modules.ModuleWallBlock? declared)
    {
        if (declared?.Content is not { } content)
            return view;
        var names = inputs.Datacenters.Where(d => InScope(block, inputs, d.Datacenter.Id)).Select(d => d.Datacenter.Name).ToHashSet(StringComparer.Ordinal);
        var scoped = inputs with
        {
            Datacenters = [.. inputs.Datacenters.Where(d => InScope(block, inputs, d.Datacenter.Id))],
            Nodes = [.. inputs.Nodes.Where(n => NodeInScope(block, inputs, n.DatacenterId, n.Name))],
            Guests = [.. inputs.Guests.Where(g => GuestInScope(block, inputs, g))],
            Tasks = [.. inputs.Tasks.Where(t => InScope(block, inputs, t.DatacenterId))],
            Findings = [.. inputs.Findings.Where(f => f.DatacenterName is not null && names.Contains(f.DatacenterName))],
            Ceph = inputs.Ceph.Where(c => InScope(block, inputs, c.Key)).ToDictionary(StringComparer.Ordinal),
            Storage = inputs.Storage.Where(c => InScope(block, inputs, c.Key)).ToDictionary(StringComparer.Ordinal),
            CephHealth = inputs.CephHealth.Where(c => InScope(block, inputs, c.Key)).ToDictionary(StringComparer.Ordinal),
            IncidentClients = inputs.Kinds is null ? inputs.IncidentClients : [],
            Probes = inputs.Kinds is null ? inputs.Probes : null,
            Tracker = null
        };
        try
        {
            return content(view, block, scoped) with { Kind = view.Kind, X = view.X, Y = view.Y, W = view.W, H = view.H, Page = view.Page, Module = view.Module };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return view with { Readable = false };
        }
    }

    private static WallBlockView FailedTasks(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        // Period, source (Proxmox, PBS), families and nodes of the block; by default 24 h, everything.
        var since = inputs.Now.AddHours(-(block.Hours ?? 24));
        var failed = inputs.Tasks.Where(t => t.State == TaskState.Error && (t.EndedAt ?? t.StartedAt) >= since && InScope(block, inputs, t.DatacenterId)
                && (block.Sources is null || block.Sources.Contains(t.EndpointKind))
                && (block.Families is null || block.Families.Contains(WallColumns.TaskFamily(t.Type)))
                && (block.Nodes is null || block.Nodes.Contains(t.Node, StringComparer.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.EndedAt ?? t.StartedAt).ToList();
        var rows = block.MaxRows ?? WallGrid.ListCap;
        return view with
        {
            StatusCount = failed.Count, Level = LevelOf(failed.Count, failed.Count > 0), Hours = block.Hours ?? 24,
            Lines = [.. failed.Take(rows).Select(t => new WallLine(inputs.TaskLabel(t), t.DatacenterName, WallLevel.Critical))],
            HiddenLines = Math.Max(0, failed.Count - rows)
        };
    }

    private static WallDatacenterView Datacenter(DatacenterHealth dc, WallInputs inputs, WallBlockDto block)
    {
        var own = inputs.Nodes.Where(n => n.DatacenterId == dc.Datacenter.Id && (block.Nodes is null || block.Nodes.Contains(n.Name, StringComparer.OrdinalIgnoreCase))).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var online = own.Where(n => n.Online).ToList();
        var cores = online.Sum(n => n.CpuCores);
        return new WallDatacenterView(dc.Datacenter.Name, dc.Reachable, dc.Slow,
            DisplayFormat.Ratio(online.Sum(n => n.MemUsed), online.Sum(n => n.MemTotal)),
            cores == 0 ? 0 : online.Sum(n => n.CpuUsage * n.CpuCores) / cores,
            inputs.Ceph.TryGetValue(dc.Datacenter.Id, out var ceph) ? ceph : null,
            inputs.Storage.TryGetValue(dc.Datacenter.Id, out var storage) ? storage : null,
            own.Select(n => new WallNodeView(n.Name, n.Online, DisplayFormat.Ratio(n.MemUsed, n.MemTotal))).ToList());
    }

    // Figure: what is counted as chosen; problem machines by default.
    private static WallBlockView Count(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        switch (view.Count)
        {
            case WallCount.Alerts:
                var findings = ScopedFindings(block, inputs).Where(f => f.Severity >= HealthSeverity.Warning).ToList();
                return view with { MachineCount = findings.Count, Level = LevelOf(findings.Count, findings.Any(f => f.Severity == HealthSeverity.Critical)) };
            case WallCount.FailedTasks:
                var tasks = FailedTasks(view, block, inputs);
                return view with { MachineCount = tasks.StatusCount, Level = tasks.Level };
            case WallCount.FailedBackups:
                var backups = Findings(view, block, inputs, f => f.Check is "backups-late" or "backups-missing");
                return view with { MachineCount = backups.StatusCount, Level = backups.Level };
            case WallCount.RunningVms:
                return view with { MachineCount = inputs.Guests.Count(g => g.IsRunning && !g.IsTemplate && GuestInScope(block, inputs, g)), Level = WallLevel.Ok };
            default:
                var counted = ProblemMachines(block, inputs);
                return view with { MachineCount = counted.Count, Level = LevelOf(counted.Count, counted.Any(m => m.Pills.Any(p => p.Critical))) };
        }
    }

    /// <summary>
    ///     VM list: the running VMs of the scope, ranked by the block's measure (the busiest first, or the least), the first
    ///     N; an unreadable measure (disk without agent) comes last.
    /// </summary>
    private static WallBlockView VmList(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        var metric = block.Measure is WallMetric.Ram or WallMetric.Disk ? block.Measure.Value : WallMetric.Cpu;
        var rows = inputs.Guests.Where(g => g is { IsRunning: true, IsTemplate: false } && GuestInScope(block, inputs, g)).Select(g =>
        {
            double? disk = inputs.Extras?.Disks.TryGetValue(WallExtras.GuestKey(g.DatacenterId, g.VmId), out var d) == true ? d : null;
            double? ram = g.MemTotal > 0 ? DisplayFormat.Ratio(g.MemUsed, g.MemTotal) : null;
            var value = metric switch { WallMetric.Ram => ram, WallMetric.Disk => disk, _ => g.CpuUsage };
            return new WallVmRow(g.Name, g.Node, g.DatacenterName, value, g.CpuUsage, ram, disk);
        });
        var known = rows.Where(r => r.Value is not null);
        var sorted = (block.Ascending ? known.OrderBy(r => r.Value) : known.OrderByDescending(r => r.Value)).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Concat(rows.Where(r => r.Value is null).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var count = block.MaxRows ?? 5;
        return view with
        {
            VmRows = [.. sorted.Take(count)], HiddenVms = Math.Max(0, sorted.Count - count), Measure = metric, VmColumns = block.VmColumns ?? [WallVmColumn.Node],
            Warning = (block.WarningPercent ?? inputs.WarningPercent) / 100.0, Critical = (block.CriticalPercent ?? inputs.CriticalPercent) / 100.0
        };
    }

    /// <summary>
    ///     Chart: one measure (CPU, RAM, IOwait) of the nodes of the scope over the chosen window; one curve (average or the
    ///     highest) or one per node (the busiest, at most N); thresholds as dotted lines. Without a reading: "No measurement yet".
    /// </summary>
    private static WallBlockView Chart(WallBlockView view, WallBlockDto block, WallInputs inputs)
    {
        var metric = block.Measure is WallMetric.Ram or WallMetric.IoWait ? block.Measure.Value : WallMetric.Cpu;
        var to = inputs.Now;
        var from = to - WallColumns.Span(block.Window);
        var timeframe = WallColumns.Timeframe(block.Window);
        view = view with
        {
            Measure = metric, CurveFrom = from, CurveTo = to,
            WarningLine = block.HideThresholds ? null : (block.WarningPercent ?? inputs.WarningPercent) / 100.0,
            CriticalLine = block.HideThresholds ? null : (block.CriticalPercent ?? inputs.CriticalPercent) / 100.0
        };
        if (inputs.Extras is not { } extras)
            return view with { CurveWaiting = true };
        Func<WallCurvePoint, double?> pick = metric switch { WallMetric.Ram => p => p.Ram, WallMetric.IoWait => p => p.IoWait, _ => p => p.Cpu };
        var series = inputs.Nodes.Where(n => n.Online && NodeInScope(block, inputs, n.DatacenterId, n.Name)).Select(n => (n.Name, Points: (timeframe == "hour"
                    ? extras.Curves.GetValueOrDefault(WallExtras.NodeKey(n.DatacenterId, n.Name))
                    : extras.LongCurves.GetValueOrDefault(WallExtras.WindowKey(n.DatacenterId, n.Name, timeframe))) ?? []))
            .Select(s => (s.Name, Points: s.Points.Where(p => p.Time >= from && pick(p) is not null).ToList()))
            .Where(s => timeframe == "hour" ? WallCurves.Enough(s.Points.Count) : s.Points.Count >= 3).ToList();
        if (series.Count == 0)
            return view with { CurveWaiting = true };
        var curves = series.Select(s => new WallCurve(s.Name, WallCurves.Resample(s.Points.Select(p => (p.Time, pick(p))), from, to))).ToList();
        IReadOnlyList<WallCurve> shown = block.PerNode
            ? [.. curves.OrderByDescending(c => c.Values.Max() ?? -1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Take(block.MaxRows ?? 3)]
            : [new WallCurve("", block.Peak ? WallCurves.Peak([.. curves.Select(c => c.Values)]) : WallCurves.Average([.. curves.Select(c => c.Values)]))];
        return view with { Curves = shown };
    }
}
