namespace Entities.Services;

/// <summary>
///     Actual steps of the Logs reading ("more complete loading screens", like the usage analysis): reported to the
///     same tracking as the Load report (<c>LoadReportProgressStore</c>) and drawn by the same component (<c>LoadingRings</c>).
/// </summary>
public static class LogReadStepRules
{
    /// <summary>Connection: list of nodes, VMs and containers the person can read.</summary>
    public const string Sources = "sources";

    /// <summary>Reading of each source (progress = finished sources over requested sources).</summary>
    public const string Read = "read";

    /// <summary>Line analysis: period, levels, search, grouping of repeating lines.</summary>
    public const string Parse = "parse";

    /// <summary>Counting: tiles, histogram, Top 5, triggered alerts.</summary>
    public const string Count = "count";

    /// <summary>Number of steps of a reading.</summary>
    public const int Total = 4;

    /// <summary>Expected duration key (<c>LoadReportEtaStore</c>): the quick reading of the nodes does not mix with the full reading.</summary>
    public static string EtaKey(int hours, bool nodesOnly) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{hours}h{(nodesOnly ? "-noeuds" : "")}");
}
