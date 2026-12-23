using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Reports › Load and optimization, display: tested pure core (dates at server time, numbers, legend of the heat
///     map according to the consolidation, sort and badge of RAM per VM, coverage warning, figure of the tile). Facts, never
///     a recommendation.
/// </summary>
public static partial class LoadReportDisplay
{
    /// <summary>
    ///     Why "Chat with the AI" is grayed out: the real cause, in order; null: active.
    ///     <paramref name="aiAvailable" /> null: the state of the AI is not read yet. <paramref name="reading" />: a reading of the report is in
    ///     progress, it is what grays out the button (never "AI not configured" nor "no figures" during the reading).
    /// </summary>
    public static string? AiDisabledReason(bool? aiAvailable, LoadReportDto? report, bool reading = false) => aiAvailable switch
    {
        _ when reading => T("Lecture en cours"),
        null => T("Lecture de l'état de l'IA en cours"),
        false => T("L'IA n'est pas configurée : Paramètres › Santé › IA : explications"),
        _ when report is null => T("Lancez d'abord la lecture d'un datacenter"),
        _ when !report.Datacenters.Any(d => d.Capacity is not null) => T("Pas de chiffres de capacité pour ce datacenter (matériel des nœuds non lu)"),
        _ => null
    };

    /// <summary>Number of tints of the heat map (0: empty cell, 1 to 5: from the lightest to the darkest).</summary>
    public const int HeatLevels = 5;

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Time zone of the application: the one in which the API computes the periods and the heat map (<c>TimeProvider.LocalTimeZone</c>).</summary>
    public static TimeZoneInfo AppZone => TimeZoneInfo.Local;

    /// <summary>The instant at the time of <paramref name="zone" /> (the time zone of the application if not specified).</summary>
    public static DateTimeOffset InZone(DateTimeOffset value, TimeZoneInfo? zone = null) => TimeZoneInfo.ConvertTime(value, zone ?? AppZone);

    /// <summary>"server time (zone identifier)": the mention of the report times.</summary>
    public static string ZoneLabel(TimeZoneInfo? zone = null) => T("heure du serveur ({0})", (zone ?? AppZone).Id);

    /// <summary>"13/10 13:00", time of the zone; "—" without a date.</summary>
    public static string At(DateTimeOffset? value, TimeZoneInfo? zone = null) =>
        value is { } v ? InZone(v, zone).ToString("dd/MM HH:mm", _Culture) : "—";

    /// <summary>"13:42", time of the zone.</summary>
    public static string Time(DateTimeOffset value, TimeZoneInfo? zone = null) => InZone(value, zone).ToString("HH:mm", _Culture);

    /// <summary>"26/10/2026 at 13:42", time of the zone.</summary>
    public static string GeneratedAt(DateTimeOffset value, TimeZoneInfo? zone = null) => T("{0:dd/MM/yyyy} à {0:HH:mm}", InZone(value, zone));

    /// <summary>Number with at most <paramref name="decimals" /> decimals; "—" if missing.</summary>
    public static string Number(double? value, int decimals = 1) =>
        value is { } v ? v.ToString("0." + new string('#', Math.Max(0, decimals)), _Culture).TrimEnd('.', ',') : "—";

    /// <summary>Number with exactly <paramref name="decimals" /> decimals; "—" if missing.</summary>
    public static string Fixed(double? value, int decimals = 2) => value is { } v ? v.ToString("F" + decimals, _Culture) : "—";

    /// <summary>"12.4%" (value already in percent, from 0 to 100); "—" if missing.</summary>
    public static string Percent(double? value) => value is { } v ? v.ToString("0.0", _Culture) + DisplayFormat.PercentSign : "—";

    /// <summary>"2.7%" from a share from 0 to 1.</summary>
    public static string Share(double fraction) => (fraction * 100).ToString("0.0", _Culture) + DisplayFormat.PercentSign;

    /// <summary>"202%" from a ratio (2.02 = 202%); "—" without an allocated value.</summary>
    public static string Ratio(double? ratio) => ratio is { } r ? Math.Round(r * 100, MidpointRounding.AwayFromZero).ToString("0", _Culture) + DisplayFormat.PercentSign : "—";

    /// <summary>"8.06 GB" (bytes); "—" if missing.</summary>
    public static string Gib(double? bytes) => bytes is { } ? $"{DisplayFormat.Gib(bytes, "—", _Culture, "0.00")} {T("Go")}" : "—";

    /// <summary>"38 MiB/s".</summary>
    public static string Rate(long bytesPerSecond) => DisplayFormat.Bytes(bytesPerSecond) + "/s";

    /// <summary>"1,240 /s".</summary>
    public static string Iops(long operationsPerSecond) => operationsPerSecond.ToString("N0", _Culture) + "/s";

    /// <summary>"18 ms"; "—" if missing.</summary>
    public static string Millis(double? value) => value is { } v ? $"{v.ToString("0.#", _Culture)} ms" : "—";

    /// <summary>Duration in seconds, written as everywhere else.</summary>
    public static string Span(long seconds) => Durations.Format(seconds);

    /// <summary>
    ///     Heat map legend: a cell is the average of the points of the chosen series that fall in that slot ("Maximum" in
    ///     MAX, "Average" in AVERAGE), never "peak"; server time.
    /// </summary>
    public static string HeatLegend(string cf) => string.Equals(cf, "AVERAGE", StringComparison.OrdinalIgnoreCase)
        ? T("Moyenne de la série Moyenne dans chaque case, {0}. Plus foncé : plus de vCPU utilisés.", ZoneLabel())
        : T("Moyenne de la série Maximum dans chaque case, {0}. Plus foncé : plus de vCPU utilisés.", ZoneLabel());

    /// <summary>Tooltip of a cell: maximum of the cell, its date, number of points.</summary>
    public static string HeatTooltip(LoadHeatCellDto cell, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(cell);
        return T("{0} {1:00}:00 : moyenne {2} vCPU, maximum de la case {3} vCPU le {4}, {5} points",
            DayName(cell.Day), cell.Hour, Number(cell.Average, 2), Number(cell.Max, 2), At(cell.MaxAt, zone), cell.Points);
    }

    /// <summary>Short day name (0 = Sunday), in the interface language.</summary>
    public static string DayName(int day) => _Culture.DateTimeFormat.AbbreviatedDayNames[((day % 7) + 7) % 7];

    /// <summary>Days in display order: Monday first, Sunday last.</summary>
    public static IReadOnlyList<int> DayOrder { get; } = [1, 2, 3, 4, 5, 6, 0];

    /// <summary>Darkest cell.</summary>
    public static LoadHeatCellDto? Darkest(IReadOnlyList<LoadHeatCellDto> cells) => cells.Count == 0 ? null : cells.MaxBy(c => c.Average);

    /// <summary>Shade of a cell, from 1 (light) to <see cref="HeatLevels" /> (dark); 0 for a cell without any vCPU. Single-hue scale, from 0 to the darkest cell.</summary>
    public static int HeatLevel(double value, double max)
    {
        if (value <= 0 || max <= 0)
            return 0;
        return Math.Clamp((int)Math.Ceiling(value / max * HeatLevels), 1, HeatLevels);
    }

    /// <summary>VMs from the largest "peak / allocated" to the smallest (without a known allocation: at the end), then by peak.</summary>
    public static IReadOnlyList<LoadMemoryGuestDto> SortGuests(IEnumerable<LoadMemoryGuestDto> guests) =>
        [.. guests.OrderByDescending(g => g.PeakRatio ?? double.NegativeInfinity).ThenByDescending(g => g.Peak).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>"Measured > allocated" badge: the RRD peak exceeds the allocation by more than the report threshold (setting, 105% by default).</summary>
    public static bool AboveAllocated(LoadMemoryGuestDto guest, int thresholdPercent)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.PeakRatio is { } ratio && ratio * 100 > thresholdPercent;
    }

    /// <summary>"3 of 672": RRD points above the threshold out of the total read.</summary>
    public static string PointsAbove(LoadMemoryGuestDto guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return T("{0} sur {1}", guest.PointsAbove, guest.Points);
    }

    /// <summary>"Xeon Gold 6330, 2.0 GHz": model without brand or "CPU" mention, nominal frequency (otherwise the current one); "—" without a processor read.</summary>
    public static string CpuText(NodeHardwareSpecs? specs)
    {
        if (specs?.Cpu is not { } cpu)
            return "—";
        var model = ShortCpuModel(cpu.Model);
        var mhz = cpu.NominalMhz ?? cpu.CurrentMhz;
        var frequency = mhz is > 0 ? Fixed(mhz / 1000, 1) + " GHz" : null;
        var text = string.Join(", ", new[] { model, frequency }.Where(p => !string.IsNullOrEmpty(p)));
        return text.Length == 0 ? "—" : text;
    }

    /// <summary>"Intel(R) Xeon(R) Gold 6330 CPU @ 2.00GHz" becomes "Xeon Gold 6330"; "AMD EPYC 7543 32-Core Processor" becomes "EPYC 7543".</summary>
    public static string? ShortCpuModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var text = ModelNoise().Replace(model, " ");
        text = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? model.Trim() : text;
    }

    [GeneratedRegex(@"\((R|TM)\)|@\s*[\d.,]+\s*[GM]Hz|\b\d+-Core Processor\b|\bProcessor\b|\bCPU\b|^\s*(Intel|AMD)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModelNoise();

    /// <summary>"DDR4 3200 · 8 / 16 modules" (type, speed in MT/s, then populated modules over slots when they are read); "—" when IPMI does not give them.</summary>
    public static string RamText(NodeHardwareSpecs? specs)
    {
        var kind = RamKind(specs);
        return kind != "—" && specs?.Ram?.Slots is { Count: > 0 } slots
            ? $"{kind} · {T("{0} / {1} barrettes", slots.Count(s => s.Populated), specs.Ram.SlotsTotal ?? slots.Count)}"
            : kind;
    }

    /// <summary>"DDR4 3200" (type and speed in MT/s); "—" when neither IPMI nor dmidecode gives them.</summary>
    private static string RamKind(NodeHardwareSpecs? specs)
    {
        if (specs?.Ram is not { } ram || (string.IsNullOrWhiteSpace(ram.Type) && ram.SpeedMtPerSecond is not > 0))
            return "—";
        return ram.Type is { Length: > 0 } type
            ? ram.SpeedMtPerSecond is > 0 ? $"{type} {ram.SpeedMtPerSecond}" : type
            : $"{ram.SpeedMtPerSecond} MT/s";
    }

    /// <summary>One memory slot per line: "DIMM_A1: 32 GB DDR4 2933 MT/s"; empty: "DIMM_B2: empty".</summary>
    private static string SlotLine(NodeRamSlot slot) => slot.Populated
        ? $"{slot.Locator} : " + string.Join(" ", new[] { slot.SizeBytes is > 0 ? DisplayFormat.Bytes(slot.SizeBytes.Value) : null, slot.Type, slot.SpeedMtPerSecond is > 0 ? $"{slot.SpeedMtPerSecond} MT/s" : null }
            .Where(p => !string.IsNullOrWhiteSpace(p)))
        : $"{slot.Locator} : {T("vide")}";

    /// <summary>"2 NVMe, 4 SATA or SAS": number of disks per kind, NVMe first; "—" without a disk read.</summary>
    public static string DisksText(NodeHardwareSpecs? specs)
    {
        if (specs?.Disks is not { Count: > 0 } disks)
            return "—";
        string[] order = ["NVMe", "SATA", "SAS", "SATA ou SAS", "HDD"];
        var groups = disks.GroupBy(d => string.IsNullOrWhiteSpace(d.Kind) ? "?" : d.Kind!)
            .OrderBy(g => Array.IndexOf(order, g.Key) is var i and >= 0 ? i : order.Length).ThenBy(g => g.Key, StringComparer.Ordinal);
        return string.Join(", ", groups.Select(g => $"{g.Count()} {(g.Key == "?" ? "—" : g.Key == "SATA ou SAS" ? T("SATA ou SAS") : g.Key)}"));
    }

    /// <summary>Tooltip of the CPU column: full model, sockets, cores, threads, frequencies.</summary>
    public static string CpuTooltip(NodeHardwareSpecs? specs)
    {
        if (specs?.Cpu is not { } cpu)
            return "";
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(cpu.Model))
            lines.Add(cpu.Model.Trim());
        if (cpu.Sockets > 0 || cpu.Cores > 0 || cpu.Threads > 0)
            lines.Add(T("{0} socket(s), {1} cœurs par socket, {2} threads", cpu.Sockets, cpu.Cores, cpu.Threads));
        if (cpu.NominalMhz is > 0)
            lines.Add(T("Fréquence nominale : {0} GHz", Fixed(cpu.NominalMhz / 1000, 2)));
        if (cpu.CurrentMhz is > 0)
            lines.Add(T("Fréquence courante : {0} GHz", Fixed(cpu.CurrentMhz / 1000, 2)));
        return string.Join('\n', lines);
    }

    /// <summary>Tooltip of the RAM column: total, modules, one slot per line when they are read, type and speed.</summary>
    public static string RamTooltip(NodeHardwareSpecs? specs)
    {
        if (specs?.Ram is not { } ram)
            return "";
        var lines = new List<string> { DisplayFormat.Bytes(ram.TotalBytes) };
        if (ram.Modules is > 0)
            lines.Add(T("{0} barrettes", ram.Modules));
        if (ram.Slots is { Count: > 0 } slots)
            lines.AddRange(slots.Select(SlotLine));
        lines.Add(RamKind(specs) == "—" ? T("Type et vitesse : IPMI non lu") : T("Type et vitesse : {0}", RamKind(specs)));
        return string.Join('\n', lines);
    }

    /// <summary>Tooltip of the Disks column: one line per disk (name, kind, size, model).</summary>
    public static string DisksTooltip(NodeHardwareSpecs? specs) =>
        specs?.Disks is not { Count: > 0 } disks
            ? ""
            : string.Join('\n', disks.Select(d => string.Join(" ", new[] { d.Name, d.Kind, DisplayFormat.Bytes(d.SizeBytes), d.Model }.Where(p => !string.IsNullOrWhiteSpace(p)))));

    /// <summary>VM status, as Proxmox gives it.</summary>
    public static string GuestStatus(string status) => status switch
    {
        "running" => T("En marche"),
        "stopped" => T("Arrêtée"),
        "paused" => T("En pause"),
        "" => "—",
        _ => status
    };

    /// <summary>The history covers less than the requested period: the warning, or null.</summary>
    public static string? CoverageWarning(LoadDatacenterDto dc) => dc is { CoverageShort: true } ? T("L'historique couvre moins que la période demandée.") : null;

    /// <summary>"28 days of the 30 requested. The first point dates from 28/09 at 14:00."</summary>
    public static string CoverageDetail(LoadDatacenterDto dc, long requestedSeconds, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(dc);
        var text = T("{0} sur {1} demandés.", Span(dc.CoveredSeconds), Span(requestedSeconds));
        return dc.CoveredFrom is { } from ? text + " " + T("Le premier point date du {0}.", T("{0:dd/MM} à {0:HH:mm}", InZone(from, zone))) : text;
    }

    /// <summary>"28/09 14:00 → 26/10 13:00"; "—" without a point.</summary>
    public static string Covered(LoadDatacenterDto dc) =>
        dc.CoveredFrom is { } from && dc.CoveredTo is { } to ? $"{At(from)} → {At(to)}" : "—";

    /// <summary>Number of points per series covered, from the actual step; null without a step.</summary>
    public static long? PointsPerSeries(LoadDatacenterDto dc) => dc.StepSeconds is > 0 and var step ? dc.CoveredSeconds / step + 1 : null;

    /// <summary>Duration requested by the period ("30 days").</summary>
    public static string TimeframeLabel(string timeframe) => timeframe switch
    {
        "hour" => T("Heure@@durée"),
        "day" => T("Jour"),
        "week" => T("Semaine"),
        "month" => T("Mois@@durée"),
        "year" => T("Année"),
        _ => timeframe
    };

    /// <summary>Consolidation: "Maximum" or "Average".</summary>
    public static string CfLabel(string cf) => string.Equals(cf, "AVERAGE", StringComparison.OrdinalIgnoreCase) ? T("Moyenne") : T("Maximum");

    /// <summary>"Before / after" warning: the baseline was taken over another period or another value (Average / Maximum) than the displayed report; null if they match.</summary>
    public static string? ReferencePeriodWarning(string referenceTimeframe, string referenceCf, string timeframe, string cf) =>
        string.Equals(referenceTimeframe, timeframe, StringComparison.OrdinalIgnoreCase) && string.Equals(referenceCf, cf, StringComparison.OrdinalIgnoreCase)
            ? null
            : T("Référence prise sur {0}, {1} : comparez sur la même période.", TimeframeLabel(referenceTimeframe).ToLowerInvariant(), CfLabel(referenceCf).ToLowerInvariant());

    /// <summary>Note under the Maximum consolidation: the sum of vCPUs is an upper bound; null in Average.</summary>
    public static string? UpperBoundNote(string cf) => string.Equals(cf, "AVERAGE", StringComparison.OrdinalIgnoreCase) ? null : T("somme = majorant");

    /// <summary>Note under the vCPUs and under the RAM.</summary>
    public static string MigrationNote => T("Les VM sont comptées sur leur nœud actuel (migrations).");

    /// <summary>Home page tile: "4.3" + "vCPU out of 12 cores", for the datacenter with the highest peak (never a sum across datacenters).</summary>
    public sealed record LoadTile(string Value, string Label, string Datacenter, DateTimeOffset? At)
    {
        /// <summary>"4.3 vCPU out of 12 cores".</summary>
        public string Figure => $"{Value} {Label}";
    }

    /// <summary>Figure of the tile; null without a peak.</summary>
    public static LoadTile? Tile(LoadReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var best = report.Datacenters.Where(d => d.Error is null && d.Cluster.PeakVcpu > 0).OrderByDescending(d => d.Cluster.PeakVcpu).FirstOrDefault();
        return best is null ? null : new LoadTile(Number(best.Cluster.PeakVcpu), T("vCPU sur {0} cœurs", Number(best.Cluster.Cores)), best.DatacenterName, best.Cluster.PeakAt);
    }

    /// <summary>Number of saturated VMs and of VMs whose RRD exceeds the allocation, over all datacenters read (two counters, not a sum of load).</summary>
    public static (int Saturated, int AboveAllocated) Counts(LoadReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var read = report.Datacenters.Where(d => d.Error is null).ToList();
        return (read.Sum(d => d.Saturated.Count), read.Sum(d => d.MemoryAboveAllocated.Count));
    }
}
