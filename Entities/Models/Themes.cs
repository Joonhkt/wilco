namespace Entities.Models;

/// <summary>
///     Content of <c>theme.json</c>, at the root of a theme's .zip: name, window rounding, colors of the light and dark modes
///     (interface tokens, see <see cref="Entities.Services.ThemeTokens" />), logo and backgrounds, files of the same .zip.
/// </summary>
public sealed record ThemeManifest
{
    public required string Name { get; init; }

    /// <summary>The theme's single rounding, in px, from which all those of the interface derive (none: 18 px, as in the interface without a theme).</summary>
    public int? Radius { get; init; }

    /// <summary>
    ///     Plain style (base theme): thin lines without shadow, grey selection, figures, addresses and headers in a monospace font. The interface
    ///     writes the rules itself (<see cref="Entities.Services.ThemeSoberCss" />): a .zip never provides CSS, it only enables this style.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Sober { get; init; }

    /// <summary>
    ///     Orange full stop at the end of page titles ("Dashboard."): it is also set by the theme. False (absent): no full stop;
    ///     true: the full stop stays (<c>--title-dot-display</c> variable of <see cref="Entities.Services.ThemeCss" />).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TitleDot { get; init; }

    public IReadOnlyDictionary<string, string> Light { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> Dark { get; init; } = new Dictionary<string, string>();

    /// <summary>Path of the logo in the .zip (.svg, .png, .jpg or .webp).</summary>
    public string? Logo { get; init; }

    /// <summary>Loading indicator: path of an SVG in the .zip, which the interface rotates; absent, the interface's own wheel.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Spinner { get; init; }

    /// <summary>
    ///     Movement of the loading indicator: <c>roll</c> (Rocking, by default), <c>spin</c> (Full turn) or <c>still</c> (Still);
    ///     the "Loading: movement" setting of Parameters › Interface replaces it when it is not on "Follow the theme".
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SpinnerMotion { get; init; }

    /// <summary>Mail logo: path of a PNG in the .zip (Gmail and Outlook do not display SVG); absent, the mail only shows the application name.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LogoMail { get; init; }

    /// <summary>Background of each page (login, dashboard, health, tools, datacenters): "shapes" (round shapes) or an image from the .zip.</summary>
    public IReadOnlyDictionary<string, string> Backgrounds { get; init; } = new Dictionary<string, string>();

    /// <summary>Typography of the theme (text, title and monospace fonts, font files from the .zip); absent, that of the interface.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ThemeTypography? Typography { get; init; }
}

/// <summary>
///     <c>typography</c> block of theme.json: family lists (<c>--font-sans</c>, <c>--font-title</c>, <c>--font-mono</c>) and fonts shipped
///     in the .zip, declared through <c>@font-face</c> (<see cref="Entities.Services.ThemeTypographyRules" />). Each field is optional.
/// </summary>
public sealed record ThemeTypography
{
    /// <summary>Text font (<c>--font-sans</c> token), for both modes; a font-sans token of the light or dark mode takes precedence.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Body { get; init; }

    /// <summary>Title font (h1 to h6, <c>--font-title</c> token); absent, that of the text.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>Monospace font (<c>--font-mono</c> token); a font-mono token of the light or dark mode takes precedence.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Mono { get; init; }

    /// <summary>Font files of the .zip, one per weight and style (and character range).</summary>
    public IReadOnlyList<ThemeFontFace> Fonts { get; init; } = [];
}

/// <summary>A font shipped in the .zip: family, file (woff2, woff, ttf, otf), weight, style, optional character range.</summary>
public sealed record ThemeFontFace
{
    public required string Family { get; init; }
    public required string File { get; init; }
    public int Weight { get; init; } = 400;
    public string Style { get; init; } = "normal";

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnicodeRange { get; init; }
}

/// <summary>Colors of a thumbnail preview (sidebar, page, card, accent, banner, shapes, rounding).</summary>
public sealed record ThemePreviewDto
{
    public required string Sidebar { get; init; }
    public required string Page { get; init; }
    public required string Card { get; init; }
    public required string Accent { get; init; }
    public required string Hero { get; init; }

    /// <summary>Color of the round shapes of the banner, null without shapes.</summary>
    public string? Bubble { get; init; }

    public int Radius { get; init; }

    /// <summary>
    ///     Values for the large preview (<c>ThemePreview</c>): those of its own tokens (see
    ///     <see cref="Entities.Services.ThemeTokens.PreviewTokens" />), already checked, those of the theme, otherwise those of the interface
    ///     without a theme; a token that neither of them sets is absent.
    /// </summary>
    public IReadOnlyDictionary<string, string> Tokens { get; init; } = new Dictionary<string, string>();

