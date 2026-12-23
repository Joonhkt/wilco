using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Host above the threshold: CPU and RAM peaks (fractions), time of the peak or number of days above.</summary>
public sealed record ReportHostPeak(ReportNodeData Node, double CpuPeak, double RamPeak, DateTimeOffset PeakAt, int DaysAbove);

/// <summary>Hungry VM: average and peak CPU (fractions), average and peak RAM (bytes), total RAM.</summary>
public sealed record ReportHungryGuest(ReportGuestData Guest, double CpuAvg, double CpuPeak, double MemAvg, double MemPeak, double MemTotal, double DiskAvg = 0,
    double DiskPeak = 0);

/// <summary>Backup runs of a period, per outcome.</summary>
public sealed record ReportBackupStats(int Ok, int Warnings, int Failed, int Missed)
{
    public int Total => Ok + Warnings + Failed + Missed;
}

/// <summary>"To do soon" line: text and page.</summary>
public sealed record ReportTodo(string Text, string? Link, int Urgency);

/// <summary>Report figures seen for a sending: chosen datacenters, sending instant, time zone, thresholds.</summary>
public sealed record ReportView
{
    public required ReportDataDto Data { get; init; }
    public required DateTimeOffset Now { get; init; }
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Utc;

    /// <summary>VM without a backup for more than (hours).</summary>
    public int NoBackupHours { get; init; } = 24;

    /// <summary>Storage quoted in "To do" when it will be full in less than (days).</summary>
    public int FullSoonDays { get; init; } = 30;

    /// <summary>Recommendation of the AI (null: the rule).</summary>
    public string? AiRecommendation { get; init; }
}

/// <summary>
///     Report mail, pure and tested core: figures filtered by datacenters, calculations on the history
///     (averages, peaks, days before full), backup runs, hosts above the threshold, hungry VMs, "To do soon" and
///     rule-based recommendation when the AI gives none.
/// </summary>
public static class ReportMailRules
{
    internal static CultureInfo Culture => CultureInfo.CurrentCulture;
    private const double Gib = ByteUnits.Gib;

    /// <summary>Duration of a period.</summary>
    public static TimeSpan Length(ReportPeriod period) => period switch
    {
        ReportPeriod.Day => TimeSpan.FromDays(1),
        ReportPeriod.Month => TimeSpan.FromDays(30),
        _ => TimeSpan.FromDays(7)
    };

