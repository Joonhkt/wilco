using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;

namespace Wilco.Api.Services;

/// <summary>
///     Shipped themes: at API startup, each .zip shipped with the application (wilco…) goes through the checks of the manual
///     import (<see cref="ThemePackage" />) then, according to <see cref="ShippedThemeSync.Decide" />, is imported (absent from the database) or
///     replaces the copy in the database (other fingerprint), without the administrator having to reimport it. People's choices and the default
///     theme remain; a theme whose identifier is not shipped is never touched; a refused .zip is logged and the application starts anyway.
/// </summary>
internal sealed class ShippedThemeService(IThemeService themes, ISettingsService settings, IOptions<WilcoOptions> options,
    ILogger<ShippedThemeService> logger) : IHostedService
{
    /// <summary>Directory of the shipped .zip files: that of the configuration, otherwise "shipped-themes" next to the API.</summary>
    internal string Folder => Path.GetFullPath(string.IsNullOrWhiteSpace(options.Value.ShippedThemesDirectory)
        ? Path.Combine(AppContext.BaseDirectory, "shipped-themes")
        : options.Value.ShippedThemesDirectory);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SyncAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Thèmes livrés non remis à jour au démarrage");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Compares each shipped .zip with the database; returns the identifiers imported or replaced.</summary>
    internal async Task<IReadOnlyList<string>> SyncAsync(CancellationToken ct)
    {
        var done = new List<string>();
        var folder = Folder;
        if (!Directory.Exists(folder))
            return done;
        var maxBytes = settings.GetInteger(SecuritySettings.ThemeMaxMegabytes) * 1024 * 1024;
        var known = await themes.VersionsAsync(ct);
        foreach (var path in Directory.EnumerateFiles(folder, "*.zip", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var file = Path.GetFileName(path);
            try
            {
                var info = new FileInfo(path);
                if (info.LinkTarget is not null || info.Length > maxBytes)
                {
                    logger.LogWarning("Thème livré ignoré : {File} (lien ou trop gros)", file);
                    continue;
                }

                var zip = await File.ReadAllBytesAsync(path, ct);
                var reading = ThemePackage.Read(zip, maxBytes);
                if (reading.Manifest is not { } manifest)
                {
                    logger.LogWarning("Thème livré refusé : {File} : {Reason}", file, reading.Error);
                    continue;
                }

                var id = ThemeTokens.Slug(manifest.Name);
                // The base theme is in the code (downloadable as an example): never in the database.
                if (BuiltInThemes.IsBuiltIn(id))
                    continue;
                var action = ShippedThemeSync.Decide(known.GetValueOrDefault(id), ThemeFolderRules.Fingerprint(zip));
                if (action == ShippedThemeAction.None)
                    continue;
                await themes.ImportShippedAsync(id, manifest, zip, file, action == ShippedThemeAction.Replace, ct);
                known = new Dictionary<string, string>(known, StringComparer.Ordinal) { [id] = ThemeFolderRules.Fingerprint(zip) };
                done.Add(id);
                logger.LogInformation("Thème livré mis à jour : {Theme} ({Action})", manifest.Name, action);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Thème livré non importé : {File}", file);
            }
        }

        return done;
    }
}
