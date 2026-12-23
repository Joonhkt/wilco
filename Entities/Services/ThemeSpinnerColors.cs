using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Colors of the loading horizon (<c>--spinner-sky</c>, <c>--spinner-ground</c>, <c>--spinner-marker</c>) of a theme: those the theme
///     gives, otherwise derived from its own colors (primary, accent), so that a theme imported before these tokens takes its colors
///     without being imported again. The "wilco" base theme keeps those of theme.css (it derives nothing). Pure core, without database access.
/// </summary>
public static partial class ThemeSpinnerColors
{
    /// <summary>Share of black mixed into the sky to give the ground (the ground is the darkened sky).</summary>
    public const double GroundDarkening = 0.35;

    /// <summary>Horizon tokens that a theme sets (airplane and horizon stay white).</summary>
    public static readonly IReadOnlyList<string> Tokens = ["spinner-sky", "spinner-ground", "spinner-marker"];

    /// <summary>
    ///     Tokens of the mode with the missing horizon tokens added: sky = primary color; ground = darkened sky; marker = theme accent
    ///     (<c>sidebar-accent</c>) if it stands out from the sky, otherwise white. Without a readable primary color, or for the base theme: returned as is.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Complete(ThemeManifest manifest, IReadOnlyDictionary<string, string> tokens)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(tokens);
        if (ThemeTokens.Slug(manifest.Name) == ThemeTokens.BaseId || Tokens.All(t => Valid(tokens, t)))
            return tokens;
        var sky = Valid(tokens, "spinner-sky") ? Parse(tokens["spinner-sky"]) : Valid(tokens, "primary") ? Parse(tokens["primary"]) : null;
        if (sky is not { } skyColor)
            return tokens;
        var result = new Dictionary<string, string>(tokens, StringComparer.Ordinal);
        if (!Valid(tokens, "spinner-sky"))
            result["spinner-sky"] = Hex(skyColor);
        if (!Valid(tokens, "spinner-ground"))
            result["spinner-ground"] = Hex((skyColor.R * (1 - GroundDarkening), skyColor.G * (1 - GroundDarkening), skyColor.B * (1 - GroundDarkening)));
        if (!Valid(tokens, "spinner-marker"))
        {
            var accent = Valid(tokens, "sidebar-accent") ? Parse(tokens["sidebar-accent"]) : null;
            result["spinner-marker"] = accent is { } a && Distance(a, skyColor) > 90 ? Hex(a) : "#FFFFFF";
        }

        return result;
    }

    private static bool Valid(IReadOnlyDictionary<string, string> tokens, string token) =>
        tokens.TryGetValue(token, out var value) && ThemeTokens.IsValidValue(token, value) && Parse(value) is not null;

    private static double Distance((double R, double G, double B) a, (double R, double G, double B) b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static string Hex((double R, double G, double B) c) =>
        string.Create(CultureInfo.InvariantCulture, $"#{(int)Math.Round(c.R):X2}{(int)Math.Round(c.G):X2}{(int)Math.Round(c.B):X2}");

    /// <summary>#hex color (3, 4, 6 or 8 digits) or rgb()/rgba(); null if unreadable or transparent.</summary>
    private static (double R, double G, double B)? Parse(string value)
    {
        value = value.Trim();
        if (value.StartsWith('#'))
        {
            var h = value[1..];
            if (h.Length is 3 or 4)
                h = string.Concat(h.Select(c => new string(c, 2)));
            if (h.Length is not (6 or 8) || h.Length == 8 && h[6..] == "00")
                return null;
            return (int.Parse(h[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture), int.Parse(h[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                int.Parse(h[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }

        var m = RgbRegex().Match(value);
        if (!m.Success)
            return null;
        var parts = m.Groups["v"].Value.Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || parts.Length > 3 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha) && alpha <= 0)
            return null;
        var rgb = parts.Take(3).Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 0, 255) : -1).ToArray();
        return rgb.Any(n => n < 0) ? null : (rgb[0], rgb[1], rgb[2]);
    }

    [GeneratedRegex(@"^rgba?\((?<v>[^)]*)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex RgbRegex();
}
