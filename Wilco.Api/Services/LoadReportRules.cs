using System.Globalization;
using System.IO.Compression;
using System.Text;
using Entities.Models;
using Wilco.Api.Mcp;

namespace Wilco.Api.Services;

/// <summary>What the reading of a datacenter brought back: the analysis, the KSM of each node (at reading time) and Ceph.</summary>
internal sealed record LoadDatacenterInput(string DatacenterId, string DatacenterName, LoadAnalysis? Analysis, IReadOnlyDictionary<string, double?> Ksm,
    CephOverviewDto? Ceph, DateTimeOffset CephReadAt, string? Error = null, IReadOnlyDictionary<string, NodeHardwareSpecs?>? Specs = null,
    CephLatencyWindow? CephLatency = null, IReadOnlyList<StorageSummary>? Storages = null, IReadOnlyList<PeakNode>? PreviousNodeRows = null);

/// <summary>Settings and context of a load report.</summary>
internal sealed record LoadReportContext(string Timeframe, string Cf, string? Node, double Saturation, double RamAbovePercent, TimeZoneInfo Zone,
    DateTimeOffset Now, LoadRecommendationThresholds? Recommend = null, LoadCapacityThresholds? Capacity = null);

/// <summary>
///     "Load and optimization" report (pure core): formats the analysis shared with <c>get_peaks</c> (<see cref="LoadAnalysisRules" />)
///     and builds the "raw data" zip. Facts only, no recommendation.
/// </summary>
internal static class LoadReportRules
{
    public static LoadReportDto Report(IReadOnlyList<LoadDatacenterInput> inputs, LoadReportContext context) => new()
    {
        Timeframe = context.Timeframe, Cf = context.Cf, Node = context.Node, RequestedSeconds = LoadAnalysisRules.RequestedSeconds(context.Timeframe),
        GeneratedAt = context.Now, RamAboveAllocatedPercent = (int)context.RamAbovePercent, SaturationPercent = (int)Math.Round(context.Saturation * 100),
        Recommend = context.Recommend ?? new LoadRecommendationThresholds(),
        Datacenters = [.. inputs.Select(i => Block(i, context))]
    };

