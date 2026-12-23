using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Typography of a theme (<c>typography</c> block of theme.json), untrusted input: font recognized by its header and extension
///     (woff2, woff, ttf, otf), file with a safe name (letters, digits, <c>. _ - /</c>), family name without quotes or CSS punctuation,
///     weight from 100 to 900, normal or italic style, <c>U+…</c> character range; style sheet written here, never provided by the .zip.
/// </summary>
public static partial class ThemeTypographyRules
{
    /// <summary>Maximum number of fonts in a theme (weights, styles and character ranges together).</summary>
    public const int MaxFaces = 24;

    /// <summary>Smallest accepted font: a header alone is not a font.</summary>
    private const int MinFontBytes = 32;

    /// <summary>Selector of the titles, which take <c>--font-title</c> when the theme gives one.</summary>
    public const string TitleRule = "html:root :is(h1,h2,h3,h4,h5,h6,.h1,.h2,.h3,.h4,.h5,.h6){font-family:var(--font-title)}";

    /// <summary>Type of a font recognized by its extension and header ("wOF2", "wOFF", 0x00010000 or "true", "OTTO"), or null.</summary>
    public static string? FontType(string path, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length < MinFontBytes)
            return null;
        var head = content.AsSpan(0, 4);
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".woff2" when head.SequenceEqual("wOF2"u8) => "font/woff2",
            ".woff" when head.SequenceEqual("wOFF"u8) => "font/woff",
            ".ttf" when head.SequenceEqual((byte[])[0x00, 0x01, 0x00, 0x00]) || head.SequenceEqual("true"u8) => "font/ttf",
            ".otf" when head.SequenceEqual("OTTO"u8) => "font/otf",
            _ => null
        };
    }

    /// <summary>True for a simple family name ("Exemple Sans"): letters, digits, space, <c>. _ -</c>, 40 characters at most.</summary>
    public static bool IsFamily(string? name) => name is not null && FamilyRegex().IsMatch(name);

    /// <summary>True for a list of Unicode ranges ("U+0000-00FF, U+0131, U+4??").</summary>
    public static bool IsUnicodeRange(string? range) => range is { Length: <= 600 } && RangeRegex().IsMatch(range);

    /// <summary>True for a font path of the .zip with a safe name (nothing that escapes a CSS address) and with a font extension.</summary>
    public static bool IsFontFile(string? path) =>
        path is { Length: <= 120 } && FileRegex().IsMatch(path) && !path.Split('/').Any(p => p is "." or "..")
        && Path.GetExtension(path).ToLowerInvariant() is ".woff2" or ".woff" or ".ttf" or ".otf";

    /// <summary>True for a valid family list (same rules as the font-sans token).</summary>
    public static bool IsStack(string? stack) => ThemeTokens.IsValidValue("font-sans", stack);

    /// <summary>True for a CSS weight from 100 to 900, in hundreds.</summary>
    public static bool IsWeight(int weight) => weight is >= 100 and <= 900 && weight % 100 == 0;

    /// <summary>True for an accepted font style.</summary>
    public static bool IsStyle(string? style) => style is "normal" or "italic";

    /// <summary>First name of a family list, without quotes ("'Exemple Sans', sans-serif" → "Exemple Sans").</summary>
    public static string FirstFamily(string stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        return stack.Split(',')[0].Trim().Trim('\'', '"');
    }

    /// <summary>
    ///     Typography style sheet, set before the light and dark tokens (which take precedence): one <c>@font-face</c> per font
    ///     provided, then <c>--font-sans</c>, <c>--font-title</c>, <c>--font-mono</c> and the title rule. Empty without typography.
    /// </summary>
    public static string Css(ThemeTypography? typography, Func<string, string> fileUrl)
    {
        ArgumentNullException.ThrowIfNull(fileUrl);
        if (typography is null)
            return "";
        var css = new StringBuilder();
        // Checked again here: the manifest read back from the database does not have to be trusted.
        foreach (var face in typography.Fonts.Where(f => IsFamily(f.Family) && IsFontFile(f.File) && IsWeight(f.Weight) && IsStyle(f.Style)))
        {
            css.Append(CultureInfo.InvariantCulture,
                $"@font-face{{font-family:'{face.Family}';font-style:{face.Style};font-weight:{face.Weight};font-display:swap;src:url(\"{fileUrl(face.File)}\") format('{Format(face.File)}')");
            if (face.UnicodeRange is { } range && IsUnicodeRange(range))
                css.Append(";unicode-range:").Append(range.Trim());
            css.Append("}\n");
        }

        var tokens = new StringBuilder();
        foreach (var (token, stack) in new[] { ("font-sans", typography.Body), ("font-title", typography.Title), ("font-mono", typography.Mono) })
            if (stack is not null && IsStack(stack))
                tokens.Append("--").Append(token).Append(':').Append(stack.Trim()).Append(';');
        if (tokens.Length > 0)
            css.Append(":root:root{").Append(tokens.ToString().TrimEnd(';')).Append("}\n");
        if (typography.Title is not null && IsStack(typography.Title))
            css.Append(TitleRule).Append('\n');
        return css.ToString();
    }

    private static string Format(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".woff2" => "woff2",
        ".woff" => "woff",
        ".ttf" => "truetype",
        _ => "opentype"
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._-]{0,39}\z")]
    private static partial Regex FamilyRegex();

    [GeneratedRegex(@"^U\+[0-9A-Fa-f?]{1,6}(-[0-9A-Fa-f]{1,6})?(\s*,\s*U\+[0-9A-Fa-f?]{1,6}(-[0-9A-Fa-f]{1,6})?){0,63}\z")]
    private static partial Regex RangeRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]*\z")]
    private static partial Regex FileRegex();
}