    /// <summary>Single rounding of the theme, in px (that of <c>--radius</c>; 18 without a value).</summary>
    public int ThemeRadius { get; init; } = 18;

    /// <summary>Plain style: full-width white banner, thin lines, figures in a monospace font.</summary>
    public bool Sober { get; init; }
}

/// <summary>A theme of the list (Parameters › Interface, My account).</summary>
public sealed record ThemeDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Base theme (wilco): neither replaced nor deleted.</summary>
    public bool BuiltIn { get; init; }

    public DateTimeOffset? ImportedAt { get; init; }
    public string? ImportedBy { get; init; }

    /// <summary>People who chose it in My account.</summary>
    public int Users { get; init; }

    public required ThemePreviewDto Light { get; init; }
    public required ThemePreviewDto Dark { get; init; }

    /// <summary>Typography of the theme, null without a typography block.</summary>
    public ThemeTypography? Typography { get; init; }
}

/// <summary>State of a line in the check of a .zip.</summary>
public enum ThemeCheckState
{
    Ok,
    Bad,
    None
}

/// <summary>A line in the check of a .zip ("Colors: light and dark").</summary>
public sealed record ThemeCheckLine
{
    public required string Label { get; init; }
    public required string Value { get; init; }
    public ThemeCheckState State { get; init; }
}

/// <summary>Check of a theme .zip, before adding it: name, lines, first error, previews.</summary>
public sealed record ThemeCheckDto
{
    public required string FileName { get; init; }
    public long Size { get; init; }
    public string? Name { get; init; }
    public string? Error { get; init; }
    public bool Valid => Error is null;
    public IReadOnlyList<ThemeCheckLine> Lines { get; init; } = [];
    public ThemePreviewDto? Light { get; init; }
    public ThemePreviewDto? Dark { get; init; }

    /// <summary>Preview of the theme's loading indicator (SVG already checked, as a data: address), null without an indicator or if the .zip is refused.</summary>
    public string? Spinner { get; init; }
}

/// <summary>Themes served to the interface: manifests, version (fingerprint of the .zip) and default theme from the Parameters.</summary>
public sealed record ThemeCatalogDto
{
    public required string Default { get; init; }
    public IReadOnlyList<ThemeCatalogEntry> Themes { get; init; } = [];
}

public sealed record ThemeCatalogEntry
{
    public required string Id { get; init; }
    public required string Version { get; init; }
    public required ThemeManifest Manifest { get; init; }
}

/// <summary>File of a theme (logo, background): content and type.</summary>
public sealed record ThemeFileDto
{
    public required byte[] Content { get; init; }
    public required string ContentType { get; init; }
}

/// <summary>Theme of the person: their choice, the default from the Parameters, the one used.</summary>
public sealed record MyThemeDto
{
    public string? Chosen { get; init; }
    public required string Default { get; init; }
    public required string Effective { get; init; }
}

/// <summary>Choice of a theme: its identifier, null or empty to follow the default theme.</summary>
public sealed record MyThemeRequest
{
    public string? Theme { get; init; }
}

/// <summary>What the folder read does with a .zip.</summary>
public enum ThemeFolderAction
{
    Add,
    Replace,
    Keep,
    Refuse
}

/// <summary>A .zip of the themes folder, as handled by the last read.</summary>
public sealed record ThemeFolderItemDto
{
    public required string FileName { get; init; }
    public ThemeFolderAction Action { get; init; }

    /// <summary>Theme name announced by the .zip, if it could be read.</summary>
    public string? ThemeName { get; init; }

    /// <summary>Reason of the refusal.</summary>
    public string? Reason { get; init; }
}

/// <summary>Themes folder (Parameters › Interface): where to drop it, when it was read, what it gave.</summary>
public sealed record ThemeFolderStatusDto
{
    /// <summary>Path of the folder, on the API side.</summary>
    public required string Folder { get; init; }

    /// <summary>Last read (API startup or button), null if none.</summary>
    public DateTimeOffset? ScannedAt { get; init; }

    public IReadOnlyList<ThemeFolderItemDto> Items { get; init; } = [];

    public int Imported => Items.Count(i => i.Action is ThemeFolderAction.Add or ThemeFolderAction.Replace);
    public int Refused => Items.Count(i => i.Action == ThemeFolderAction.Refuse);
}