    /// <summary>The block of a datacenter; never summed with another.</summary>
    public static LoadDatacenterDto Block(LoadDatacenterInput input, LoadReportContext context)
    {
        if (input.Analysis is not { } analysis)
            return new LoadDatacenterDto { DatacenterId = input.DatacenterId, DatacenterName = input.DatacenterName, Error = input.Error ?? "" };
        var summary = analysis.Summary;
        var nodeRows = analysis.NodeRows ?? [];
        var guests = analysis.GuestRows ?? [];
        var upper = context.Cf == "MAX";
        var cover = LoadAnalysisRules.Cover(nodeRows, guests, context.Timeframe, summary.Step);

        // vCPU: the cluster first (the host peak is that of the sum of the hosts, not the sum of their peaks).
        var hostSeries = LoadAnalysisRules.HostSeries(nodeRows);
        var guestSeries = LoadAnalysisRules.Sum(guests);
        var hostTop = hostSeries.Count > 0 ? hostSeries.MaxBy(p => p.Value) : default;
        var hasHost = hostSeries.Count > 0 && hostTop.Value > 0;
        var cores = summary.Nodes.Sum(n => n.Cores ?? 0);
        var cluster = new LoadVcpuDto
        {
            Partial = context.Node is not null,
            Cores = cores > 0 ? cores : null, Guests = guests.Count, AllocatedAll = guests.Sum(g => g.VCpus),
            AllocatedRunning = guests.Where(g => g.Running).Sum(g => g.VCpus), RatioAll = Ratio(guests.Sum(g => g.VCpus), cores),
            RatioRunning = Ratio(guests.Where(g => g.Running).Sum(g => g.VCpus), cores), PeakVcpu = summary.PeakVcpu, PeakAt = Utc(summary.PeakAt),
            P95 = summary.P95, P99 = summary.P99, UpperBound = upper,
            HostPeakCores = hasHost ? hostTop.Value : null,
            HostP95Cores = hasHost ? McpMetricsRules.Percentile(hostSeries.Values, 0.95) : null,
            HostP99Cores = hasHost ? McpMetricsRules.Percentile(hostSeries.Values, 0.99) : null,
            HostPeakAt = hasHost ? Utc(hostTop.Key) : null,
            OutsideGuestsAtHostPeak = hasHost ? hostTop.Value - guestSeries.GetValueOrDefault(hostTop.Key) : null
        };
        var nodes = summary.Nodes.Select(n => new LoadVcpuDto
        {
            Node = n.Node, Cores = n.Cores, Guests = n.Guests, AllocatedAll = n.AllocatedVcpus,
            AllocatedRunning = guests.Where(g => g.Node == n.Node && g.Running).Sum(g => g.VCpus), RatioAll = Ratio(n.AllocatedVcpus, n.Cores),
            RatioRunning = Ratio(guests.Where(g => g.Node == n.Node && g.Running).Sum(g => g.VCpus), n.Cores), PeakVcpu = n.PeakVcpu,
            PeakAt = Utc(n.PeakAt), P95 = n.P95, P99 = n.P99, HostPeakCores = n.HostPeakCores, HostP95Cores = n.HostP95Cores,
            HostP99Cores = n.HostP99Cores, HostPeakAt = Utc(n.HostPeakAt), OutsideGuestsAtHostPeak = n.OutsideGuestsAtHostPeak, UpperBound = upper
        }).ToList();

        var memories = LoadAnalysisRules.GuestMemories(guests, context.RamAbovePercent);
        var heat = LoadAnalysisRules.Heatmap(guests, context.Zone).Select(c => new LoadHeatCellDto
        {
            Day = (int)c.Day, Hour = c.Hour, Average = c.Average, Max = c.Max, MaxAt = DateTimeOffset.FromUnixTimeSeconds(c.MaxAt), Points = c.Points
        }).ToList();
        var saturated = guests.Select(g => LoadAnalysisRules.Episodes(g, context.Saturation, summary.Step)).OfType<LoadAnalysisRules.GuestEpisodes>()
            .OrderByDescending(e => e.Share).ThenByDescending(e => e.LongestSeconds).ThenBy(e => e.VmId)
            .Select(e => new LoadSaturatedDto
            {
                VmId = e.VmId, Name = e.Name, Node = e.Node, VCpus = e.VCpus, Share = e.Share, Episodes = e.Episodes, TotalSeconds = e.TotalSeconds,
                LongestSeconds = e.LongestSeconds
            }).ToList();
        var cephDto = Ceph(input.Ceph, input.CephReadAt, input.CephLatency);
        var trace = new LoadTraceDto { Sources = [LoadSource.NodeRrd], From = Utc(cover.From), To = Utc(cover.To), StepSeconds = summary.Step, Cf = context.Cf };
        var capacity = LoadCapacityRules.Build(new LoadCapacityInput(nodeRows, guests, summary.Nodes, input.Specs ?? new Dictionary<string, NodeHardwareSpecs?>(),
            cephDto, trace, context.Zone, context.Capacity ?? new LoadCapacityThresholds(), input.CephReadAt, input.Storages, analysis.ClusterNodes > nodeRows.Count));
        capacity = LoadCapacityRules.WithDeltas(capacity, input.PreviousNodeRows);

        return new LoadDatacenterDto
        {
            DatacenterId = input.DatacenterId, DatacenterName = input.DatacenterName, CoveredFrom = Utc(cover.From), CoveredTo = Utc(cover.To),
            CoveredSeconds = cover.Seconds, CoverageShort = cover.Short, StepSeconds = summary.Step, GuestsRead = analysis.Guests,
            GuestsUnread = analysis.Unread, GuestsTotal = analysis.TotalGuests, Cluster = cluster, Nodes = nodes, Heatmap = heat, Saturated = saturated,
            CpuGuests =
            [
                .. guests.Where(g => g.Running && g.VCpus > 0).Select(g => (Guest: g, Cores: g.Rows.Select(r => McpMetricsRules.Vcpu(r, g.VCpus)).OfType<double>().ToList()))
                    .Where(g => g.Cores.Count > 0).OrderBy(g => g.Guest.Node, StringComparer.Ordinal).ThenBy(g => g.Guest.VmId)
                    .Select(g => new LoadCpuGuestDto { VmId = g.Guest.VmId, Name = g.Guest.Name, Node = g.Guest.Node, VCpus = g.Guest.VCpus, PeakCores = g.Cores.Max() })
            ],
            MemoryNodes = [.. summary.Nodes.Select(n => MemoryNode(n, nodeRows, guests, input.Ksm))],
            MemoryGuests = [.. memories.Select(MemoryGuest)],
            MemoryAboveAllocated = [.. LoadAnalysisRules.AboveAllocated(memories, context.RamAbovePercent).Select(MemoryGuest)],
            Hosts = [.. summary.Nodes.Select(n => Host(n, nodeRows, input.Specs?.GetValueOrDefault(n.Node)))],
            Ceph = cephDto, Capacity = capacity
        };
    }

