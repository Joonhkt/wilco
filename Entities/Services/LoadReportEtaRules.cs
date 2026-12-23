namespace Entities.Services;

/// <summary>Expected duration of the Load report: median of the last actual durations of the same reading, otherwise the default duration.</summary>
public static class LoadReportEtaRules
{
    /// <summary>Number of durations kept per key.</summary>
    public const int Kept = 5;

    /// <summary>Key of a reading: datacenter (or "*" for all), period, forced reread or not.</summary>
    public static string Key(string? datacenter, string timeframe, bool refresh) =>
        string.Join('|', string.IsNullOrWhiteSpace(datacenter) ? "*" : datacenter.Trim(), timeframe, refresh ? "refresh" : "read");

    /// <summary>Adds a duration and keeps only the last <see cref="Kept" />.</summary>
    public static IReadOnlyList<double> Add(IReadOnlyList<double> history, double seconds)
    {
        var list = history.ToList();
        list.Add(Math.Max(0, seconds));
        return list.Count > Kept ? list.GetRange(list.Count - Kept, Kept) : list;
    }

    /// <summary>Median of the kept durations; without history, <paramref name="defaultSeconds" />. At least 1 s.</summary>
    public static double Seconds(IReadOnlyList<double> history, double defaultSeconds)
    {
        if (history.Count == 0)
            return Math.Max(1, defaultSeconds);
        var sorted = history.Order().ToList();
        var middle = sorted.Count / 2;
        var median = sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
        return Math.Max(1, median);
    }

    /// <summary>Bar progress (0 to 0.95): smooth curve based on elapsed time over the expected duration; 100% is only reached on the response.</summary>
    public static double Fraction(double elapsedSeconds, double expectedSeconds) =>
        0.95 * (1 - Math.Exp(-1.6 * Math.Max(0, elapsedSeconds) / Math.Max(1, expectedSeconds)));

    /// <summary>Remaining seconds to announce, rounded up; null when the expected duration is exceeded.</summary>
    public static int? RemainingSeconds(double elapsedSeconds, double expectedSeconds) =>
        elapsedSeconds >= expectedSeconds ? null : (int)Math.Ceiling(expectedSeconds - Math.Max(0, elapsedSeconds));
}

/// <summary>Loading steps of the Load report: four per datacenter (RRD, hardware, Ceph, storages), then the report computation.</summary>
public static class LoadReportStepRules
{
    public const string Rrd = "rrd";
    public const string Hardware = "hardware";
    public const string Ceph = "ceph";
    public const string Storages = "storages";
    public const string Report = "report";

    /// <summary>Steps per datacenter.</summary>
    public const int PerDatacenter = 4;

    /// <summary>Number of steps of a reading of <paramref name="datacenters" /> datacenters.</summary>
    public static int Total(int datacenters) => Math.Max(0, datacenters) * PerDatacenter + 1;

    /// <summary>The datacenter name is shown as soon as there are several.</summary>
    public static bool NamesDatacenter(int total) => total > PerDatacenter + 1;

    /// <summary>Progress of the whole report (0 to 100): finished steps plus the share of the current step; 100 is only reached at the end.</summary>
    public static int Overall(int step, int total, double stepFraction)
    {
        if (total <= 0)
            return 0;
        var done = Math.Clamp(step - 1, 0, total - 1) + Math.Clamp(stepFraction, 0, 1);
        return (int)Math.Min(99, Math.Round(done / total * 100));
    }
}
