using System.Globalization;

namespace Wilco.Shared.Components.Charts;

/// <summary>Segment of a ring: label, value, color (theme CSS variable), optional link.</summary>
public sealed record DonutSegment(string Label, int Value, string Color, string? Href = null);

/// <summary>
///     Series colors: the categorical palette of theme.css (--series-1 to --series-8, light and dark, checked for color blindness),
///     in order and without starting over: beyond the eighth series, the neutral "others" color.
/// </summary>
public static class ChartPalette
{
    public const int Count = 8;

    public static string Series(int index) =>
        index is >= 0 and < Count ? string.Create(CultureInfo.InvariantCulture, $"var(--series-{index + 1})") : "var(--series-other)";
}