    private static double? Ratio(double allocated, double? cores) => cores is > 0 ? allocated / cores : null;

    private static DateTimeOffset? Utc(long? unix) => unix is { } u ? DateTimeOffset.FromUnixTimeSeconds(u) : null;

    private static LoadMemoryNodeDto MemoryNode(NodePeak node, IReadOnlyList<PeakNode> nodeRows, IReadOnlyList<PeakGuest> guests,
        IReadOnlyDictionary<string, double?> ksm)
    {
        var rows = nodeRows.FirstOrDefault(n => n.Name == node.Node)?.Rows ?? [];
        return new LoadMemoryNodeDto
        {
            Node = node.Node, HostTotal = node.MemTotal, AllocatedAll = node.MemAllocated,
            AllocatedRunning = guests.Where(g => g.Node == node.Node && g.Running).Sum(g => g.MemAllocated), GuestsPeak = node.GuestMemUsedPeak,
            HostPeak = node.MemUsedPeak, SwapPeak = node.SwapPeak, ArcBytes = rows.Select(r => r["arcsize"]).LastOrDefault(v => v is not null),
            KsmSharedBytes = ksm.GetValueOrDefault(node.Node)
        };
    }

    private static LoadMemoryGuestDto MemoryGuest(LoadAnalysisRules.GuestMemory m) => new()
    {
        VmId = m.Guest.VmId, Name = m.Guest.Name, Node = m.Guest.Node, Status = m.Guest.Status, Allocated = m.Allocated, Average = m.Average,
        Peak = m.Peak, PeakRatio = m.PeakRatio, PeakAt = Utc(m.PeakAt), PointsAbove = m.PointsAbove, Points = m.Points
    };

    private static LoadHostDto Host(NodePeak node, IReadOnlyList<PeakNode> nodeRows, NodeHardwareSpecs? specs)
    {
        var rows = nodeRows.FirstOrDefault(n => n.Name == node.Node)?.Rows ?? [];
        var load = LoadAnalysisRules.Stat(rows, "loadavg");
        return new LoadHostDto
        {
            Node = node.Node, Cores = node.Cores, IowaitPeak = node.IowaitPeak, IowaitP95 = node.IowaitP95, LoadAverage = load?.Average, LoadPeak = load?.Peak,
            Cpu = Psi(rows, "pressurecpusome"), Io = Psi(rows, "pressureiosome"), Memory = Psi(rows, "pressurememorysome"), Specs = specs,
            RootUsed = rows.Select(r => r["rootused"]).LastOrDefault(v => v is not null), RootTotal = rows.Select(r => r["roottotal"]).LastOrDefault(v => v is not null)
        };
    }

    private static LoadPsiDto Psi(IReadOnlyList<RrdRow> rows, string field) =>
        LoadAnalysisRules.Stat(rows, field) is { } stat ? new LoadPsiDto { Average = stat.Average, Peak = stat.Peak } : new LoadPsiDto();

