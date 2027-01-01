using System.Globalization;
using Entities.Localization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Display formats (bytes, duration, percentage) in French, shared by the pages.</summary>
public static class DisplayFormat
{
    /// <summary>
    ///     French "de" elided before a vowel: "d'Éole Énergie", "d'ACME Industrie", but "de Boréal Distribution" (h and y keep
    ///     "de").
    /// </summary>
    public static string Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        // In English, the translated text already carries "of {0}": the name alone ("the VMs of Delta Santé", never "of de Delta").
        if (Entities.Localization.Text.IsEnglish)
            return name.TrimStart();
        var first = name.TrimStart().Normalize(System.Text.NormalizationForm.FormD).FirstOrDefault();
        return first != default && "aeiouAEIOU".Contains(first, StringComparison.Ordinal) ? "d'" + name.TrimStart() : "de " + name;
    }

    /// <summary>"PBS Paris" as is, "backup-01" → "PBS backup-01": never "PBS PBS Paris".</summary>
    public static string Pbs(string name) =>
        name.StartsWith("PBS", StringComparison.OrdinalIgnoreCase) ? name : "PBS " + name;

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Percent sign of the language: "36 %" in French, "36%" in English.</summary>
    /// <summary>French-style integer with thousands separator ("25 549", narrow non-breaking space; "25,549" in English).</summary>
    public static string Count(long value) => value.ToString("N0", _Culture);

    public static string PercentSign => Entities.Localization.Text.IsEnglish ? "%" : " %";
    private static readonly string[] _Units = ["o", "Ko", "Mo", "Go", "To", "Po"];

    /// <summary>Rank of the binary unit of a quantity (0: o, 1: Ko… 5: Po), and its factor.</summary>
    private static (int Unit, double Divisor) UnitOf(double bytes)
    {
        var unit = 0;
        for (var scaled = bytes; scaled >= 1024 && unit < _Units.Length - 1; scaled /= 1024)
            unit++;
        return (unit, Math.Pow(1024, unit));
    }

    /// <summary>Bytes in a readable binary unit: 1 536 → "1,5 Ko", 53 687 091 200 → "50,0 Go".</summary>
    public static string Bytes(long bytes)
    {
        if (bytes <= 0)
            return "0 " + Text.T("o");

        var (unit, divisor) = UnitOf(bytes);
        return unit == 0
            ? string.Create(_Culture, $"{bytes} {Text.T("o")}")
            : string.Create(_Culture, $"{bytes / divisor:0.0} {Text.T(_Units[unit])}");
    }

    /// <summary>
    ///     Bytes of a tool that counts in decimal (Docker: "1.3GB" = 1.3e9 bytes) displayed as the tool writes them: 1 300 000 000 → "1,3 Go".
    /// </summary>
    public static string DecimalBytes(long bytes)
    {
        if (bytes <= 0)
            return "0 " + Text.T("o");

        var unit = 0;
        for (var scaled = (double)bytes; scaled >= 1000 && unit < _Units.Length - 1; scaled /= 1000)
            unit++;
        return unit == 0
            ? string.Create(_Culture, $"{bytes} {Text.T("o")}")
            : string.Create(_Culture, $"{bytes / Math.Pow(1000, unit):0.0} {Text.T(_Units[unit])}");
    }

    /// <summary>Short amount: "58 GB", "2.5 GB" (one decimal only below 10), "0 B".</summary>
    public static string Amount(long bytes) => Amounts([bytes]);

    /// <summary>
    ///     Quantities in the same unit, given by the largest: [190 GiB, 190 GiB] → "190 + 190 Go", [332 GiB] → "332 Go";
    ///     a decimal only below 10 ("2,5 Go").
    /// </summary>
    public static string Amounts(IReadOnlyList<long> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var (unit, divisor) = UnitOf(values.Count == 0 ? 0 : values.Max());
        return string.Join(" + ", values.Select(v =>
        {
            var value = Math.Max(0, v) / divisor;
            return value.ToString(unit > 0 && value is > 0 and < 10 ? "0.#" : "0", _Culture);
        })) + " " + Text.T(_Units[unit]);
    }

    /// <summary>
    ///     Quantity displayed by <see cref="Amount" /> in the singular (less than 2 once rounded: "1 Go ne tient", "1,5 Go ne tient",
    ///     "2 Go ne tiennent"): agreement of the French verb that follows it.
    /// </summary>
    public static bool AmountIsSingular(long bytes)
    {
        var (unit, divisor) = UnitOf(Math.Max(0, bytes));
        var value = Math.Max(0, bytes) / divisor;
        return Math.Round(value, unit > 0 && value is > 0 and < 10 ? 1 : 0) < 2;
    }

    /// <summary>RAM given in MB: in MB below 1 GB ("512 Mo"), otherwise in GB ("1,5 Go").</summary>
    public static string MemoryMb(long megabytes) => megabytes < 1024
        ? $"{megabytes.ToString(_Culture)} {Text.T("Mo")}"
        : $"{(megabytes / 1024.0).ToString("0.#", _Culture)} {Text.T("Go")}";

    /// <summary>
    ///     Bytes in GiB without the unit, in the given culture: "8,1" ("0.#" format by default); <paramref name="missing" /> when the
    ///     value is missing.
    /// </summary>
    public static string Gib(double? bytes, string missing, IFormatProvider culture, string format = "0.#") =>
        bytes is { } b ? GibValue(b).ToString(format, culture) : missing;

    /// <summary>Bytes in GiB (number), without formatting.</summary>
    public static double GibValue(double bytes) => bytes / ByteUnits.Gib;

    /// <summary>MB in GB, without the unit: "22" for 22 528 MB, "1,5" for 1 536 MB (a decimal only if the division is not exact).</summary>
    public static string GbFromMb(long megabytes) => (megabytes / 1024.0).ToString(megabytes % 1024 == 0 ? "0" : "0.#", _Culture);

    /// <summary>
    ///     Gap between two percentages, in points (not in %): 0.556 → "55,6 points". For a RAM gap between nodes, a threshold in points;
    ///     <paramref name="decimals" /> set to false for an integer ("56 points").
    /// </summary>
    public static string Points(double fraction, bool decimals = true) =>
        string.Format(_Culture, Messages.Format_Points, (Math.Abs(fraction) * 100).ToString(decimals ? "0.0" : "0", _Culture));

    /// <summary>0..1 fraction as a percentage: 0.283 → "28,3 %".</summary>
    public static string Percent(double fraction) => string.Create(_Culture, $"{Math.Clamp(fraction, 0, 1) * 100:0.0}{PercentSign}");

    /// <summary>
    ///     Fraction as an integer percentage: 0.283 → "28 %". Clamped to 0..100 % by default; <paramref name="clamp" /> set to false for an
    ///     overallocation or a rise beyond 100 %. A half rounds up (12.5 → "13 %"), as everywhere in the interface.
    /// </summary>
    public static string WholePercent(double fraction, bool clamp = true) =>
        string.Create(_Culture, $"{Math.Round((clamp ? Math.Clamp(fraction, 0, 1) : fraction) * 100, MidpointRounding.AwayFromZero):0}{PercentSign}");

    /// <summary>A percentage already in 0..100 (a value read as is): 28 → "28 %"; without a hand-written "%", which does not follow the language.</summary>
    public static string WholePercentOf100(double percent) => WholePercent(percent / 100.0, clamp: false);

    /// <summary>CSS width of a bar (invariant culture, clamped): 0.425 → "42.5%".</summary>
    public static string CssWidth(double fraction) => string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(fraction, 0, 1) * 100:0.#}%");

    /// <summary>
    ///     Short percentage of a big figure: integer from 10 % up (0.234 → "23 %"), one decimal below, without ",0"
    ///     (0.004 → "0,4 %", 0.02 → "2 %").
    /// </summary>
    public static string CompactPercent(double fraction)
    {
        var percent = Math.Clamp(fraction, 0, 1) * 100;
        return percent >= 10
            ? string.Create(_Culture, $"{Math.Round(percent, MidpointRounding.AwayFromZero):0}{PercentSign}")
            : string.Create(_Culture, $"{Math.Round(percent, 1, MidpointRounding.AwayFromZero):0.#}{PercentSign}");
    }

    /// <summary>used/total ratio as a percentage, 0 if total is zero.</summary>
    public static double Ratio(long used, long total) => total <= 0 ? 0 : Math.Clamp((double)used / total, 0, 1);

    /// <summary>Uptime (<see cref="Durations.Format(TimeSpan)" />): "42j 3h04", "5h12", "3 min"; "—" if zero.</summary>
    public static string Uptime(long seconds)
    {
        if (seconds <= 0)
            return "—";

        return Durations.Format(seconds);
    }

    /// <summary>
    ///     CSS level class of a gauge: critical, alert or ok, at the "Gauges in orange / in red" thresholds (70 / 90 % by default,
    ///     <see cref="UsageThresholds.Current" />).
    /// </summary>
    public static string UsageLevel(double fraction) => UsageThresholds.Current.Level(fraction);

    /// <summary>Short local date: "11/09/2026 23:32:30".</summary>
    public static string DateTime(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", _Culture);

    /// <summary>Local date: "11/09/2026".</summary>
    public static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yyyy", _Culture);

    /// <summary>Day (without time): "11/09/2026".</summary>
    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", _Culture);

    /// <summary>Local day and month: "11/09".</summary>
    public static string ShortDate(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM", _Culture);

    /// <summary>Local day, month and two-digit year: "09/11/25" (axis of a one-year period).</summary>
    public static string ShortDateYear(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yy", _Culture);

    /// <summary>Local time: "23:32".</summary>
    public static string Time(DateTimeOffset value) => value.ToLocalTime().ToString("HH:mm", _Culture);

    /// <summary>Local day, month, year and time, without seconds: "11/09/2026 23:32".</summary>
    public static string DateTimeMinutes(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", _Culture);

    /// <summary>Like <see cref="DateTimeMinutes(DateTimeOffset)" />, <paramref name="missing" /> when the date is not known.</summary>
    public static string DateTimeMinutes(DateTimeOffset? value, string missing) => value is { } known ? DateTimeMinutes(known) : missing;

    /// <summary>Local time if it is today ("14:02"), otherwise day, month and time ("16/10 14:02"): a time alone would be read as today's.</summary>
    public static string TimeOrDate(DateTimeOffset value, DateTimeOffset? now = null)
    {
        var local = value.ToLocalTime();
        return local.Date == (now ?? DateTimeOffset.Now).ToLocalTime().Date ? Time(value) : ShortDateTime(value);
    }

    /// <summary>Local abbreviated day and time: "lun. 14:05" (tick of a 24 h axis).</summary>
    public static string DayTime(DateTimeOffset value) => value.ToLocalTime().ToString("ddd HH:mm", _Culture);

    /// <summary>Local time to the second: "23:32:30".</summary>
    public static string TimeSeconds(DateTimeOffset value) => value.ToLocalTime().ToString("HH:mm:ss", _Culture);

    /// <summary>Local day, month and time: "11/09 23:32".</summary>
    public static string ShortDateTime(DateTimeOffset value) => value.ToLocalTime().ToString(NextYear(value) ? "dd/MM/yyyy HH:mm" : "dd/MM HH:mm", _Culture);

    /// <summary>Next run of a schedule: "dim. 03/01 02:00", with the year when it is not the current one.</summary>
    public static string NextRun(DateTimeOffset value) => value.ToLocalTime().ToString(NextYear(value) ? "ddd dd/MM/yyyy HH:mm" : "ddd dd/MM HH:mm", _Culture);

    /// <summary>A date to come after December 31: without its year, "02/01" reads as a day already past.</summary>
    private static bool NextYear(DateTimeOffset value) => value.ToLocalTime().Year > DateTimeOffset.Now.Year;

    /// <summary>Local date and time, to the minute: "11/09/2026 23:32".</summary>
    public static string DateMinutes(DateTimeOffset value) => value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", _Culture);

    /// <summary>
    ///     Day and time in the person's language: "03/10 à 14:20", "03/10 at 14:20"; the year is said as soon as it is not the current
    ///     year ("31/12/2027 à 03:00": a distant schedule or an old connection read as from this year).
    /// </summary>
    public static string DayAt(DateTimeOffset value) => DayAt(value, DateTimeOffset.Now);

    /// <summary>Like <see cref="DayAt(DateTimeOffset)" />, the current year being that of <paramref name="now" />.</summary>
    public static string DayAt(DateTimeOffset value, DateTimeOffset now) =>
        value.ToLocalTime().Year == now.ToLocalTime().Year ? Text.T("{0:dd/MM} à {0:HH:mm}", value.ToLocalTime()) : DateAt(value);

    /// <summary>Full date and time in the person's language: "03/10/2026 à 14:20".</summary>
    public static string DateAt(DateTimeOffset value) => Text.T("{0:dd/MM/yyyy} à {0:HH:mm}", value.ToLocalTime());

    /// <summary>
    ///     System of a VM (QEMU ostype: l26, win11...) or of a container (debian, ubuntu...) in plain words; null if not provided.
    /// </summary>
    public static string? OsType(string? osType) => osType switch
    {
        null or "" => null,
        "l26" => "Linux",
        "l24" => "Linux 2.4",
        "win11" => "Windows 11 / 2022 / 2025",
        "win10" => "Windows 10 / 2016 / 2019",
        "win8" => "Windows 8 / 2012",
        "win7" => "Windows 7 / 2008 R2",
        "wvista" => "Windows Vista / 2008",
        "w2k8" => "Windows 2008",
        "w2k3" => "Windows 2003",
        "wxp" => "Windows XP",
        "w2k" => "Windows 2000",
        "solaris" => "Solaris",
        "other" => Messages.Ui_Os_Other,
        _ => char.ToUpperInvariant(osType[0]) + osType[1..]
    };
}
