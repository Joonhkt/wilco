using System.Globalization;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Style sheet of a theme, set after those of the interface: light and dark tokens, single radius (--radius), page backgrounds
///     and logo. Written here from the already validated manifest (<see cref="ThemePackage" />): a .zip never provides CSS.
/// </summary>
public static class ThemeCss
{
    /// <summary>Start of the address of a font served by the portal (followed by its rank); the same as <c>RegleThemePortail.AdressePolice</c>.</summary>
    public const string PortalFontAddress = "/theme-police/";

    /// <summary>Radius (px) from which the badges of the interface stay fully round.</summary>
    public const int PillFrom = 14;

    /// <summary>
    ///     Knob of the checkbox switches (.form-switch, drawn as an image, so outside <c>border-radius</c>): square at theme radius 0,
    ///     round from <see cref="PillFrom" />, rounded proportionally in between. Nothing to set when the radius is large (proxmox.css draws it round).
    /// </summary>
    public static string SwitchKnobs(int radius)
    {
        if (radius >= PillFrom)
            return "";
        var rx = Math.Min(3.0, radius / 2.0).ToString("0.##", CultureInfo.InvariantCulture);
        string Knob(string fill) =>
            $"url(\"data:image/svg+xml,%3csvg xmlns='http://www.w3.org/2000/svg' viewBox='-4 -4 8 8'%3e%3crect x='-3' y='-3' width='6' height='6' rx='{rx}' fill='{fill}'/%3e%3c/svg%3e\")";
        return $":root:root{{--switch-knob-off:{Knob("%23999")};--switch-knob-on:{Knob("%23fff")}}}\n";
    }

    // Round shapes of each page, and the element that receives the image of a background.
    private static readonly Dictionary<string, (string Shapes, string Panel)> _Pages = new(StringComparer.Ordinal)
    {
        ["login"] = (".login-shape", ".login-hero"),
        ["dashboard"] = (".dash-widget.dash-widget-marine::before", ".dash-widget.dash-widget-marine"),
        ["health"] = (".health-shape, .health-hero-shape", ".health-hero-panel"),
        ["tools"] = (".tools-hero-shape", ".tools-hero"),
        ["datacenters"] = (".dcs-shape, .dcs-panel-shape, .dcs-roof-shape", ".dcs-hero-panel")
    };

    /// <summary>Theme style sheet; <paramref name="fileUrl" /> gives the address of a file of the .zip (logo, background image).</summary>
    public static string Build(ThemeManifest manifest, Func<string, string> fileUrl)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(fileUrl);
        var css = new StringBuilder();
        // Typography first: the light and dark font-* tokens, set afterwards, take precedence.
        css.Append(ThemeTypographyRules.Css(manifest.Typography, fileUrl));
        // Loading horizon: theme colors, otherwise derived from its colors (a theme imported before these tokens does not have to be imported again).
        var light = ThemeSpinnerColors.Complete(manifest, manifest.Light);
        var dark = ThemeSpinnerColors.Complete(manifest, manifest.Dark);
        // Light: light system preference without a choice, or "light" choice; dark likewise, always after.
        Block(css, "@media (prefers-color-scheme: light)", ":root:not([data-theme=\"dark\"])", light);
        Block(css, null, ":root[data-theme=\"light\"]", light);
        Block(css, "@media (prefers-color-scheme: dark)", ":root:not([data-theme=\"light\"])", dark);
        Block(css, null, ":root[data-theme=\"dark\"]", dark);

        if (manifest.Light.ContainsKey(ThemeTokens.Data) || manifest.Dark.ContainsKey(ThemeTokens.Data))
        {
            css.Append(".dcmap{--dcmap-cpu:var(--thm-data) !important}");
            css.Append(".dcmap .dcmap-ring-fill{stroke:var(--thm-data) !important}");
            css.Append(".dcmap .dcmap-fill{background:var(--thm-data) !important}");
            css.Append(".dcmap .dcmap-legend-ring{border-color:var(--thm-data) !important}");
            css.Append(".usage-progress{background:var(--thm-data)}\n");
        }

        // A single radius per theme: --radius, from which all the --radius-N of proxmox.css derive; the badges stay
        // round as long as the radius is large, and take the theme radius otherwise.
        if (manifest.Radius is { } radius)
        {
            css.Append(CultureInfo.InvariantCulture, $":root:root{{--radius:{radius}px;--radius-pill:{(radius >= PillFrom ? "999px" : radius + "px")}}}\n");
            css.Append(SwitchKnobs(radius));
        }

