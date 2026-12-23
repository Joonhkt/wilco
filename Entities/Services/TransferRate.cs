
namespace Entities.Services;

/// <summary>Speed of a transfer (bytes per second) and remaining time.</summary>
public sealed record TransferEstimate(double BytesPerSecond, TimeSpan Remaining);

/// <summary>Average speed and remaining time of an upload (pure core): average since the start, nothing before one second.</summary>
public static class TransferRate
{
    public static TransferEstimate? Estimate(long sent, long total, TimeSpan elapsed)
    {
        if (sent <= 0 || elapsed < TimeSpan.FromSeconds(1))
            return null;
        var rate = sent / elapsed.TotalSeconds;
        return new TransferEstimate(rate, TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, total - sent) / rate)));
    }

    /// <summary>"1h05", "4 min", "35 s" (<see cref="Durations.Format(TimeSpan)" />).</summary>
    public static string Duration(TimeSpan span) => Durations.Format(span);
}
