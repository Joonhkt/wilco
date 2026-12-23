using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Tokens that a theme can set: the CSS variables of the interface, colors or shadows, nothing else. A value goes through a
///     strict grammar (#hex, rgb(), rgba(), transparent; "none" or a simple shadow for shadows): neither url(), nor var(), nor braces,
///     so a .zip cannot inject anything into the theme style sheet.
/// </summary>
public static partial class ThemeTokens
{
    /// <summary>Identifier of the base theme (that of a fresh installation: airplane logo, grey palette, without orange), always present.</summary>
    public const string BaseId = "wilco";

    /// <summary>Token of the data series (usage bars, rings and bars of the datacenter map).</summary>
    public const string Data = "data";

    /// <summary>Background of a page without an image: the round shapes of the interface, in the theme colors.</summary>
    public const string Shapes = "shapes";

    /// <summary>Arrondi permis, en px.</summary>
    public const int MaxRadius = 24;

    /// <summary>Tokens required in each mode; "primary" is the primary color.</summary>
    public static readonly IReadOnlyList<string> Required = ["primary", "bg-primary", "bg-card", "text-primary", "sidebar-bg"];

    /// <summary>Shadow tokens ("none" or a simple shadow).</summary>
    public static readonly FrozenSet<string> ShadowTokens = new[] { "shadow-sm", "shadow-md", "shadow-lg", "shadow-card", "shadow-dialog" }
        .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Font tokens: a list of families (names in quotes or generic), the fonts themselves remain those of the workstation.</summary>
    public static readonly FrozenSet<string> FontTokens = new[] { "font-sans", "font-mono", "font-num" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    ///     Style tokens: button weight (400 to 700), radius of the tabs and their bar (0 to 24px),
    ///     placeholder text of the searches (normal or italic). A single setting for both modes (that of light, otherwise of dark). Without them,
    ///     the interface keeps the previous look: a theme imported before these tokens remains valid as is.
    /// </summary>
    public static readonly FrozenSet<string> StyleTokens = new[] { "btn-weight", "tab-radius", "tab-bar-radius", "field-placeholder-style" }
        .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Tokens set on the datacenter map (it defines its own), and not on the page.</summary>
    public static readonly FrozenSet<string> MapTokens = new[]
    {
        "dcmap-site-bg", "dcmap-site-border", "dcmap-ceph-bg", "dcmap-ceph-border", "dcmap-ceph-icon-bg", "dcmap-ceph-icon"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly string[] _Colors =
    [
        "brand-navy", "brand-navy-2", "brand-accent", "brand-accent-hover", "brand-accent-light",
        "bg-primary", "page-bg", "bg-secondary", "bg-card", "bg-elevated", "bg-input", "bg-hover",
        "text-primary", "text-secondary", "text-muted", "text-disabled",
        "border-color", "border-light", "border-subtle", "border-focus", "input-border", "input-focus-ring",
        "primary", "primary-hover", "primary-light", "primary-dark",
        "table-header-bg", "table-row-hover", "table-border",
        "sidebar-bg", "sidebar-text", "sidebar-text-active", "sidebar-section", "sidebar-border", "sidebar-hover", "sidebar-active-bg",
        "sidebar-active-icon", "sidebar-accent",
        "primary-text", "primary-fill", "primary-fill-hover", "on-primary", "tile-number",
        "btn-secondary-bg", "btn-secondary-hover-bg", "btn-secondary-border", "btn-secondary-text", "btn-secondary-hover-text",
        "btn-secondary-on-page", "btn-soft-primary-bg", "btn-soft-primary-hover-bg", "btn-press-bg", "btn-on-page-hover-bg", "btn-icon-bg",
        "btn-icon-border", "tab-text", "pill-active-bg", "pill-active-text", "field-bg", "field-hover-bg", "field-border", "field-icon",
        "tab-bar-bg", "tab-hover-bg", "tab-active-bg", "tab-active-text", "selected-bg", "selected-text",
        "badge-neutral-bg", "badge-neutral-text",
        "success", "success-bg", "success-text", "warning", "warning-bg", "warning-text", "danger", "danger-bg", "danger-text",
        "info", "info-bg", "info-text",
        "login-hero-bg", "login-shape", "login-shape-deep", "login-shape-blue", "login-hero-text", "login-hero-muted", "login-button-bg",
        "login-button-hover-bg",
        "hero-bg", "hero-shape", "hero-shape-deep", "hero-text", "hero-muted",
        "admin-disc-bg", "code-bg", "code-text", "backdrop-color",
        Data, "dcmap-site-bg", "dcmap-site-border", "dcmap-ceph-bg", "dcmap-ceph-border", "dcmap-ceph-icon-bg", "dcmap-ceph-icon", "spinner-sky", "spinner-ground", "spinner-marker"
    ];

    /// <summary>Tokens drawn by the large preview of a theme: read from the theme itself, never copied.</summary>
    public static readonly IReadOnlyList<string> PreviewTokens =
    [
        "bg-primary", "bg-secondary", "bg-card", "text-primary", "text-secondary", "text-muted", "border-color", "primary", "primary-fill", "on-primary",
        "primary-text", "btn-soft-primary-bg", "tile-number", "sidebar-bg", "sidebar-text", "sidebar-text-active", "sidebar-border", "sidebar-active-bg",
        "sidebar-accent", "sidebar-active-icon", "hero-bg", "hero-text", "hero-muted", "hero-shape", "login-hero-bg", "login-hero-text", "login-hero-muted",
        "login-shape", "success", "success-bg", "success-text", "danger",
        "danger-bg", "danger-text", Data, "font-sans", "font-mono"
    ];

    /// <summary>All the allowed tokens.</summary>
    public static readonly FrozenSet<string> All = _Colors.Concat(ShadowTokens).Concat(FontTokens).Concat(StyleTokens).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Pages that can receive a background, in display order.</summary>
    public static readonly IReadOnlyList<string> BackgroundPages = ["login", "dashboard", "health", "tools", "datacenters"];

    /// <summary>True if the value suits the token (color, or shadow for a shadow token).</summary>
    public static bool IsValidValue(string token, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200)
            return false;
        var trimmed = value.Trim();
        if (FontTokens.Contains(token))
            return FontRegex().IsMatch(trimmed);
        if (StyleTokens.Contains(token))
            return token switch
            {
                "btn-weight" => trimmed is "400" or "500" or "600" or "700",
                "field-placeholder-style" => trimmed is "normal" or "italic",
                _ => RadiusRegex().IsMatch(trimmed) && int.Parse(trimmed[..^2], System.Globalization.CultureInfo.InvariantCulture) <= MaxRadius
            };
        if (IsColor(trimmed))
            return true;
        return ShadowTokens.Contains(token) && (trimmed == "none" || ShadowListRegex().Split(trimmed).All(s => ShadowRegex().IsMatch(s.Trim())));
    }

    /// <summary>True for a #hex color (3, 4, 6, 8 digits), rgb(), rgba() or "transparent".</summary>
    public static bool IsColor(string value) => value == "transparent" || HexRegex().IsMatch(value) || RgbRegex().IsMatch(value);

    /// <summary>Identifier of a theme taken from its name: lowercase without accents, digits and hyphens ("Acme Corp" → "acme-corp").</summary>
    public static string Slug(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var slug = TextFold.Slug(name);
        return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    /// <summary>True if the identifier has the shape of a theme identifier (cookie, address).</summary>
    public static bool IsId(string? id) => id is { Length: > 0 and <= 40 } && IdRegex().IsMatch(id);

    /// <summary>Miniature preview of a mode: theme colors, otherwise those of the interface without a theme.</summary>
    public static ThemePreviewDto Preview(ThemeManifest manifest, bool dark)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var tokens = dark ? manifest.Dark : manifest.Light;
        var fallback = dark ? _BaseDark : _BaseLight;
        string Get(string token) => tokens.TryGetValue(token, out var v) && IsColor(v.Trim()) ? v.Trim() : fallback[token];
        var shapes = manifest.Backgrounds.TryGetValue("dashboard", out var dashboard) && dashboard == Shapes;
        // Tokens of the large preview: those the theme sets (same grammar as the style sheet), otherwise the value of the interface without a theme.
        var baseTokens = dark ? _PreviewBaseDark : _PreviewBaseLight;
        var own = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in PreviewTokens)
        {
            if (tokens.TryGetValue(token, out var v) && IsValidValue(token, v))
                own[token] = v.Trim();
            else if (baseTokens.TryGetValue(token, out var fallbackValue))
                own[token] = fallbackValue;
        }

        return new ThemePreviewDto
        {
            Tokens = own, ThemeRadius = manifest.Radius ?? 18, Sober = manifest.Sober,
            Sidebar = Get("sidebar-bg"), Page = Get("bg-primary"), Card = Get("bg-card"), Accent = Get("primary"), Hero = Get("hero-bg"),
            Bubble = shapes ? Get("hero-shape") : null,
            Radius = Math.Max(2, (manifest.Radius ?? 10) / 3)
        };
    }

