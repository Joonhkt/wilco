using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Local table of end-of-support dates for the systems endoflife.date does not track: pfSense, TrueNAS CORE, desktop Windows
///     (10, 8.1, 7). It lives in Settings ("Vulnerabilities: local end-of-support dates"), never in the code: lines "product branch
///     date" or "product branch fini" (out of support, date unknown), separated by ";" or a line break. Pure core, tested.
/// </summary>
public static class OsSupportTable
{
    /// <summary>Products served by the local table (never requested from endoflife.date).</summary>
    public static readonly IReadOnlySet<string> Products = new HashSet<string>(["pfsense", "truenas-core", "windows-client"], StringComparer.Ordinal);

    /// <summary>Default value of the setting: the branches known to be over, to complete in Settings.</summary>
    public const string Default = "pfsense 2.4 fini; pfsense 2.5 fini; pfsense 2.6 fini; pfsense 2.7 fini; truenas-core 12.0 fini; truenas-core 13.0 fini; "
                                  + "windows-client 7 2020-01-14; windows-client 8 2016-01-12; windows-client 8.1 2023-01-10; windows-client 10 2025-10-14";

    public static bool IsLocal(string product) => Products.Contains(product);

    /// <summary>Branches of a local product read in the text; null: product absent from the table. A badly written line is ignored.</summary>
    public static IReadOnlyList<EndOfLifeCycle>? Cycles(string? text, string product)
    {
        var cycles = new List<EndOfLifeCycle>();
        foreach (var line in (text ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !string.Equals(parts[0], product, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(parts[2], "fini", StringComparison.OrdinalIgnoreCase))
                cycles.Add(new EndOfLifeCycle(parts[1], null, null, null, true, false, null));
            else if (DateOnly.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                cycles.Add(new EndOfLifeCycle(parts[1], null, null, date, false, false, null));
        }

        return cycles.Count == 0 ? null : cycles;
    }
}
