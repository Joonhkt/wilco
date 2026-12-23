using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.Api.Proxmox;

/// <summary>Reading of <c>chronyc tracking</c> (pure core): offset of a node's clock from its time source, in milliseconds.</summary>
public static partial class ChronyRules
{
    /// <summary>
    ///     "System time : 0.000012345 seconds fast of NTP time": positive if the clock is fast, negative if it is slow; null if the line
    ///     is missing or cannot be read.
    /// </summary>
    public static double? OffsetMilliseconds(string? output)
    {
        if (string.IsNullOrEmpty(output))
            return null;
        var match = SystemTime().Match(output);
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            return null;
        var ms = seconds * 1000;
        return match.Groups[2].Value == "slow" ? -ms : ms;
    }

    /// <summary>Offset beyond which Ceph complains (MON_CLOCK_SKEW, 50 ms by default).</summary>
    public static bool ExceedsCeph(double offsetMs, int thresholdMs) => Math.Abs(offsetMs) > thresholdMs;

    [GeneratedRegex(@"^System time\s*:\s*([0-9.]+)\s+seconds\s+(fast|slow)\b", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SystemTime();
}