    // Values of the interface without a theme (wilco.css), for the preview of a token that the theme does not set.
    private static readonly FrozenDictionary<string, string> _BaseLight = new Dictionary<string, string>
    {
        ["sidebar-bg"] = "#0E1A2B", ["bg-primary"] = "#EDEFF2", ["bg-card"] = "#FFFFFF", ["primary"] = "#BF551C", ["hero-bg"] = "#0E1A2B",
        ["hero-shape"] = "#1B2A40"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _BaseDark = new Dictionary<string, string>
    {
        ["sidebar-bg"] = "#0A1422", ["bg-primary"] = "#121726", ["bg-card"] = "#1A2032", ["primary"] = "#E8895A", ["hero-bg"] = "#1A2032",
        ["hero-shape"] = "#262D45"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    // Values of the interface without a theme (wilco.css) of the large preview tokens: a theme that does not set a token keeps this one, as in
    // the interface. Copy watched by ThemePreviewTests (each value must exist in wilco.css, light or dark).
    private static readonly FrozenDictionary<string, string> _PreviewBaseLight = new Dictionary<string, string>
    {
        ["bg-primary"] = "#EDEFF2", ["bg-secondary"] = "#F6F7F8", ["bg-card"] = "#FFFFFF", ["text-primary"] = "#0E1A2B",
        ["text-secondary"] = "#4A5362", ["text-muted"] = "#5F6775", ["border-color"] = "#DCE1E8", ["primary"] = "#BF551C",
        ["primary-fill"] = "#BF551C", ["on-primary"] = "#FFFFFF", ["primary-text"] = "#A84B19", ["btn-soft-primary-bg"] = "#F9EEE8",
        ["tile-number"] = "#0E1A2B", ["sidebar-bg"] = "#0E1A2B", ["sidebar-text"] = "#B8C2CF", ["sidebar-text-active"] = "#FFFFFF",
        ["sidebar-border"] = "rgba(255, 255, 255, 0.08)", ["sidebar-active-bg"] = "#1B2A40", ["sidebar-accent"] = "#D96C35",
        ["sidebar-active-icon"] = "#D96C35", ["login-hero-bg"] = "#0E1A2B", ["login-hero-text"] = "#FFFFFF", ["login-hero-muted"] = "#B8C2CF",
        ["login-shape"] = "#1B2A40", ["font-sans"] = "'Segoe UI', system-ui, -apple-system, Roboto, 'Helvetica Neue', Arial, sans-serif"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _PreviewBaseDark = new Dictionary<string, string>
    {
        ["bg-primary"] = "#121726", ["bg-secondary"] = "#161B2B", ["bg-card"] = "#1A2032", ["text-primary"] = "#F2F4F8",
        ["text-secondary"] = "#C8CDD7", ["text-muted"] = "#9AA1AF", ["border-color"] = "#2E3650", ["primary"] = "#E8895A",
        ["primary-fill"] = "#BF551C", ["on-primary"] = "#FFFFFF", ["primary-text"] = "#E8895A", ["btn-soft-primary-bg"] = "#3C2E33",
        ["tile-number"] = "#F2F4F8", ["sidebar-bg"] = "#0A1422", ["sidebar-text"] = "#B8C2CF", ["sidebar-text-active"] = "#FFFFFF",
        ["sidebar-border"] = "rgba(255, 255, 255, 0.08)", ["sidebar-active-bg"] = "#1B2A40", ["sidebar-accent"] = "#D96C35",
        ["sidebar-active-icon"] = "#D96C35", ["success"] = "#4ADE80", ["success-bg"] = "#1F362F", ["success-text"] = "#86EFAC",
        ["danger"] = "#F87171", ["danger-bg"] = "#37272D", ["danger-text"] = "#FCA5A5"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    [GeneratedRegex("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\\z")]
    private static partial Regex HexRegex();

    [GeneratedRegex(@"^rgba?\(\s*\d{1,3}\s*,\s*\d{1,3}\s*,\s*\d{1,3}\s*(,\s*(0|1|0?\.\d{1,3})\s*)?\)\z")]
    private static partial Regex RgbRegex();

    [GeneratedRegex(@"^(inset\s+)?(-?\d{1,3}(\.\d{1,2})?(px)?\s+){2,4}(#([0-9a-fA-F]{3,8})|rgba?\(\s*\d{1,3}\s*,\s*\d{1,3}\s*,\s*\d{1,3}\s*(,\s*(0|1|0?\.\d{1,3})\s*)?\))\z")]
    private static partial Regex ShadowRegex();

    // Comma between two shadows, not that of an rgba().
    [GeneratedRegex(@",(?![^()]*\))")]
    private static partial Regex ShadowListRegex();

    // Comma-separated families: a name (letters, digits, space, dot, hyphen) in quotes, or a single word (system-ui, monospace).
    [GeneratedRegex(@"^(?:'[A-Za-z0-9 ._-]{1,40}'|""[A-Za-z0-9 ._-]{1,40}""|-?[A-Za-z][A-Za-z0-9_-]{0,39})(?:\s*,\s*(?:'[A-Za-z0-9 ._-]{1,40}'|""[A-Za-z0-9 ._-]{1,40}""|-?[A-Za-z][A-Za-z0-9_-]{0,39})){0,11}\z")]
    private static partial Regex FontRegex();

    [GeneratedRegex("^\\d{1,2}px\\z")]
    private static partial Regex RadiusRegex();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*\\z")]
    private static partial Regex IdRegex();
}
