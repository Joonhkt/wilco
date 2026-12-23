namespace Entities.Services;

/// <summary>
///     Color of a datacenter (pure core, tested): chosen with a click on its badge among the palette, reused everywhere
///     (scheduler, tabs). Without a choice: that of its number in the palette, stable.
/// </summary>
public static class DatacenterColors
{
    /// <summary>Datacenter palette: purple, teal, pink, cyan, ochre, slate, indigo, raspberry.</summary>
    public static readonly IReadOnlyList<string> Palette = ["#7C5CFA", "#0EA5A4", "#EC4899", "#0891B2", "#A16207", "#64748B", "#4F46E5", "#BE185D"];

    /// <summary>Displayed color: the chosen one if it is in the palette, otherwise that of the number (1 → the first).</summary>
    public static string Of(int number, string? chosen) =>
        IsValid(chosen) ? Normalize(chosen!) : Palette[(Math.Max(1, number) - 1) % Palette.Count];

    /// <summary>True if the color is one of the palette ("#7c5cfa" included).</summary>
    public static bool IsValid(string? color) =>
        !string.IsNullOrWhiteSpace(color) && Palette.Contains(Normalize(color), StringComparer.Ordinal);

    public static string Normalize(string color) => color.Trim().ToUpperInvariant();
}
