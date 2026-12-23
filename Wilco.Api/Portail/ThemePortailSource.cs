using Entities.Models;
using Wilco.Api.Services;
using Entities.Services;
using Wilco.Contrats;

namespace Wilco.Api.Portail;

/// <summary>Active theme of the Settings, ready to go to the portal ("the whole UI in the skin").</summary>
internal interface IThemePortailSource
{
    /// <summary>The default theme as the portal serves it, or null if it does not pass the portal's check.</summary>
    Task<ThemePortail?> CourantAsync(CancellationToken ct);
}

/// <summary>
///     Writes the theme for the portal from the already checked manifest of the default theme (<see cref="ThemeCss.BuildPortal" />) and the images
///     of its .zip; kept as long as the theme (identifier and version) does not change, since the push runs every few seconds.
/// </summary>
internal sealed class ThemePortailSource(IThemeService themes) : IThemePortailSource
{
    private (string Cle, ThemePortail? Theme)? _Garde;

    public async Task<ThemePortail?> CourantAsync(CancellationToken ct)
    {
        var catalogue = await themes.CatalogAsync(ct);
        if (catalogue.Themes.FirstOrDefault(t => t.Id == catalogue.Default) is not { } entree)
            return null;
        var cle = entree.Id + "|" + entree.Version;
        // A single push loop calls it: no lock.
        if (_Garde is { } garde && garde.Cle == cle)
            return garde.Theme;
        var logo = entree.Manifest.Logo is { } l ? await themes.FileAsync(entree.Id, l, ct) : null;
        var spinner = entree.Manifest.Spinner is { } s ? await themes.FileAsync(entree.Id, s, ct) : null;
        var (fichiers, polices) = await PolicesAsync(entree, ct);
        var theme = new ThemePortail(entree.Version, ThemeCss.BuildPortal(entree.Manifest, logo is not null, spinner is not null, fichiers),
            logo?.Content, logo?.ContentType, spinner?.Content, spinner?.ContentType, polices.Count == 0 ? null : polices);
        var valable = RegleThemePortail.EstValide(theme) ? theme : null;
        _Garde = (cle, valable);
        return valable;
    }

    /// <summary>
    ///     Fonts of the .zip that the portal will serve: each one re-read from the .zip, recognized by its header and its extension (<see
    ///     cref="ThemeTypographyRules.FontType" />),
    ///     within the portal's limits; a refused font has no <c>@font-face</c> (the fallback family stack applies).
    /// </summary>
    private async Task<(List<string> Fichiers, List<PoliceThemePortail> Polices)> PolicesAsync(ThemeCatalogEntry entree, CancellationToken ct)
    {
        List<string> fichiers = [];
        List<PoliceThemePortail> polices = [];
        long total = 0;
        foreach (var fichier in (entree.Manifest.Typography?.Fonts ?? []).Select(f => f.File).Distinct(StringComparer.Ordinal))
        {
            if (polices.Count >= RegleThemePortail.PolicesMax || await themes.FileAsync(entree.Id, fichier, ct) is not { } police
                || ThemeTypographyRules.FontType(fichier, police.Content) is not { } type
                || police.Content.Length > RegleThemePortail.PoliceMax || total + police.Content.Length > RegleThemePortail.PolicesTotalMax)
                continue;
            total += police.Content.Length;
            fichiers.Add(fichier);
            polices.Add(new PoliceThemePortail(police.Content, type));
        }

        return (fichiers, polices);
    }
}
