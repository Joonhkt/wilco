using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Memory slot read by dmidecode ("Memory Device"): slot, populated or empty, size, type, announced and operating speed.</summary>
public sealed record MemorySlot(string Locator, bool Populated, long? SizeBytes, string? Type, int? SpeedMtPerSecond, int? ConfiguredSpeedMtPerSecond);

/// <summary>
///     Reading of "dmidecode -t memory" returned by the "dmi-memory" command of the maintenance script: pure core. Serial
///     numbers never read (the script only keeps the useful lines).
/// </summary>
public static partial class DmiMemoryRules
{
    private const long Mio = 1024 * 1024;

    [GeneratedRegex(@"^(\d+)\s*(kB|KB|MB|GB|TB)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SizeText();

    [GeneratedRegex(@"^(\d+)\s*(MT/s|MHz)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SpeedText();

    /// <summary>Slots in reading order; null if the output lacks its two "dmi-begin" and "dmi-end" markers (incomplete or missing reading).</summary>
    public static IReadOnlyList<MemorySlot>? Parse(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;
        var lines = output.Split('\n').Select(l => l.Trim()).ToList();
        var begin = lines.IndexOf("dmi-begin");
        var end = lines.LastIndexOf("dmi-end");
        if (begin < 0 || end < begin)
            return null;
        var slots = new List<MemorySlot>();
        Dictionary<string, string>? current = null;
        void Close()
        {
            if (current is not null)
                slots.Add(ToSlot(current, slots.Count + 1));
            current = null;
        }

        foreach (var line in lines.Skip(begin + 1).Take(end - begin - 1))
        {
            if (line == "Memory Device")
            {
                Close();
                current = new Dictionary<string, string>(StringComparer.Ordinal);
            }
            else if (line == "Physical Memory Array")
                Close();
            else if (current is not null && line.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
                current.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }

        Close();
        return slots;
    }

    /// <summary>The slots as memory modules read by IPMI: the <see cref="NodeSpecsRules.Ram" /> rule derives type, speed and number from them as with Redfish.</summary>
    public static IReadOnlyList<MemoryModuleReading> ToReadings(IReadOnlyList<MemorySlot> slots) =>
        [.. slots.Select(s => new MemoryModuleReading(s.Type, s.ConfiguredSpeedMtPerSecond ?? s.SpeedMtPerSecond, s.SizeBytes / Mio, s.Populated ? "Enabled" : "Absent", s.Locator))];

    private static MemorySlot ToSlot(Dictionary<string, string> fields, int index)
    {
        var size = fields.TryGetValue("Size", out var sizeText) ? Bytes(sizeText) : null;
        var locator = Text(fields, "Locator") ?? Text(fields, "Bank Locator") ?? $"Slot {index}";
        return new MemorySlot(locator, size is > 0, size is > 0 ? size : null, Type(Text(fields, "Type")),
            Speed(Text(fields, "Speed")), Speed(Text(fields, "Configured Memory Speed")));
    }

    private static string? Text(Dictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) && !value.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) ? value : null;

    private static string? Type(string? type) =>
        type is null || type.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || type.Equals("Other", StringComparison.OrdinalIgnoreCase)
        || type.Equals("RAM", StringComparison.OrdinalIgnoreCase) ? null : type;

    /// <summary>"32 GB", "16384 MB", "1 TB" in bytes; "No Module Installed", "Not Installed", "Unknown": null (empty slot).</summary>
    private static long? Bytes(string text)
    {
        if (SizeText().Match(text.Trim()) is not { Success: true } match || !long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            return null;
        return match.Groups[2].Value.ToUpperInvariant() switch
        {
            "KB" => value * 1024,
            "MB" => value * Mio,
            "GB" => value * Mio * 1024,
            _ => value * Mio * 1024 * 1024
        };
    }

    private static int? Speed(string? text) =>
        text is not null && SpeedText().Match(text.Trim()) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var speed) && speed > 0
            ? speed
            : null;
}