        // Final dot of titles: absent by default (theme.css sets --title-dot-display: none), rendered by the themes that want it (wilco).
        if (manifest.TitleDot)
            css.Append(":root:root{--title-dot-display:inline}\n");

        if (manifest.Sober)
            css.Append(ThemeSoberCss.Rules.Trim()).Append('\n');
        css.Append(StyleRules(manifest));

        foreach (var (page, (shapes, panel)) in _Pages)
        {
            manifest.Backgrounds.TryGetValue(page, out var background);
            if (background == ThemeTokens.Shapes)
                continue;
            css.Append(CultureInfo.InvariantCulture, $"{shapes}{{display:none}}\n");
            if (!string.IsNullOrEmpty(background))
            {
                css.Append(CultureInfo.InvariantCulture,
                    $"{panel}{{background-image:url(\"{fileUrl(background)}\");background-size:cover;background-position:center;background-repeat:no-repeat}}\n");
                // An image replaces the drawing of the sign-in page, which otherwise stays with every theme.
                if (page == "login")
                    css.Append(".login-art{display:none}\n");
            }
        }

        if (!string.IsNullOrEmpty(manifest.Logo))
            css.Append(CultureInfo.InvariantCulture, $".sidebar-logo, .login-logo, .login-hero-logo, .error-logo, .brand-logo{{content:url(\"{fileUrl(manifest.Logo)}\")}}\n");
        // Loading indicator of the theme: the image replaces the horizon of LoadingSpinner; its motion (Rock by default, Full turn, Still)
        // is that of the theme (spinnerMotion), which the "Loading: motion" setting replaces (SpinnerMotion, set afterwards by ThemeCatalog).
        if (!string.IsNullOrEmpty(manifest.Spinner))
            css.Append(CultureInfo.InvariantCulture,
                $".app-spinner{{background:url(\"{fileUrl(manifest.Spinner)}\") center/contain no-repeat}}.app-spinner svg{{display:none}}\n");
        css.Append(SpinnerMotion(manifest, null));
        return css.ToString();
    }

    /// <summary>
    ///     Style sheet of the client portal (the whole interface in the theme): light and dark tokens, the radius, the logo of the
    ///     brand (<c>.marque</c>) and the loading indicator (<c>.app-spinner</c>) of the theme, at the portal addresses. No selector of
    ///     the interface, no background: the portal has no pages to dress. The portal checks it again (<c>RegleThemePortail</c>).
    /// </summary>
    public static string BuildPortal(ThemeManifest manifest, bool logo, bool spinner, IReadOnlyList<string>? fonts = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var css = new StringBuilder();
        // Typography: only the fonts that the portal serves (rank in <paramref name="fonts" />, "/theme-police/{rang}"), never the name of a file of the .zip.
        if (manifest.Typography is { } typography)
        {
            var served = fonts ?? [];
            css.Append(ThemeTypographyRules.Css(typography with { Fonts = [.. typography.Fonts.Where(f => served.Contains(f.File, StringComparer.Ordinal))] },
                file => PortalFontAddress + served.ToList().FindIndex(f => string.Equals(f, file, StringComparison.Ordinal)).ToString(CultureInfo.InvariantCulture)));
        }

        IReadOnlyDictionary<string, string> Own(IReadOnlyDictionary<string, string> tokens) =>
            ThemeSpinnerColors.Complete(manifest, tokens.Where(t => !ThemeTokens.MapTokens.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal));
        var light = Own(manifest.Light);
        var dark = Own(manifest.Dark);
        Block(css, "@media (prefers-color-scheme: light)", ":root:not([data-theme=\"dark\"])", light);
        Block(css, null, ":root[data-theme=\"light\"]", light);
        Block(css, "@media (prefers-color-scheme: dark)", ":root:not([data-theme=\"light\"])", dark);
        Block(css, null, ":root[data-theme=\"dark\"]", dark);
        if (manifest.Radius is { } radius)
            css.Append(CultureInfo.InvariantCulture, $":root:root{{--radius:{radius}px;--radius-pill:{(radius >= PillFrom ? "999px" : radius + "px")}}}\n");
        if (logo)
            css.Append(".marque{display:inline-block;width:1.75rem;height:1.75rem;background:url(\"/theme-logo\") center/contain no-repeat}\n");
        if (spinner)
            css.Append(".app-spinner{background:url(\"/theme-spinner\") center/contain no-repeat}.app-spinner svg{display:none}\n");
        css.Append(SpinnerMotion(manifest, null, spinner));
        return css.ToString();
    }

    /// <summary>
    ///     Motion rules of the loading indicator, written after those of proxmox.css: the theme's motion
    ///     (<see cref="ThemeManifest.SpinnerMotion" />), or <paramref name="setting" /> ("Loading: motion" setting) when it is not
    ///     "Follow the theme". Rock: the horizon dial (or the theme image) swings by 30° at most, less and less; Full turn:
    ///     the indicator spins on itself; Still: nothing moves. No <c>*</c> nor <c>&gt;</c>: the sheet also passes the portal check.
    /// </summary>
    public static string SpinnerMotion(ThemeManifest manifest, string? setting, bool? image = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var motion = SpinnerMotions.Normalize(setting) ?? SpinnerMotions.Normalize(manifest.SpinnerMotion) ?? SpinnerMotions.Roll;
        var hasImage = image ?? !string.IsNullOrEmpty(manifest.Spinner);
        // Without a theme or administrator setting, Rock: the rules of proxmox.css (horizon) apply, except for the theme image that rocks here.
        return motion switch
        {
            SpinnerMotions.Spin =>
                ".app-spinner{animation:app-spinner-tour 1.4s linear infinite}.app-spinner .as-roulis,.app-spinner .as-tangage{animation:none}\n",
            SpinnerMotions.Still =>
                ".app-spinner,.app-spinner .as-roulis,.app-spinner .as-tangage{animation:none}\n",
            _ => SpinnerMotions.Normalize(setting) is null && !hasImage
                ? ""
                : ".app-spinner{animation:" + (hasImage ? "app-spinner-bascule 4.6s ease-in-out infinite" : "none")
                    + "}.app-spinner .as-roulis{animation:app-spinner-roulis 4.6s ease-in-out infinite}.app-spinner .as-tangage{animation:app-spinner-tangage 4.6s ease-in-out infinite}\n"
        };
    }

    /// <summary>Filled fields (search, lists of a filter bar): set only when the theme gives <c>field-bg</c>, the previous look otherwise.</summary>
    public const string FieldRules =
        "html:root :is(.search-wrapper .form-control:not(:focus),.filters-bar .select-btn:not(.active):not(.open)){background-color:var(--field-bg);border-color:var(--field-border,var(--input-border))}"
        + "html:root .filters-bar .select-btn:not(.active):not(.open):hover:not(:disabled){background-color:var(--field-hover-bg,var(--field-bg))}\n";

    /// <summary>
    ///     Style tokens of the theme (button weight, tab radius, placeholder text: <see cref="ThemeTokens.StyleTokens" />), once
    ///     for both modes (light first), then the filled fields if the theme colors them. Nothing for a theme that does not set them: the
    ///     interface style sheets then keep their previous values.
    /// </summary>
    public static string StyleRules(ThemeManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var style = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (token, value) in manifest.Dark.Concat(manifest.Light))
            if (ThemeTokens.StyleTokens.Contains(token) && ThemeTokens.IsValidValue(token, value))
                style[token] = value.Trim();
        var css = new StringBuilder();
        if (style.Count > 0)
            css.Append(":root:root{").Append(string.Concat(style.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"--{t.Key}:{t.Value};"))).Append("}\n");
        if (manifest.Light.ContainsKey("field-bg") || manifest.Dark.ContainsKey("field-bg"))
            css.Append(FieldRules);
        return css.ToString();
    }

    private static void Block(StringBuilder css, string? media, string selector, IReadOnlyDictionary<string, string> tokens)
    {
        var root = tokens.Where(t => !ThemeTokens.MapTokens.Contains(t.Key) && !ThemeTokens.StyleTokens.Contains(t.Key) && ThemeTokens.IsValidValue(t.Key, t.Value)).ToList();
        var map = tokens.Where(t => ThemeTokens.MapTokens.Contains(t.Key) && ThemeTokens.IsValidValue(t.Key, t.Value)).ToList();
        if (root.Count == 0 && map.Count == 0)
            return;
        if (media is not null)
            css.Append(media).Append(" { ");
        css.Append(selector).Append('{');
        foreach (var (token, value) in root)
            css.Append("--").Append(token == ThemeTokens.Data ? "thm-data" : token).Append(':').Append(value.Trim()).Append(';');
        css.Append('}');
        if (map.Count > 0)
        {
            // The datacenter map sets its own colors: those of the theme take precedence.
            css.Append(selector).Append(" .dcmap{");
            foreach (var (token, value) in map)
                css.Append("--").Append(token).Append(':').Append(value.Trim()).Append(" !important;");
            css.Append('}');
        }

        if (media is not null)
            css.Append('}');
        css.Append('\n');
    }
}
