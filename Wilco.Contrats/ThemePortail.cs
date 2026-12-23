using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Wilco.Contrats;

/// <summary>
///     Active theme of the core (Settings › Interface), pushed with the views so that the portal has the same look as the interface (the whole
///     interface in the theme). <see cref="Css" />: light and dark tokens, rounding, font, logo (<c>.marque</c>) and loading
///     indicator (<c>.app-spinner</c>), written by the core from the already checked manifest; the images are those of the .zip. Nothing executable:
///     the portal checks everything again (<see cref="RegleThemePortail" />) before storing it. Absent from a push: the portal keeps the one it has.
/// </summary>
public sealed record ThemePortail(string Version, string Css, byte[]? Logo = null, string? TypeLogo = null, byte[]? Spinner = null, string? TypeSpinner = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PoliceThemePortail>? Polices = null);

/// <summary>
///     Font from the theme .zip, served by the portal at <c>/theme-police/{rang}</c> (rank in <see cref="ThemePortail.Polices" />): bytes and type
///     (<c>font/woff2</c>, <c>font/woff</c>, <c>font/ttf</c>, <c>font/otf</c>). The file name in the .zip never goes out.
/// </summary>
public sealed record PoliceThemePortail(byte[] Octets, string Type);

/// <summary>Check of a pushed theme (pure core, shared by the core that writes it and the portal that serves it): sheet with nothing executable, safe images.</summary>
public static partial class RegleThemePortail
{
    /// <summary>Addresses served by the portal (same origin: the portal's content policy allows them).</summary>
    public const string AdresseCss = "/theme-actif.css", AdresseLogo = "/theme-logo", AdresseSpinner = "/theme-spinner";

    /// <summary>Start of a font address (followed by its rank): "/theme-police/0".</summary>
    public const string AdressePolice = "/theme-police/";

    public const int PolicesMax = 24;
    public const int PoliceMax = 512 * 1024;
    public const int PolicesTotalMax = 2 * 1024 * 1024;
    private const int PoliceMin = 32;

    public const int CssMax = 32 * 1024;
    public const int ImageMax = 256 * 1024;
    public const int VersionMax = 64;

    private static readonly string[] _Types = ["image/svg+xml", "image/png", "image/jpeg", "image/webp"];

    public static bool EstValide(ThemePortail? theme) =>
        theme is { Version: { Length: > 0 and <= VersionMax } version } && VersionOk().IsMatch(version)
        && CssValide(theme.Css)
        && ImageValide(theme.Logo, theme.TypeLogo) && ImageValide(theme.Spinner, theme.TypeSpinner)
        // An image address is only cited by the sheet if the image is there.
        && PolicesValides(theme.Polices) && PolicesCitees(theme.Css) <= (theme.Polices?.Count ?? 0)
        && (theme.Logo is not null || !theme.Css.Contains(AdresseLogo, StringComparison.Ordinal))
        && (theme.Spinner is not null || !theme.Css.Contains(AdresseSpinner, StringComparison.Ordinal));

    /// <summary>Sheet made of simple rules: allowed characters only, <c>url()</c> to the portal's two images, light and dark <c>@media</c> only.</summary>
    public static bool CssValide(string? css) =>
        css is not null && css.Length <= CssMax && CssChars().IsMatch(css)
        // url( in any case (URL( is valid CSS); image-set(, image(, src( also take an address as a string.
        && CssUrl().Count(css) == CssAppelUrl().Count(css) && !CssAutreAdresse().IsMatch(css)
        && CssMedia().Count(css) + CssFontFace().Count(css) == css.Count(c => c == '@');

    /// <summary>Theme fonts: 24 at most, 512 KB each and 2 MB in total, each recognized by its header and its type.</summary>
    public static bool PolicesValides(IReadOnlyList<PoliceThemePortail>? polices) =>
        polices is null
        || (polices.Count <= PolicesMax && polices.Sum(p => (long)(p?.Octets?.Length ?? 0)) <= PolicesTotalMax && polices.All(p => PoliceValide(p?.Octets, p?.Type)));

    public static bool PoliceValide(byte[]? octets, string? type)
    {
        if (octets is null || octets.Length is < PoliceMin or > PoliceMax || type is null)
            return false;
        var tete = octets.AsSpan(0, 4);
        return type switch
        {
            "font/woff2" => tete.SequenceEqual("wOF2"u8),
            "font/woff" => tete.SequenceEqual("wOFF"u8),
            "font/ttf" => tete.SequenceEqual((byte[])[0x00, 0x01, 0x00, 0x00]) || tete.SequenceEqual("true"u8),
            "font/otf" => tete.SequenceEqual("OTTO"u8),
            _ => false
        };
    }

    // Highest rank cited by the sheet, plus one: that many fonts are needed.
    private static int PolicesCitees(string css) =>
        CssUrlPolice().Matches(css).Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1).DefaultIfEmpty(0).Max();

    public static bool ImageValide(byte[]? image, string? type)
    {
        if (image is null)
            return type is null;
        if (image.Length is 0 or > ImageMax || type is null || !_Types.Contains(type, StringComparer.Ordinal))
            return false;
        return type switch
        {
            "image/png" => image.Length > 8 && image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4E && image[3] == 0x47,
            "image/jpeg" => image.Length > 3 && image[0] == 0xFF && image[1] == 0xD8 && image[2] == 0xFF,
            "image/webp" => image.Length > 12 && Encoding.ASCII.GetString(image, 0, 4) == "RIFF" && Encoding.ASCII.GetString(image, 8, 4) == "WEBP",
            _ => SvgSur(Encoding.UTF8.GetString(image)),
        };
    }

    // An SVG is used as an image only: no script, no event, no embedded element, no link outside itself.
    private static bool SvgSur(string svg) =>
        svg.Contains("<svg", StringComparison.OrdinalIgnoreCase) && !SvgInterdit().IsMatch(svg);

    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z")]
    private static partial Regex VersionOk();

    [GeneratedRegex("""^[A-Za-z0-9 \t\r\n#%.,:;(){}\[\]"'/_=!@+?-]*$""")]
    private static partial Regex CssChars();

    [GeneratedRegex("""url\("(?:/theme-(?:logo|spinner)|/theme-police/[0-9]{1,2})"\)""")]
    private static partial Regex CssUrl();

    [GeneratedRegex("""url\("/theme-police/([0-9]{1,2})"\)""")]
    private static partial Regex CssUrlPolice();

    [GeneratedRegex(@"@font-face\{")]
    private static partial Regex CssFontFace();

    [GeneratedRegex(@"url\(", RegexOptions.IgnoreCase)]
    private static partial Regex CssAppelUrl();

    [GeneratedRegex(@"(?:image-set|image|src)\(", RegexOptions.IgnoreCase)]
    private static partial Regex CssAutreAdresse();

    [GeneratedRegex(@"@media \(prefers-color-scheme: (?:light|dark)\)")]
    private static partial Regex CssMedia();

    [GeneratedRegex(@"<script|javascript:|<foreignObject|<iframe|<embed|<object|<!ENTITY|(?:\s|/|""|')on[a-z]+\s*=|href\s*=\s*[""'](?!#)|https?://(?!www\.w3\.org/)|@import|url\(", RegexOptions.IgnoreCase)]
    private static partial Regex SvgInterdit();
}