    private static LoadCephDto Ceph(CephOverviewDto? ceph, DateTimeOffset readAt, CephLatencyWindow? latency = null)
    {
        if (ceph is null || !ceph.Installed)
            return new LoadCephDto();
        if (ceph.Error is { } error)
            return new LoadCephDto { Error = error };
        // At least two readings over the period: a p95; otherwise only the instantaneous value exists (said in the source).
        var sampled = latency is { Samples: >= 2 };
        return new LoadCephDto
        {
            Installed = true, Health = ceph.Health, RawUsed = ceph.Capacity?.Used, RawTotal = ceph.Capacity?.Total,
            ReadBytesPerSecond = ceph.Pgs.ReadBytesPerSecond, WriteBytesPerSecond = ceph.Pgs.WriteBytesPerSecond,
            ReadOpsPerSecond = ceph.Pgs.ReadOpsPerSecond, WriteOpsPerSecond = ceph.Pgs.WriteOpsPerSecond, ReadAt = readAt,
            Osds =
            [
                .. ceph.Hosts.SelectMany(h => h.Osds).OrderByDescending(o => o.CommitLatencyMs ?? -1).ThenBy(o => o.Id)
                    .Select(o => new LoadCephOsdDto
                    {
                        Name = o.Name, Host = o.Host, CommitLatencyMs = o.CommitLatencyMs, ApplyLatencyMs = o.ApplyLatencyMs, DeviceClass = o.DeviceClass,
                        CommitP95Ms = sampled && latency!.Osds.TryGetValue(o.Name, out var p) ? p.CommitP95 : null,
                        ApplyP95Ms = sampled && latency!.Osds.TryGetValue(o.Name, out var q) ? q.ApplyP95 : null
                    })
            ],
            LatencySamples = latency?.Samples ?? 0, LatencyFrom = sampled ? latency!.From : null,
            NearfullRatio = ceph.Capacity?.NearfullRatio ?? 0.85,
            Hosts =
            [
                .. ceph.Hosts.Select(h => new LoadCephHostDto
                {
                    Name = h.Name, Osds = h.Osds.Count, Total = h.Osds.Sum(o => o.Total ?? 0), Used = h.Osds.Sum(o => o.Used ?? 0)
                })
            ],
            Pools = [.. ceph.Pools.Where(p => !p.System && p.Type != "erasure").Select(p => new LoadCephPoolDto { Name = p.Name, Size = p.Size, DeviceClass = p.DeviceClass })]
        };
    }

    // --- "Raw data" zip ---

    /// <summary>
    ///     Zip of the raw data: inventaire.csv, vm-metrics.csv and node-metrics.csv (long format: horodatage_utc, noeud, id, metrique, valeur,
    ///     type, timeframe, cf, pas_s), ceph.csv and source.txt. A single datacenter: at the root; several: one folder each. No token or secret.
    /// </summary>
    public static async Task ZipAsync(IReadOnlyList<LoadDatacenterInput> inputs, LoadReportContext context, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        // Written file by file into the output (without a complete zip in memory): the response goes out as it is written.
        // ZipArchive writes its headers synchronously, which a response body refuses: it writes into a buffer that is emptied
        // to the output after each file (at most one compressed file in memory, never the whole zip).
        using var buffer = new DrainBuffer();
        await using var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true);
        foreach (var input in inputs)
        {
            var folder = inputs.Count > 1 ? Folder(inputs, input) + "/" : "";
            await AddAsync(zip, folder + "inventaire.csv", Inventory(input), ct);
            await buffer.DrainAsync(destination, ct);
            await AddAsync(zip, folder + "vm-metrics.csv", Metrics(input, context, guests: true), ct);
            await buffer.DrainAsync(destination, ct);
            await AddAsync(zip, folder + "node-metrics.csv", Metrics(input, context, guests: false), ct);
            await buffer.DrainAsync(destination, ct);
            await AddAsync(zip, folder + "ceph.csv", CephCsv(input), ct);
            await buffer.DrainAsync(destination, ct);
            await AddAsync(zip, folder + "source.txt", Source(input, context), ct);
            await buffer.DrainAsync(destination, ct);
        }

