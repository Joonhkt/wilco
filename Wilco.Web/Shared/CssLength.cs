using System.Globalization;

namespace Wilco.Shared;

/// <summary>
///     Computed CSS lengths (width of a bar, stroke of a ring): always with a decimal point, whatever the language,
///     and bounded to 0..100 %.
/// </summary>
public static class CssLength
{
    /// <summary>Fallback of a progress bar without a known percentage (indeterminate bar).</summary>
    public const double Indeterminate = 0.3;

    /// <summary>Fraction 0..1 as a CSS percentage: 0.425 → "42.5%" (at most <paramref name="decimals"/> decimals).</summary>
    public static string Percent(double fraction, int decimals = 1) => Number(Math.Clamp(fraction, 0, 1) * 100, decimals) + "%";

    /// <summary>Progress of a task: its fraction, or <see cref="Indeterminate"/> when Proxmox gives none.</summary>
    public static string Progress(double? fraction) => Percent(fraction ?? Indeterminate);

    /// <summary>Already computed percentage 0..100: 42.5 → "42.5%".</summary>
    public static string FromPercent(double percent, int decimals = 1) => Number(Math.Clamp(percent, 0, 100), decimals) + "%";

    /// <summary>Stroke of a ring or arc of length 100 (<c>stroke-dasharray</c>): 0.425 → "42.5 100".</summary>
    public static string Dash(double fraction, int decimals = 1) => Number(Math.Clamp(fraction, 0, 1) * 100, decimals) + " 100";

    /// <summary>Number for an SVG or CSS attribute (coordinate, length): decimal point whatever the language, 48.95 → "48.95".</summary>
    public static string Number(double value, int decimals = 2) =>
        value.ToString(decimals == 0 ? "0" : "0." + new string('#', decimals), CultureInfo.InvariantCulture);
}