    /// <summary>Figures limited to the chosen datacenters (empty: all); the PBS all remain.</summary>
    public static ReportDataDto Filter(ReportDataDto data, IReadOnlyCollection<string> datacenters)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(datacenters);
        if (datacenters.Count == 0)
            return data;
        bool Keep(string id) => datacenters.Contains(id);
        var names = data.Datacenters.Where(d => Keep(d.Id)).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        return data with
        {
            Datacenters = [.. data.Datacenters.Where(d => Keep(d.Id))],
            Nodes = [.. data.Nodes.Where(n => Keep(n.DatacenterId))],
            Guests = [.. data.Guests.Where(g => Keep(g.DatacenterId))],
            GuestCounts = data.GuestCounts.Where(p => Keep(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            Storages = [.. data.Storages.Where(s => s.Kind == ReportStorageKind.Pbs || Keep(s.PlaceId))],
            Runs = [.. data.Runs.Where(r => Keep(r.DatacenterId))],
            NoBackup = [.. data.NoBackup.Where(n => Keep(n.DatacenterId))],
            Labo = [.. data.Labo.Where(l => l.DatacenterId is null || Keep(l.DatacenterId))],
            Capacity = [.. data.Capacity.Where(c => Keep(c.DatacenterId))],
            Packages = data.PackagesByDatacenter.Count == 0 ? data.Packages : data.PackagesByDatacenter.Where(p => Keep(p.Key)).Sum(p => p.Value),
            RebootNodes = data.RebootByDatacenter.Count == 0 ? data.RebootNodes : [.. data.RebootByDatacenter.Where(p => Keep(p.Key)).SelectMany(p => p.Value)],
            PackagesByDatacenter = data.PackagesByDatacenter.Where(p => Keep(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            RebootByDatacenter = data.RebootByDatacenter.Where(p => Keep(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal),
            Findings = [.. data.Findings.Where(f => f.DatacenterName is null || names.Contains(f.DatacenterName))]
        };
    }

    /// <summary>
    ///     Capacity axes to quote in the mail: CPU, RAM and storage whose verdict is "short" or whose trend is
    ///     unknown (p95 read), in the order CPU, RAM, storage; axes that are large enough with a known trend are left out.
    /// </summary>
    public static IReadOnlyList<ReportCapacityAxis> CapacityAxes(ReportCapacityData capacity)
    {
        ArgumentNullException.ThrowIfNull(capacity);
        return [.. capacity.Axes.Where(a => a.Axis is LoadAxis.Cpu or LoadAxis.Ram or LoadAxis.Storage && a.P95Percent is not null && (a.Short || a.MonthsToFull is null))
            .OrderBy(a => a.Axis)];
    }

    /// <summary>
    ///     Known pending packages: at least one datacenter (of the filter) read, or a total from before the per-datacenter detail; otherwise the keyword
    ///     says "—", not "0" (unreadable updates).
    /// </summary>
    public static bool PackagesKnown(ReportDataDto data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.PackagesByDatacenter.Count > 0 || data.Packages > 0;
    }

    /// <summary>Points of the period (most recent), sorted by instant.</summary>
    public static IReadOnlyList<ReportSample> Window(IReadOnlyList<ReportSample> samples, ReportPeriod period, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var from = (now - Length(period)).ToUnixTimeSeconds();
        return [.. samples.Where(s => s.Time >= from && s.Time <= now.ToUnixTimeSeconds()).OrderBy(s => s.Time)];
    }

    /// <summary>"12 au 18/10": the days of the period that ends the day before the sending.</summary>
    public static string PeriodText(DateTimeOffset now, TimeZoneInfo zone, ReportPeriod period = ReportPeriod.Week)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var last = today;
        var first = today - Length(period);
        if (period == ReportPeriod.Day)
            return last.ToString("dd/MM", Culture).TrimStart('0');
        return first.Month == last.Month
            ? Text.T("{0} au {1}", first.Day, string.Create(Culture, $"{last.Day}/{last.Month:00}"))
            : Text.T("{0} au {1}", string.Create(Culture, $"{first.Day}/{first.Month:00}"), string.Create(Culture, $"{last.Day}/{last.Month:00}"));
    }

    /// <summary>Online nodes, total, and those rebooted during the week (online for less than 7 days).</summary>
    public static (int Online, int Total, int Restarted) NodesOnline(ReportDataDto data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var week = (long)Length(ReportPeriod.Week).TotalSeconds;
        return (data.Nodes.Count(n => n.Online), data.Nodes.Count, data.Nodes.Count(n => n.Online && n.UptimeSeconds > 0 && n.UptimeSeconds < week));
    }

    /// <summary>Scheduled backup runs of the period, per outcome.</summary>
    public static ReportBackupStats Backups(ReportDataDto data, ReportPeriod period, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(data);
        var from = now - Length(period);
        var runs = data.Runs.Where(r => r.ScheduledAt >= from && r.ScheduledAt <= now).ToList();
        return new ReportBackupStats(runs.Count(r => r.Result == ReportRunResult.Ok), runs.Count(r => r.Result == ReportRunResult.Warning),
            runs.Count(r => r.Result == ReportRunResult.Failed), runs.Count(r => r.Result == ReportRunResult.Missed));
    }

    /// <summary>Current fill (0 to 1) of the storages of these kinds, null if there are none.</summary>
    public static double? Fill(ReportDataDto data, IReadOnlySet<ReportStorageKind> kinds, string? place = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        // Used space over total space, like the datacenter pages (NAS are left out from the reading).
        var storages = Storages(data, kinds, place).Where(s => s.Total > 0).ToList();
        return storages.Count == 0 ? null : storages.Sum(s => s.Used) / storages.Sum(s => s.Total);
    }

    /// <summary>
    ///     Fill (0 to 1) of the storages, point by point over the period: average of the fills, or used space over total space
    ///     (<paramref name="weighted" />, for a display in GB).
    /// </summary>
    public static IReadOnlyList<ReportSample> FillSeries(ReportDataDto data, IReadOnlySet<ReportStorageKind> kinds, string? place, ReportPeriod period,
        DateTimeOffset now, bool weighted = true)
    {
        ArgumentNullException.ThrowIfNull(data);
        var storages = Storages(data, kinds, place).Where(s => s.Total > 0).ToList();
        var total = storages.Sum(s => s.Total);
        if (total <= 0)
            return [];
        if (!weighted)
        {
            var fractions = storages.Select(s => (IReadOnlyList<ReportSample>)[.. Window(s.History.GetValueOrDefault(period) ?? [], period, now)
                .Select(p => new ReportSample(p.Time, p.Avg / s.Total, p.Max / s.Total))]).Where(s => s.Count > 0).ToList();
            return fractions.Count == 0 ? [] : Combine(fractions, points => points.Average(p => p.Avg), points => points.Average(p => p.Max));
        }

        var series = storages.Select(s => Window(s.History.GetValueOrDefault(period) ?? [], period, now)).Where(s => s.Count > 0).ToList();
        if (series.Count == 0)
            return [];
        var used = Combine(series, points => points.Sum(p => p.Avg));
        return [.. used.Select(p => new ReportSample(p.Time, p.Avg / total, p.Avg / total))];
    }

    /// <summary>
    ///     Aggregated usage of the nodes (those of the place, otherwise all), point by point: average CPU of the nodes, used RAM over total RAM (fractions).
    /// </summary>
    public static IReadOnlyList<ReportSample> NodeSeries(ReportDataDto data, bool ram, string? place, ReportPeriod period, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(data);
        var nodes = data.Nodes.Where(n => place is null || n.DatacenterId == place).Select(n => n.Usage.GetValueOrDefault(period)).OfType<ReportUsage>().ToList();
        if (ram)
        {
            var total = nodes.Where(u => u.MemTotal > 0 && u.Mem.Count > 0).Sum(u => u.MemTotal);
            var mem = nodes.Where(u => u.MemTotal > 0).Select(u => Window(u.Mem, period, now)).Where(s => s.Count > 0).ToList();
            if (total <= 0 || mem.Count == 0)
                return [];
            return [.. Combine(mem, points => points.Sum(p => p.Avg), points => points.Sum(p => p.Max)).Select(p => new ReportSample(p.Time, p.Avg / total, p.Max / total))];
        }

        var cpu = nodes.Select(u => Window(u.Cpu, period, now)).Where(s => s.Count > 0).ToList();
        return cpu.Count == 0 ? [] : Combine(cpu, points => points.Average(p => p.Avg), points => points.Average(p => p.Max));
    }

    /// <summary>Average of the averages, null without a point.</summary>
    public static double? Average(IReadOnlyList<ReportSample> samples) => samples.Count == 0 ? null : samples.Average(s => s.Avg);

    /// <summary>Highest peak, null without a point.</summary>
    public static double? Peak(IReadOnlyList<ReportSample> samples) => samples.Count == 0 ? null : samples.Max(s => s.Max);

    /// <summary>Difference between the last and the first point (averages), null with fewer than two points.</summary>
    public static double? Change(IReadOnlyList<ReportSample> samples) => samples.Count < 2 ? null : samples[^1].Avg - samples[0].Avg;

    /// <summary>Days before reaching 1 (full) at the slope of the period (least squares); null if it is not rising.</summary>
    public static double? DaysToFull(IReadOnlyList<ReportSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count < 2)
            return null;
        var t0 = samples[0].Time;
        var xs = samples.Select(s => (s.Time - t0) / 86400d).ToList();
        var ys = samples.Select(s => s.Avg).ToList();
        var (mx, my) = (xs.Average(), ys.Average());
        var den = xs.Sum(x => (x - mx) * (x - mx));
        if (den <= 0)
            return null;
        var slope = xs.Zip(ys).Sum(p => (p.First - mx) * (p.Second - my)) / den;
        if (slope <= 1e-9)
            return null;
        return Math.Max(0, (1 - ys[^1]) / slope);
    }

    /// <summary>Hosts whose CPU or RAM reached the threshold (%) over the week, in history averages (like the node page), from highest peak to
    /// lowest.</summary>
    public static IReadOnlyList<ReportHostPeak> AboveThreshold(ReportView view, int thresholdPercent)
    {
        ArgumentNullException.ThrowIfNull(view);
        var threshold = thresholdPercent / 100d;
        var hosts = new List<ReportHostPeak>();
        foreach (var node in view.Data.Nodes)
        {
            if (node.Usage.GetValueOrDefault(ReportPeriod.Week) is not { } usage)
                continue;
            var cpu = Window(usage.Cpu, ReportPeriod.Week, view.Now);
            var mem = usage.MemTotal > 0 ? Window(usage.Mem, ReportPeriod.Week, view.Now).Select(s => s with { Avg = s.Avg / usage.MemTotal, Max = s.Max / usage.MemTotal }).ToList() : [];
            var cpuPeak = cpu.Count == 0 ? 0 : cpu.Max(s => s.Avg);
            var ramPeak = mem.Count == 0 ? 0 : mem.Max(s => s.Avg);
            if (cpuPeak < threshold && ramPeak < threshold)
                continue;
            var over = cpu.Concat(mem).Where(s => s.Avg >= threshold).ToList();
            var peak = cpuPeak >= ramPeak ? cpu.MaxBy(s => s.Avg)! : mem.MaxBy(s => s.Avg)!;
            var days = DaysAbove(over.Select(s => s.Time), view.Now);
            hosts.Add(new ReportHostPeak(node, cpuPeak, ramPeak, DateTimeOffset.FromUnixTimeSeconds(peak.Time), days));
        }

        return [.. hosts.OrderByDescending(h => Math.Max(h.CpuPeak, h.RamPeak))];
    }

    /// <summary>
    ///     Days of the week on which the threshold was crossed: 24 h slices counted from the start of the window, not
    ///     calendar dates: a 7-day window touches 8 dates, hence "8 days out of 7".
    /// </summary>
    public static int DaysAbove(IEnumerable<long> sampleTimes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sampleTimes);
        var start = (now - Length(ReportPeriod.Week)).ToUnixTimeSeconds();
        const long day = 24 * 3600;
        return sampleTimes.Select(t => Math.Clamp((t - start) / day, 0, 6)).Distinct().Count();
    }

    /// <summary>"mar. 14/10 à 14 h" (single peak), or "3 jours sur 7" when the threshold was crossed on several days.</summary>
    public static string When(ReportHostPeak host, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (host.DaysAbove >= 2)
            return string.Format(Culture, Messages.Rapport_JoursSur7, host.DaysAbove);
        var at = TimeZoneInfo.ConvertTime(host.PeakAt, zone);
        return string.Format(Culture, Messages.Rapport_PicLe, at.ToString("ddd dd/MM", Culture).Replace(" 0", " ", StringComparison.Ordinal), at.Hour);
    }

    /// <summary>The hungriest VMs: per datacenter (in datacenter order) or over the whole estate.</summary>
    public static IReadOnlyList<(ReportPlaceDto? Datacenter, IReadOnlyList<ReportHungryGuest> Guests)> Hungry(ReportView view, ReportBlockDto block)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(block);
        var count = Math.Clamp(block.Count, 1, 20);
        var guests = new List<ReportHungryGuest>();
        foreach (var guest in view.Data.Guests.Where(g => block.Datacenters.Count == 0 || block.Datacenters.Contains(g.DatacenterId)))
        {
            if (guest.Usage.GetValueOrDefault(block.Period) is not { } usage)
                continue;
            var cpu = Window(usage.Cpu, block.Period, view.Now);
            var mem = Window(usage.Mem, block.Period, view.Now);
            if (cpu.Count == 0 && mem.Count == 0)
                continue;
            var disk = Window(usage.Disk, block.Period, view.Now);
            guests.Add(new ReportHungryGuest(guest, Average(cpu) ?? 0, Peak(cpu) ?? 0, Average(mem) ?? 0, Peak(mem) ?? 0, usage.MemTotal, Average(disk) ?? 0,
                Peak(disk) ?? 0));
        }

        Func<ReportHungryGuest, double> key = block.Sort switch
        {
            ReportSort.Cpu => g => g.CpuAvg,
            ReportSort.Disk => g => g.DiskAvg,
            _ => g => g.MemAvg
        };
        if (!block.ByDatacenter)
            return [(null, [.. guests.OrderByDescending(key).Take(count)])];
        return
        [
            .. view.Data.Datacenters.Select(dc => (Datacenter: (ReportPlaceDto?)dc,
                    Guests: (IReadOnlyList<ReportHungryGuest>)[.. guests.Where(g => g.Guest.DatacenterId == dc.Id).OrderByDescending(key).Take(count)]))
                .Where(p => p.Guests.Count > 0)
        ];
    }

