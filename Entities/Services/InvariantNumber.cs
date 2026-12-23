using System.Globalization;

namespace Entities.Services;

/// <summary>Number written for a machine (SVG, CSS, Proxmox form): invariant culture, decimal point, trailing zeros removed.</summary>
public static class InvariantNumber
{
    /// <summary>To the tenth: "12.5", "12".</summary>
    public static string Tenths(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>To the hundredth: "12.25", "12".</summary>
    public static string Hundredths(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>To the thousandth: "0.125", "0".</summary>
    public static string Thousandths(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
