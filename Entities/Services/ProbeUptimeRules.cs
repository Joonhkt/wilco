namespace Entities.Services;

/// <summary>Availability of a client over 30 days: average of its measured probes and the lowest one. Pure core, tested.</summary>
public static class ProbeUptimeRules
{
    /// <summary>
    ///     Simple average of the probes whose availability is known (0 to 1) and the lowest one named; null if none is measured.
    /// </summary>
    public static ProbeUptimeSummary? Summarize(IEnumerable<(string Name, double? Uptime)> probes)
    {
        var measured = probes.Where(p => p.Uptime is >= 0 and <= 1).Select(p => (p.Name, Uptime: p.Uptime!.Value)).ToList();
        if (measured.Count == 0)
            return null;
        var lowest = measured.MinBy(p => p.Uptime);
        return new ProbeUptimeSummary(measured.Average(p => p.Uptime), lowest.Name, lowest.Uptime, measured.Count);
    }
}

/// <summary>Average (0 to 1) of <paramref name="Count" /> measured probes, and the lowest.</summary>
public sealed record ProbeUptimeSummary(double Average, string LowestName, double Lowest, int Count);