    /// <summary>VMs without a backup for more than the threshold (none first, then the oldest).</summary>
    public static IReadOnlyList<ReportNoBackupData> NoBackup(ReportView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var limit = view.Now - TimeSpan.FromHours(view.NoBackupHours);
        // The VM of a PBS server (same name) does not back itself up to itself: it is not quoted.
        var pbs = view.Data.PbsServers.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. view.Data.NoBackup.Where(n => !pbs.Contains(n.Name) && (n.LastBackup is not { } at || at < limit)).OrderBy(n => n.LastBackup ?? DateTimeOffset.MinValue).ThenBy(n => n.Name)];
    }

    /// <summary>"To do soon": storages soon full, packages and reboots, certificates, lab; most urgent first.</summary>
    public static IReadOnlyList<ReportTodo> Todo(ReportView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var todo = new List<ReportTodo>();
        foreach (var storage in view.Data.Storages.Where(s => s.Total > 0))
        {
            var series = Window(storage.History.GetValueOrDefault(ReportPeriod.Month) ?? storage.History.GetValueOrDefault(ReportPeriod.Week) ?? [],
                ReportPeriod.Month, view.Now).Select(s => s with { Avg = s.Avg / storage.Total, Max = s.Max / storage.Total }).ToList();
            // Full date given by the server (PBS) first, like Health; otherwise the slope of the month. A date already past (stable
            // or decreasing usage): stable, nothing to do.
            var days = storage.FullAt is { } full ? full > view.Now ? (double?)Math.Max(0, (full.Date - view.Now.Date).Days) : null : DaysToFull(series);
            if (days is { } d && d <= view.FullSoonDays)
            {
                todo.Add(new ReportTodo(string.Format(Culture, Messages.Rapport_Todo_PleinDans, Label(storage), Percent(storage.Used / storage.Total),
                    Math.Max(1, (int)Math.Round(d))), storage.Link, (int)d));
            }
        }

        if (view.Data.Packages > 0 || view.Data.RebootNodes.Count > 0)
        {
            var text = view.Data.RebootNodes.Count == 0
                ? string.Format(Culture, Messages.Rapport_Todo_Paquets, view.Data.Packages)
                : view.Data.Packages == 0
                    ? string.Format(Culture, Messages.Rapport_Todo_Redemarrer, ObjectList.Block(view.Data.RebootNodes))
                    : string.Format(Culture, Messages.Rapport_Todo_PaquetsEtRedemarrage, view.Data.Packages, ObjectList.Block(view.Data.RebootNodes));
            todo.Add(new ReportTodo(text, "/reports/updates", 60));
        }

        todo.AddRange(view.Data.PbsUpdates.Where(u => u.Packages > 0).Select(u =>
            new ReportTodo(string.Format(Culture, Messages.Rapport_Todo_PaquetsPbs, u.Name, u.Packages), AppLinks.Pbs(u.ServerId), 61)));
        todo.AddRange(view.Data.Findings.Where(f => f.Check == "certificate").Select(f => new ReportTodo(f.LocalTitle, f.Link, 40)));
        var labo = view.Data.Labo.Where(l => l.ExpiresAt <= view.Now + Length(ReportPeriod.Week)).ToList();
        if (labo.Count > 0)
        {
            todo.Add(new ReportTodo(labo.Count == 1
                ? string.Format(Culture, Messages.Rapport_Todo_LaboUn, labo[0].Name)
                : string.Format(Culture, Messages.Rapport_Todo_Labo, labo.Count), labo.Count == 1 ? labo[0].Link : "/lab", 50));
        }

        return [.. todo.OrderBy(t => t.Urgency)];
    }

    /// <summary>Rule-based recommendation: the most urgent thing to do, otherwise a critical point, otherwise a reassuring word.</summary>
    public static (string Text, string? Link) RuleRecommendation(ReportView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (Todo(view).FirstOrDefault(t => t.Urgency < 60) is { } urgent)
            return (string.Format(Culture, Messages.Rapport_Reco_Todo, urgent.Text), urgent.Link);
        if (view.Data.Findings.FirstOrDefault(f => f.Severity == HealthSeverity.Critical) is { } critical)
            return (string.Format(Culture, Messages.Rapport_Reco_Critique, critical.LocalTitle), critical.Link);
        var stats = Backups(view.Data, ReportPeriod.Week, view.Now);
        if (stats.Failed + stats.Missed > 0)
            return (string.Format(Culture, Messages.Rapport_Reco_Sauvegardes, stats.Failed + stats.Missed), AppLinks.BackupPlanner());
        if (Todo(view) is [var next, ..])
            return (string.Format(Culture, Messages.Rapport_Reco_Todo, next.Text), next.Link);
        return (Messages.Rapport_Reco_RienAFaire, null);
    }

    /// <summary>Displayed recommendation: that of the AI if it exists, otherwise the rule.</summary>
    public static (string Text, string? Link) Recommendation(ReportView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return string.IsNullOrWhiteSpace(view.AiRecommendation) ? RuleRecommendation(view) : (view.AiRecommendation.Trim(), "/health");
    }

    /// <summary>
    ///     Due sending slot (local time): the last set day and hour past, if past for less than <paramref name="window" /> (no
    ///     catching up of an old slot); null otherwise.
    /// </summary>
    public static DateTime? DueSlot(DateTime nowLocal, DayOfWeek day, int hour, TimeSpan window)
    {
        var back = ((int)nowLocal.DayOfWeek - (int)day + 7) % 7;
        var slot = nowLocal.Date.AddDays(-back).AddHours(Math.Clamp(hour, 0, 23));
        if (slot > nowLocal)
            slot = slot.AddDays(-7);
        return nowLocal - slot <= window ? slot : null;
    }

    /// <summary>Key of a slot: "2026-10-19T08".</summary>
    public static string SlotKey(DateTime slot) => slot.ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture);

    /// <summary>Key of an attempt of the slot: the first is the slot key, the following ones "clé#2", "clé#3".</summary>
    public static string AttemptKey(string slotKey, int attempt) => attempt <= 1 ? slotKey : string.Create(CultureInfo.InvariantCulture, $"{slotKey}#{attempt}");

    /// <summary>Is the <paramref name="stored" /> line an attempt of the <paramref name="slotKey" /> slot?</summary>
    public static bool IsAttemptOf(string stored, string slotKey) =>
        stored == slotKey || (stored is not null && stored.StartsWith(slotKey + "#", StringComparison.Ordinal));

    /// <summary>
    ///     Next attempt of a slot (3 attempts per slot, 15 min apart): null if the slot is sent, in progress or past at
    ///     go-live, if the attempts are used up or if the pause since the last one is not over; otherwise its key.
    /// </summary>
    /// <remarks><paramref name="failed" /> says whether a recorded outcome is a failure or a skipped sending (only those are retried).</remarks>
    public static string? NextAttempt(string slotKey, IReadOnlyList<(string Outcome, DateTimeOffset At)> attempts, Func<string, bool> failed, int maxAttempts,
        TimeSpan pause, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attempts);
        ArgumentNullException.ThrowIfNull(failed);
        if (attempts.Count == 0)
            return slotKey;
        if (attempts.Any(a => !failed(a.Outcome)) || attempts.Count >= Math.Max(1, maxAttempts) || now - attempts.Max(a => a.At) < pause)
            return null;
        return AttemptKey(slotKey, attempts.Count + 1);
    }

    /// <summary>"Ceph Paris" (storage of a datacenter) or "pbs1 › backups" (datastore of a PBS).</summary>
    public static string Label(ReportStorageData storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return storage.Kind == ReportStorageKind.Pbs ? $"{storage.PlaceName} › {storage.Name}" : $"{storage.Name} › {storage.PlaceName}";
    }

    /// <summary>"64 %" (fraction from 0 to 1, rounded).</summary>
    public static string Percent(double fraction) => DisplayFormat.WholePercent(fraction, clamp: false);

    /// <summary>"13,2" (bytes in GB, one decimal).</summary>
    public static string Gigabytes(double bytes) => (bytes / Gib).ToString(bytes / Gib >= 100 ? "0" : "0.0", Culture);

    private static IEnumerable<ReportStorageData> Storages(ReportDataDto data, IReadOnlySet<ReportStorageKind> kinds, string? place) =>
        data.Storages.Where(s => kinds.Contains(s.Kind) && (place is null || s.PlaceId == place));

    /// <summary>Series of several objects joined point by point (instants common to all, otherwise all instants).</summary>
    private static IReadOnlyList<ReportSample> Combine(IReadOnlyList<IReadOnlyList<ReportSample>> series, Func<IReadOnlyList<ReportSample>, double> avg,
        Func<IReadOnlyList<ReportSample>, double>? max = null)
    {
        var groups = series.SelectMany(s => s).GroupBy(s => s.Time).Select(g => g.ToList()).ToList();
        var full = groups.Where(g => g.Count == series.Count).ToList();
        return [.. (full.Count >= 2 ? full : groups).OrderBy(g => g[0].Time).Select(g => new ReportSample(g[0].Time, avg(g), (max ?? avg)(g)))];
    }
}
