namespace Entities.Services;

/// <summary>MCP tools "Reads: VMs and CTs": the lists read over time (measurement points, log) show the most recent ones.</summary>
public static partial class InfraMcpRules
{
    /// <summary>The last lines of a list ordered from the oldest to the most recent (measurements, firewall log), one line each.</summary>
    public static string LectRecent<T>(IReadOnlyCollection<T> items, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        return LectGeneric(items.Count > limit ? [.. items.TakeLast(limit)] : items, limit);
    }
}
