using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Theme shipped with the application: <see cref="Base" />, "wilco", that of a fresh installation (open source, sign-in page): plane logo,
///     wilco theme palette: navy sidebar in both light and dark, active entry as a lightened block, orange accent (primary button,
///     active tab, links, active icon), paper page and white cards in light, navy night in dark; no rounding (a single setting for the whole
///     interface), sober style, no background of its own. Any other theme is imported as a .zip.
/// </summary>
public static class BuiltInThemes
{
    /// <summary>Base theme (that of a fresh installation); theme tokens only.</summary>
    public static readonly ThemeManifest Base = new()
    {
        Name = ThemeTokens.BaseId, // the identifier gives the theme name, in lowercase
        Radius = 0,
        Sober = true,
        Light = Tokens(
            "brand-navy:#0E1A2B;brand-navy-2:#1B2A40;brand-accent:#BF551C;brand-accent-hover:#A84B19;brand-accent-light:#4A5362;bg-primary:#F1F4F8;page-bg:#F1F4F8;bg-secondary:#F1F4F8;;" +
            "bg-card:#FFFFFF;bg-elevated:#FFFFFF;bg-input:#FFFFFF;bg-hover:rgba(27,35,48,.04);text-primary:#1B2330;text-secondary:#4A5362;text-muted:#5F6775;;" +
            "text-disabled:#9CA0A6;border-color:rgba(27,35,48,.1);border-light:rgba(27,35,48,.07);border-subtle:rgba(27,35,48,.07);border-focus:#BF551C;;" +
            "input-border:rgba(27,35,48,.2);input-focus-ring:rgba(191,85,28,.25);primary:#BF551C;primary-hover:#A84B19;primary-light:#F9EEE8;primary-dark:#8F3F15;;" +
            "primary-text:#A84B19;primary-fill:#BF551C;primary-fill-hover:#A84B19;on-primary:#FFFFFF;tile-number:#1B2330;table-header-bg:#F1F4F8;;" +
            "table-row-hover:#F1F4F8;table-border:rgba(27,35,48,.07);shadow-sm:none;shadow-md:none;shadow-lg:none;shadow-card:none;sidebar-bg:#0E1A2B;;" +
            "sidebar-text:#B8C2CF;sidebar-text-active:#FFFFFF;sidebar-section:#8A95A5;sidebar-border:rgba(255,255,255,.08);sidebar-hover:rgba(255,255,255,.06);;" +
            "sidebar-active-bg:rgba(255,255,255,.1);sidebar-active-icon:#D96C35;sidebar-accent:#D96C35;btn-secondary-bg:transparent;;" +
            "btn-secondary-hover-bg:rgba(27,35,48,.04);btn-secondary-border:rgba(27,35,48,.2);btn-secondary-text:#1B2330;btn-secondary-hover-text:#1B2330;;" +
            "btn-secondary-on-page:#FFFFFF;btn-soft-primary-bg:#F9EEE8;btn-soft-primary-hover-bg:#F5E4DB;tab-bar-bg:transparent;tab-hover-bg:rgba(27,35,48,.04);;" +
            "tab-active-bg:#F9EEE8;tab-active-text:#A84B19;selected-bg:rgba(27,35,48,.06);selected-text:#1B2330;badge-neutral-bg:#E9EDF2;;" +
            "badge-neutral-text:#4A5362;success:#3FA66B;success-bg:#E3F1E9;success-text:#1E5E38;warning:#C2922A;warning-bg:#F6ECD2;warning-text:#6F5110;;" +
            "danger:#C43C3C;danger-bg:#F5DEDC;danger-text:#8A2626;info:#3E5F86;info-bg:#DEE5EE;info-text:#2C4767;login-hero-bg:#0E1A2B;hero-bg:#FFFFFF;;" +
            "hero-text:#1B2330;hero-muted:#5F6775;admin-disc-bg:#F1F4F8;code-bg:#0E1A2B;data:#3E5F86;login-hero-text:#F1F4F8;login-hero-muted:#B8C2CF;;" +
            "login-shape:#0E1A2B;login-shape-deep:#0E1A2B;login-shape-blue:#0E1A2B;hero-shape:#FFFFFF;hero-shape-deep:#FFFFFF;login-button-bg:#BF551C;;" +
            "login-button-hover-bg:#A84B19;dcmap-site-bg:#F1F4F8;dcmap-site-border:rgba(27,35,48,.1);;" +
            "font-sans:'Segoe UI', system-ui, -apple-system, Roboto, 'Helvetica Neue', Arial, sans-serif;;" +
            "font-mono:'Cascadia Code', 'Cascadia Mono', Consolas, ui-monospace, monospace"),
        Dark = Tokens(
            "brand-navy:#0E1A2B;brand-navy-2:#14233A;brand-accent:#E8895A;brand-accent-hover:#F0A57F;brand-accent-light:#B8C2CF;bg-primary:#0A1422;page-bg:#0A1422;bg-secondary:#0A1422;;" +
            "bg-card:#0E1A2B;bg-elevated:#14233A;bg-input:#0A1422;bg-hover:rgba(255,255,255,.04);text-primary:#F1F4F8;text-secondary:#B8C2CF;text-muted:#A3AEBC;;" +
            "text-disabled:#69717D;border-color:rgba(255,255,255,.11);border-light:rgba(255,255,255,.085);border-subtle:rgba(255,255,255,.085);;" +
            "border-focus:#E8895A;input-border:rgba(241,244,248,.2);input-focus-ring:rgba(217,108,53,.3);primary:#E8895A;primary-hover:#F0A57F;;" +
            "primary-light:#2F272D;primary-dark:#E8895A;primary-text:#E8895A;primary-fill:#BF551C;primary-fill-hover:#A84B19;on-primary:#FFFFFF;;" +
            "tile-number:#F1F4F8;table-header-bg:#0A1422;table-row-hover:rgba(255,255,255,.04);table-border:rgba(255,255,255,.085);shadow-sm:none;shadow-md:none;;" +
            "shadow-lg:none;shadow-card:none;sidebar-bg:#0A1422;sidebar-text:#B8C2CF;sidebar-text-active:#FFFFFF;sidebar-section:#8A95A5;;" +
            "sidebar-border:rgba(255,255,255,.08);sidebar-hover:rgba(255,255,255,.05);sidebar-active-bg:rgba(255,255,255,.08);sidebar-active-icon:#D96C35;;" +
            "sidebar-accent:#D96C35;btn-secondary-bg:transparent;btn-secondary-hover-bg:rgba(255,255,255,.05);btn-secondary-border:rgba(241,244,248,.2);;" +
            "btn-secondary-text:#F1F4F8;btn-secondary-hover-text:#F1F4F8;btn-secondary-on-page:#0E1A2B;btn-soft-primary-bg:#2F272D;;" +
            "btn-soft-primary-hover-bg:#3F2E2D;tab-bar-bg:transparent;tab-hover-bg:rgba(255,255,255,.05);tab-active-bg:rgba(217,108,53,.16);tab-active-text:#E8895A;;" +
            "selected-bg:rgba(255,255,255,.07);selected-text:#F1F4F8;badge-neutral-bg:#14233A;badge-neutral-text:#B8C2CF;success:#3FA66B;;" +
            "success-bg:rgba(63,166,107,.16);success-text:#7EDFA8;warning:#D9AC48;warning-bg:#33290F;warning-text:#EBCB82;danger:#D85C5C;danger-bg:#3A1A1C;;" +
            "danger-text:#F08A8A;info:#7E9DC4;info-bg:#1C2E47;info-text:#B5C9E2;login-hero-bg:#0A1422;hero-bg:#0E1A2B;hero-text:#F1F4F8;hero-muted:#A3AEBC;;" +
            "admin-disc-bg:#0A1422;code-bg:#0A1422;data:#7E9DC4;login-hero-text:#F1F4F8;login-hero-muted:#B8C2CF;login-shape:#0A1422;login-shape-deep:#0A1422;;" +
            "login-shape-blue:#0A1422;hero-shape:#0E1A2B;hero-shape-deep:#0E1A2B;login-button-bg:#BF551C;login-button-hover-bg:#A84B19;dcmap-site-bg:#0A1422;;" +
            "dcmap-site-border:rgba(255,255,255,.11);font-sans:'Segoe UI', system-ui, -apple-system, Roboto, 'Helvetica Neue', Arial, sans-serif;;" +
            "font-mono:'Cascadia Code', 'Cascadia Mono', Consolas, ui-monospace, monospace")
    };

    /// <summary>Shipped themes (the base theme only).</summary>
    public static IReadOnlyList<(string Id, ThemeManifest Manifest)> All { get; } = [(ThemeTokens.BaseId, Base)];

    /// <summary>Shipped theme with this identifier, or null.</summary>
    public static ThemeManifest? Find(string? id) => id == ThemeTokens.BaseId ? Base : null;

    /// <summary>True for the identifier of a shipped theme (reserved: not replaced, deleted or imported).</summary>
    public static bool IsBuiltIn(string? id) => Find(id) is not null;

    /// <summary>
    ///     The identifier if it refers to a shipped or added theme, otherwise <paramref name="fallback" />: a theme that no longer exists (deleted)
    ///     falls back to the base theme, without a data migration.
    /// </summary>
    public static string? Existing(string? id, IReadOnlyCollection<string> imported, string? fallback = ThemeTokens.BaseId) =>
        id is not null && (IsBuiltIn(id) || imported.Contains(id)) ? id : fallback;

    private static Dictionary<string, string> Tokens(string list) =>
        list.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(':', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
}