        await zip.DisposeAsync();
        await buffer.DrainAsync(destination, ct);
    }

    /// <summary>Forward-only buffer the zip writes into; <see cref="DrainAsync" /> empties it to the real output.</summary>
    private sealed class DrainBuffer : Stream
    {
        private readonly MemoryStream _Pending = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public async Task DrainAsync(Stream destination, CancellationToken ct)
        {
            if (_Pending.Length > 0)
                await destination.WriteAsync(_Pending.GetBuffer().AsMemory(0, (int)_Pending.Length), ct);
            _Pending.SetLength(0);
        }

        public override void Write(byte[] buffer, int offset, int count) => _Pending.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _Pending.Write(buffer);
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _Pending.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static string Inventory(LoadDatacenterInput input)
    {
        var text = new StringBuilder(
            "datacenter,noeud,type,id,nom,statut,vcpu,cores,ram_octets,cpu_modele,cpu_mhz_nominal,cpu_mhz_courant,ram_type,ram_vitesse_mts,ram_barrettes,disques\n");
        foreach (var n in input.Analysis?.InventoryNodes ?? [])
        {
            var specs = input.Specs?.GetValueOrDefault(n.Name);
            text.Append(Line(input.DatacenterName, n.Name, "node", n.Name, n.Name, n.Status, "", n.CpuCores.ToString(CultureInfo.InvariantCulture),
                n.MemTotal.ToString(CultureInfo.InvariantCulture), specs?.Cpu?.Model, Format(specs?.Cpu?.NominalMhz), Format(specs?.Cpu?.CurrentMhz),
                specs?.Ram?.Type, Format(specs?.Ram?.SpeedMtPerSecond), Format(specs?.Ram?.Modules), Disks(specs))).Append('\n');
        }

        foreach (var g in input.Analysis?.InventoryGuests ?? [])
            text.Append(Line(input.DatacenterName, g.Node, g.Type == GuestType.Lxc ? "lxc" : "qemu", g.VmId.ToString(CultureInfo.InvariantCulture), g.Name,
                g.Status, g.CpuCores.ToString(CultureInfo.InvariantCulture), "", g.MemTotal.ToString(CultureInfo.InvariantCulture))).Append('\n');
        return text.ToString();
    }

    /// <summary>"nvme0n1:NVMe:1920383410176;sda:SATA ou SAS:960197124096" (name, kind, bytes), empty without disks read.</summary>
    private static string Disks(NodeHardwareSpecs? specs) =>
        string.Join(';', (specs?.Disks ?? []).Select(d => $"{d.Name}:{d.Kind}:{d.SizeBytes.ToString(CultureInfo.InvariantCulture)}"));

    internal static string Metrics(LoadDatacenterInput input, LoadReportContext context, bool guests)
    {
        var text = new StringBuilder("horodatage_utc,noeud,id,metrique,valeur,type,timeframe,cf,pas_s\n");
        var step = (input.Analysis?.Summary.Step ?? 0).ToString(CultureInfo.InvariantCulture);
        var series = guests
            ? (input.Analysis?.GuestRows ?? []).Select(g => (g.Node, Id: g.VmId.ToString(CultureInfo.InvariantCulture), Type: g.Type == GuestType.Lxc ? "lxc" : "qemu", g.Rows))
            : (input.Analysis?.NodeRows ?? []).Select(n => (Node: n.Name, Id: n.Name, Type: "node", n.Rows));
        foreach (var (node, id, type, rows) in series)
        {
            foreach (var row in rows)
            {
                var when = DateTimeOffset.FromUnixTimeSeconds(row.Time).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                foreach (var (metric, value) in row.Values.OrderBy(v => v.Key, StringComparer.Ordinal))
                    text.Append(Line(when, node, id, metric, value.ToString("R", CultureInfo.InvariantCulture), type, context.Timeframe, context.Cf, step)).Append('\n');
            }
        }

        return text.ToString();
    }

    internal static string CephCsv(LoadDatacenterInput input)
    {
        var text = new StringBuilder("horodatage_utc,rubrique,nom,metrique,valeur\n");
        if (input.Ceph is not { Installed: true, Error: null } ceph)
            return text.ToString();
        var at = input.CephReadAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        void Add(string section, string name, string metric, object? value) =>
            text.Append(Line(at, section, name, metric, Format(value))).Append('\n');
        Add("cluster", "", "sante", ceph.Health);
        Add("cluster", "", "capacite_brute_utilisee_octets", ceph.Capacity?.Used);
        Add("cluster", "", "capacite_brute_totale_octets", ceph.Capacity?.Total);
        Add("cluster", "", "lecture_octets_s", ceph.Pgs.ReadBytesPerSecond);
        Add("cluster", "", "ecriture_octets_s", ceph.Pgs.WriteBytesPerSecond);
        Add("cluster", "", "lecture_iops", ceph.Pgs.ReadOpsPerSecond);
        Add("cluster", "", "ecriture_iops", ceph.Pgs.WriteOpsPerSecond);
        foreach (var osd in ceph.Hosts.SelectMany(h => h.Osds).OrderByDescending(o => o.CommitLatencyMs ?? -1).ThenBy(o => o.Id))
        {
            Add("osd", osd.Name, "latence_commit_ms", osd.CommitLatencyMs);
            Add("osd", osd.Name, "latence_apply_ms", osd.ApplyLatencyMs);
        }

        return text.ToString();
    }

    internal static string Source(LoadDatacenterInput input, LoadReportContext context)
    {
        var summary = input.Analysis?.Summary;
        var cover = LoadAnalysisRules.Cover(input.Analysis?.NodeRows ?? [], input.Analysis?.GuestRows ?? [], context.Timeframe, summary?.Step);
        var text = new StringBuilder();
        text.Append("source: Proxmox VE rrddata (nodes/{node}/rrddata, nodes/{node}/{qemu|lxc}/{vmid}/rrddata), lecture seule\n");
        text.Append(CultureInfo.InvariantCulture, $"datacenter: {input.DatacenterName}\n");
        text.Append(CultureInfo.InvariantCulture, $"timeframe: {context.Timeframe}\ncf: {context.Cf}\n");
        text.Append(CultureInfo.InvariantCulture,
            $"periode_debut_utc: {Iso(cover.From)}\nperiode_fin_utc: {Iso(cover.To)}\nperiode_demandee_s: {LoadAnalysisRules.RequestedSeconds(context.Timeframe)}\n");
        text.Append(CultureInfo.InvariantCulture, $"pas_reel_s: {summary?.Step?.ToString(CultureInfo.InvariantCulture) ?? ""}\n");
        text.Append(CultureInfo.InvariantCulture, $"genere_utc: {context.Now.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}\n");
        text.Append("pas_manquants_par_serie:\n");
        foreach (var n in input.Analysis?.NodeRows ?? [])
            text.Append(CultureInfo.InvariantCulture, $"  node {n.Name}: {LoadAnalysisRules.MissingPoints(n.Rows, summary?.Step)}\n");
        foreach (var g in input.Analysis?.GuestRows ?? [])
            text.Append(CultureInfo.InvariantCulture, $"  {(g.Type == GuestType.Lxc ? "lxc" : "qemu")} {g.VmId}: {LoadAnalysisRules.MissingPoints(g.Rows, summary?.Step)}\n");
        return text.ToString();
    }

    private static string Iso(long? unix) =>
        unix is { } u ? DateTimeOffset.FromUnixTimeSeconds(u).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : "";

    private static string Format(object? value) => value switch
    {
        null => "",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static async Task AddAsync(ZipArchive zip, string path, string content, CancellationToken ct)
    {
        await using var entry = await zip.CreateEntry(path, CompressionLevel.Optimal).OpenAsync(ct);
        await using var writer = new StreamWriter(entry, new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), ct);
    }

    /// <summary>Folder of a datacenter in the zip: its cleaned name; two names that merge after cleaning ("DC A", "DC_A") take the identifier as a
    /// suffix.</summary>
    internal static string Folder(IReadOnlyList<LoadDatacenterInput> inputs, LoadDatacenterInput input) =>
        inputs.Count(i => string.Equals(Safe(i.DatacenterName), Safe(input.DatacenterName), StringComparison.OrdinalIgnoreCase)) > 1
            ? Safe(input.DatacenterName) + "-" + Safe(input.DatacenterId)
            : Safe(input.DatacenterName);

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_'));

    /// <summary>CSV line (comma, decimal point); a cell that would start like a formula is prefixed.</summary>
    private static string Line(params string?[] cells) => string.Join(',', cells.Select(Cell));

    private static string Cell(string? value)
    {
        value = (value ?? "").Trim();
        if (value.Length > 0 && value[0] is '=' or '+' or '@' || (value.StartsWith('-') && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
            value = "'" + value;
        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
