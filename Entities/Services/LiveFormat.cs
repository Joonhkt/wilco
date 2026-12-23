using System.Globalization;
using Entities.Localization;

namespace Entities.Services;

/// <summary>Values of the live curves, in the person's language: percentage, throughput, IOPS, latency, time of a point.</summary>
public static class LiveFormat
{
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>Fraction as a short percentage: "78%", "1.3%".</summary>
    public static string Percent(double fraction) => DisplayFormat.CompactPercent(fraction);

    /// <summary>Throughput in bytes per second: "120.0 MB/s", "0 B/s".</summary>
    /// <remarks>Under 10 B/s, one decimal if it matters (the middle line of a 1 B/s scale says "0.5 B/s", never "0 B/s").</remarks>
    public static string Rate(double bytesPerSecond) => bytesPerSecond is > 0 and < 10
        ? string.Create(Culture, $"{Math.Round(bytesPerSecond, 1):0.#} {Text.T("o")}/s")
        : DisplayFormat.Bytes((long)Math.Max(0, bytesPerSecond)) + "/s";

    /// <summary>
    ///     Tick of a throughput axis, written in the unit of the top of the axis and without a useless decimal: "1 MB/s" at the top, "0.5 MB/s" in
    ///     the middle (never "512.0 KB/s" under "1.0 MB/s"); top of the axis under 1 KB/s, or value under 10 B/s (zero included): like <see cref="Rate" />.
    /// </summary>
    public static string RateTick(double bytesPerSecond, double top)
    {
        if (bytesPerSecond < 10 || !double.IsFinite(top) || top < 1024)
            return Rate(bytesPerSecond);
        var unit = 1d;
        while (top >= unit * 1024)
            unit *= 1024;
        var name = DisplayFormat.Bytes((long)top);
        return string.Create(Culture, $"{bytesPerSecond / unit:0.#} {name[(name.LastIndexOf(' ') + 1)..]}/s");
    }

    /// <summary>Operations per second: "4,360 IOPS".</summary>
    /// <remarks>Under 10, one decimal if it matters: "0.5 IOPS" (middle line of a scale of 1), never "0 IOPS" for half an operation.</remarks>
    public static string Iops(double perSecond) => perSecond is > 0 and < 10
        ? string.Create(Culture, $"{Math.Round(perSecond, 1):0.#} IOPS")
        : string.Create(Culture, $"{Math.Round(Math.Max(0, perSecond)):N0} IOPS");

    /// <summary>Latency: "9 ms", "0.8 ms".</summary>
    public static string Milliseconds(double ms) =>
        ms >= 10 ? string.Create(Culture, $"{Math.Round(ms):0} ms") : string.Create(Culture, $"{Math.Round(ms, 1):0.#} ms");

    /// <summary>Local time of a point: "14:20:03".</summary>
    public static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss", Culture);

    /// <summary>Missing value: "—".</summary>
    public static string Or(double? value, Func<double, string> format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return value is { } v ? format(v) : "—";
    }

    /// <summary>"120.0 MB/s" → ("120.0", "MB/s"): the figure big, the unit small; without a space, the unit is empty.</summary>
    public static (string Number, string Unit) Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var at = text.LastIndexOf(' ');
        return at > 0 ? (text[..at], text[(at + 1)..]) : (text, "");
    }

    /// <summary>"5 min", "1 h": start of the axis of a window ("-5 min").</summary>
    public static string Window(int minutes) => minutes >= 60 ? Text.T("{0} h", minutes / 60) : Text.T("{0} min", minutes);
}
