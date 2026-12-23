using System.Text;
using System.Text.Json;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>
///     Active theme of the core, as the portal serves it ("the whole interface in the skin"): received with the views, rechecked
///     (<see cref="RegleThemePortail" />), stored in the portal database to survive a restart. A refused theme leaves the previous one;
///     no theme (older core): the default tokens of theme.css, without a logo.
/// </summary>
public sealed class ThemeActifPortail
{
    private readonly MagasinPortail _Magasin;
    private volatile ThemeServi? _Courant;

    public ThemeActifPortail(MagasinPortail magasin)
    {
        _Magasin = magasin;
        if (magasin.LireTheme() is { } json && Lire(json) is { } theme && RegleThemePortail.EstValide(theme))
            _Courant = Servir(theme);
    }

    /// <summary>Served theme, or null if none has arrived.</summary>
    public ThemeServi? Courant => _Courant;

    /// <summary>Takes the pushed theme if it is valid and different from the served one; returns true if it was taken.</summary>
    public bool Recevoir(ThemePortail? theme)
    {
        if (theme is null || !RegleThemePortail.EstValide(theme) || string.Equals(_Courant?.Version, theme.Version, StringComparison.Ordinal))
            return false;
        _Magasin.RangerTheme(JsonSerializer.Serialize(theme));
        _Courant = Servir(theme);
        return true;
    }

    private static ThemePortail? Lire(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ThemePortail>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ThemeServi Servir(ThemePortail theme) =>
        new(theme.Version, Encoding.UTF8.GetBytes(theme.Css), theme.Logo, theme.TypeLogo, theme.Spinner, theme.TypeSpinner, theme.Polices);
}

/// <summary>Bytes of the served theme: stylesheet, logo, loading indicator (each with its type) and fonts (served by their rank).</summary>
public sealed record ThemeServi(string Version, byte[] Css, byte[]? Logo, string? TypeLogo, byte[]? Spinner, string? TypeSpinner, IReadOnlyList<PoliceThemePortail>? Polices = null);
