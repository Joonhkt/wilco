using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Display size of the interface, pure core: small 90 %, medium 100 % (default), large 110 %, extra large 120 %. The choice of the
///     person (My account) becomes the zoom of the whole page; the code is the one stored in the database and in the page cookie.
/// </summary>
public static class DisplayScales
{
    public const string Small = "small";
    public const string Medium = "medium";
    public const string Large = "large";
    public const string XLarge = "xlarge";

    /// <summary>Cookie set by the page: the server reads the size from it before the first display (no visible jump).</summary>
    public const string Cookie = "wilco.scale";

    /// <summary>The sizes in display order.</summary>
    public static IReadOnlyList<string> All { get; } = [Small, Medium, Large, XLarge];

    /// <summary>Known code (spaces and case ignored), null otherwise.</summary>
    public static string? Normalize(string? scale) => scale?.Trim().ToLowerInvariant() switch
    {
        Small => Small,
        Medium => Medium,
        Large => Large,
        XLarge => XLarge,
        _ => null
    };

    /// <summary>Retained size: the person's choice, otherwise medium.</summary>
    public static string Effective(string? chosen) => Normalize(chosen) ?? Medium;

    /// <summary>Zoom factor of the code (0.9 / 1 / 1.1 / 1.2); an unknown code means medium.</summary>
    public static double Factor(string? scale) => Effective(scale) switch
    {
        Small => 0.9,
        Large => 1.1,
        XLarge => 1.2,
        _ => 1.0
    };

    /// <summary>Factor written for the stylesheet (decimal point, never a comma).</summary>
    public static string Css(string? scale) => Factor(scale).ToString("0.0#", CultureInfo.InvariantCulture);
}
