namespace Entities.Services;

/// <summary>Sending of a live curve to the browser: the whole series (<c>reset</c>) or only the new points (<c>push</c>).</summary>
/// <remarks>
///     Short names ("e", "w"… once in JSON): the message goes out at each reading for each curve of the page. Times in Unix
///     milliseconds; points <c>[heure, valeur ou null, bulle ou null]</c> for the main series, <c>[heure, valeur ou null]</c> for the second one.
/// </remarks>
public sealed record LiveSparkPush(long E, long W, double T, int H, IReadOnlyList<object?[]> A, IReadOnlyList<object?[]> B, string? L);

/// <summary>
///     Live curve held by the browser: every second, the page sent back the whole drawing, all the
///     abscissas and all the tooltips of each curve. Here, what remains to be sent after a new reading.
/// </summary>
public static class LiveSparkDelta
{
    /// <summary>
    ///     Points of <paramref name="current" /> that follow those already sent; null when <paramref name="current" /> is not
    ///     <paramref name="sent" /> (trimmed at the start) followed by new points (history merged at a subscription, reading replaced at the same
    ///     time, order changed): everything must then be sent again.
    /// </summary>
    public static IReadOnlyList<LivePoint>? Added(IReadOnlyList<LivePoint> sent, IReadOnlyList<LivePoint> current)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(current);
        for (var i = 1; i < current.Count; i++)
        {
            if (current[i].At <= current[i - 1].At)
                return null;
        }

        if (sent.Count == 0)
            return current;
        var last = sent[^1].At;
        var kept = 0;
        while (kept < current.Count && current[kept].At <= last)
            kept++;
        if (kept > sent.Count)
            return null;
        var offset = sent.Count - kept;
        for (var i = 0; i < kept; i++)
        {
            if (current[i] != sent[offset + i])
                return null;
        }

        return kept == 0 ? current : [.. current.Skip(kept)];
    }

    /// <summary>Points of the window that ends at <paramref name="end" /> (those that <see cref="LivePlot.Trace" /> can draw).</summary>
    public static IReadOnlyList<LivePoint> Window(IReadOnlyList<LivePoint> points, DateTimeOffset end, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        var start = end - window;
        return [.. points.Where(p => p.At >= start && p.At <= end)];
    }

    /// <summary>Points ready to go: time in Unix milliseconds, value (null: hole), tooltip when <paramref name="tip" /> gives one.</summary>
    public static IReadOnlyList<object?[]> Payload(IReadOnlyList<LivePoint> points, Func<LivePoint, string?>? tip)
    {
        ArgumentNullException.ThrowIfNull(points);
        return
        [
            .. points.Select(p => tip is null
                ? new object?[] { p.At.ToUnixTimeMilliseconds(), Value(p) }
                : new object?[] { p.At.ToUnixTimeMilliseconds(), Value(p), tip(p) })
        ];

        static double? Value(LivePoint p) => p.Value is { } v && double.IsFinite(v) ? Math.Round(v, 6) : null;
    }
}
