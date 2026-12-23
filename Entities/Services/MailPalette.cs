using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Email colours: those of the default theme of Settings, in light mode. Held in memory like the application
///     name: the API sets them at startup and on each change of the default theme.
/// </summary>
/// <param name="Ink">Banner and headings (navy).</param>
/// <param name="Accent">Buttons, rings, dot of the headings.</param>
/// <param name="Page">Email background.</param>
/// <param name="Muted">Secondary texts.</param>
/// <param name="Link">Links.</param>
/// <param name="Soft">Light box (recommendation).</param>
/// <param name="LogoPath">Address of the PNG logo of the theme emails (logoMail, never the SVG that Gmail and Outlook do not display), relative to that of the application (/theme-fichier/…); null: the application name alone in the header.</param>
/// <param name="Font">Font families (font-sans token of the theme, then fonts that are safe for an email).</param>
public sealed record MailPalette(string Ink, string Accent, string Page, string Muted, string Link, string Soft, string? LogoPath = null, string Font = MailPalette.DefaultFont)
{
    /// <summary>Fonts of an email whose theme does not set font-sans.</summary>
    public const string DefaultFont = "'Segoe UI',Arial,sans-serif";

    /// <summary>Colours of the interface without a theme.</summary>
    public static readonly MailPalette Classic = new("#0E1A2B", "#BF551C", "#EDEFF2", "#5F6775", "#A84B19", "#F9EEE8");

    private static volatile MailPalette _Current = From(BuiltInThemes.Base);

    /// <summary>Couleurs en service.</summary>
    public static MailPalette Current => _Current;

    /// <summary>Nouvelles couleurs en service.</summary>
    public static void Set(MailPalette palette) => _Current = palette ?? throw new ArgumentNullException(nameof(palette));

    /// <summary>Colours taken from the light mode of a theme; an absent token keeps that of the interface without a theme.</summary>
    public static MailPalette From(ThemeManifest manifest, string? themeId = null, string? version = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string Get(string token, string fallback) =>
            manifest.Light.TryGetValue(token, out var value) && value.StartsWith('#') && ThemeTokens.IsColor(value) ? value : fallback;
        // Email banner: the theme menu, unless it is light (base theme) since the banner text is white: the brand navy.
        var ink = Get("sidebar-bg", Classic.Ink);
        if (IsLight(ink))
            ink = Get("brand-navy", Classic.Ink);
        // Link: the theme text colour on a light background, unless it is that of the body text (plain theme): the accent.
        var link = Get("primary-text", Classic.Link);
        if (link.Equals(Get("text-primary", ""), StringComparison.OrdinalIgnoreCase))
            link = Get("primary", Classic.Accent);
        // PNG logo of the theme emails (address served by the interface, without login) and theme font: the email carries the look of the theme, not that of a brand.
        var logo = manifest.LogoMail is { Length: > 0 } file && themeId is not null && version is not null ? ThemeFileAddress(themeId, version, file) : null;
        var font = manifest.Light.TryGetValue("font-sans", out var stack) && ThemeTokens.IsValidValue("font-sans", stack) ? stack.Trim().Replace('"', '\'') + ",Arial,sans-serif" : DefaultFont;
        return new MailPalette(ink, Get("primary", Classic.Accent), Get("bg-primary", Classic.Page), Get("text-muted", Classic.Muted), link, Get("primary-light", Classic.Soft), logo, font);
    }

    /// <summary>Address of a theme file, like the one the interface serves (the version changes the address on each replacement).</summary>
    public static string ThemeFileAddress(string themeId, string version, string path) =>
        $"/theme-fichier/{Uri.EscapeDataString(themeId)}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?v={Uri.EscapeDataString(version)}";

    // Approximate relative luminance of a #rrggbb (or #rgb): true if the colour is light.
    private static bool IsLight(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length is 3 or 4)
            h = string.Concat(h.Take(3).Select(c => new string(c, 2)));
        if (h.Length < 6)
            return false;
        var r = Convert.ToInt32(h[..2], 16);
        var g = Convert.ToInt32(h[2..4], 16);
        var b = Convert.ToInt32(h[4..6], 16);
        return (0.299 * r + 0.587 * g + 0.114 * b) > 160;
    }

    /// <summary>The HTML of an email written in the former colours (backup email template), switched to the colours in use.</summary>
    public string Recolor(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return html.Replace(Classic.Ink, Ink, StringComparison.OrdinalIgnoreCase).Replace(Classic.Accent, Accent, StringComparison.OrdinalIgnoreCase)
            .Replace(Classic.Page, Page, StringComparison.OrdinalIgnoreCase).Replace("font-family:Segoe UI,Arial,sans-serif", "font-family:" + Font, StringComparison.Ordinal);
    }
}
