using System.Globalization;

namespace Entities.Services;

/// <summary>Negotiated speed of the network cards of a node: reading of "nic-speeds" and displayed text.</summary>
public static class NicSpeedRules
{
    /// <summary>
    ///     Speed in Mb/s of each NIC, from the "nic=eno1 speed=10000" lines of the script; a speed of 0 (link down, unknown) or an
    ///     unreadable line is not included.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Parse(string? output)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !parts[0].StartsWith("nic=", StringComparison.Ordinal) || !parts[1].StartsWith("speed=", StringComparison.Ordinal))
                continue;
            var name = parts[0][4..];
            if (name.Length > 0 && int.TryParse(parts[1][6..], NumberStyles.None, CultureInfo.InvariantCulture, out var mbps) && mbps > 0)
                result[name] = mbps;
        }

        return result;
    }

    /// <summary>"10 Gb/s", "2.5 Gb/s", "100 Mb/s"; empty without a speed.</summary>
    public static string Text(int? mbps, IFormatProvider? culture = null)
    {
        if (mbps is not > 0 || mbps is not { } speed)
            return "";
        return speed >= 1000
            ? string.Create(culture ?? CultureInfo.CurrentCulture, $"{speed / 1000d:0.##} Gb/s")
            : string.Create(culture ?? CultureInfo.CurrentCulture, $"{speed} Mb/s");
    }
}
