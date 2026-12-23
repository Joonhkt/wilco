using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Themes folder: a .zip is dropped there and the site detects it. Read at API startup and on the
///     "Reread the folder" button of Settings › Interface, not continuously. Each .zip goes through the checks of the manual import
///     (<see cref="ThemePackage" />), is offered to everyone and audited "imported from the folder"; a .zip with the same fingerprint as the theme
///     in place is not reimported, a new version replaces it, a refusal is shown in Settings with its reason.
/// </summary>
public interface IThemeFolderService
{
    /// <summary>Last read of the folder.</summary>
    ThemeFolderStatusDto Status();

    /// <summary>Reads the folder now (only one read at a time) and tells what it gave.</summary>
    Task<ThemeFolderStatusDto> ScanAsync(CancellationToken ct);
}

internal sealed class ThemeFolderService(IThemeService themes, ISettingsService settings, IOptions<WilcoOptions> options, TimeProvider time,
    ILogger<ThemeFolderService> logger) : IThemeFolderService, IHostedService, IDisposable
{
    private readonly SemaphoreSlim _Gate = new(1, 1);
    private ThemeFolderStatusDto _Status = new() { Folder = "" };

    /// <summary>Themes folder: that of the configuration (<c>Wilco:ThemesDirectory</c>), otherwise "themes" in the data directory.</summary>
    internal string Folder => Path.GetFullPath(string.IsNullOrWhiteSpace(options.Value.ThemesDirectory)
        ? Path.Combine(options.Value.DataDirectory, "themes")
        : options.Value.ThemesDirectory);

    public ThemeFolderStatusDto Status() => _Status with { Folder = Folder };

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await ScanAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Dossier des thèmes non lu au démarrage");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _Gate.Dispose();

    public async Task<ThemeFolderStatusDto> ScanAsync(CancellationToken ct)
    {
        await _Gate.WaitAsync(ct);
        try
        {
            var folder = Folder;
            var read = ReadFolder(folder);
            var known = await themes.VersionsAsync(ct);
            var steps = ThemeFolderRules.Plan(read.Select(r => r.Entry), known);
            var items = new List<ThemeFolderItemDto>();
            foreach (var step in steps)
                items.Add(await ApplyAsync(step, read.First(r => r.Entry == step.Entry), ct));

            var previous = _Status.Items.ToDictionary(i => i.FileName, StringComparer.OrdinalIgnoreCase);
            foreach (var item in items.Where(i => i.Action == ThemeFolderAction.Refuse))
                if (!previous.TryGetValue(item.FileName, out var before) || before.Reason != item.Reason)
                    logger.LogWarning("Thème du dossier refusé : {File} : {Reason}", item.FileName, item.Reason);

            _Status = new ThemeFolderStatusDto { Folder = folder, ScannedAt = time.GetUtcNow(), Items = items };
            return _Status;
        }
        finally
        {
            _Gate.Release();
        }
    }

    private async Task<ThemeFolderItemDto> ApplyAsync(ThemeFolderStep step, FolderFile file, CancellationToken ct)
    {
        var item = new ThemeFolderItemDto { FileName = step.Entry.FileName, Action = step.Action, ThemeName = step.Entry.ThemeName, Reason = step.Reason };
        if (step.Action is not (ThemeFolderAction.Add or ThemeFolderAction.Replace))
            return item;
        try
        {
            await themes.ImportFromFolderAsync(step.Entry.ThemeId!, file.Manifest!, file.Bytes, step.Entry.FileName, step.Action == ThemeFolderAction.Replace, ct);
            logger.LogInformation("Thème « {Theme} » importé depuis le dossier ({File})", step.Entry.ThemeName, step.Entry.FileName);
            return item;
        }
        catch (Exception ex) when (ex is ApiException or DbUpdateException)
        {
            return item with { Action = ThemeFolderAction.Refuse, Reason = ex is ApiException ? ex.Message : Messages.Theme_Error_Manifest };
        }
    }

    /// <summary>Reads the .zip files of the folder (nothing else), each bounded like the manual import; an unreadable file becomes a refusal.</summary>
    private List<FolderFile> ReadFolder(string folder)
    {
        var files = new List<FolderFile>();
        var maxBytes = settings.GetInteger(SecuritySettings.ThemeMaxMegabytes) * 1024 * 1024;
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly).Where(f => ThemeFolderRules.IsCandidate(f.Name)))
                files.Add(ReadFile(info, maxBytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Dossier des thèmes illisible : {Folder}", folder);
        }

        return files;
    }

    private static FolderFile ReadFile(FileInfo info, long maxBytes)
    {
        FolderFile Refused(string reason) => new(new ThemeFolderEntry(info.Name, "", null, null, reason), [], null);

        // A symbolic link could lead outside the folder: never followed. File gone or unreadable since the listing: refused alone, the
        // other files of the folder are read.
        try
        {
            if (info.LinkTarget is not null)
                return Refused(F(Messages.Theme_Folder_Unreadable, info.Name));
            if (info.Length > maxBytes)
                return Refused(F(Messages.Theme_Error_TooLarge, DisplayFormat.Bytes(maxBytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused(F(Messages.Theme_Folder_Unreadable, info.Name));
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(info.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused(F(Messages.Theme_Folder_Unreadable, ex.Message));
        }

        var reading = ThemePackage.Read(bytes, maxBytes);
        var fingerprint = ThemeFolderRules.Fingerprint(bytes);
        return reading.Manifest is { } manifest
            ? new FolderFile(new ThemeFolderEntry(info.Name, fingerprint, ThemeTokens.Slug(manifest.Name), manifest.Name, null), bytes, manifest)
            : new FolderFile(new ThemeFolderEntry(info.Name, fingerprint, null, reading.Name, reading.Error ?? Messages.Theme_Error_Manifest), bytes, null);
    }

    private sealed record FolderFile(ThemeFolderEntry Entry, byte[] Bytes, ThemeManifest? Manifest);
}
