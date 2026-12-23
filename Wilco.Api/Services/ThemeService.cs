using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Themes: wilco (base) shipped, the others added as .zip by an administrator and offered to all; each person
///     chooses theirs in My account; the sign-in page and the emails take the default theme from Settings.
/// </summary>
public interface IThemeService
{
    /// <summary>Themes of the list: the added ones then wilco, with who chose them.</summary>
    Task<IReadOnlyList<ThemeDto>> ListAsync(CancellationToken ct);

    /// <summary>Manifests and versions served to the interface, and the default theme.</summary>
    Task<ThemeCatalogDto> CatalogAsync(CancellationToken ct);

    /// <summary>File of a theme (logo, background), null if it does not exist.</summary>
    Task<ThemeFileDto?> FileAsync(string id, string path, CancellationToken ct);

    /// <summary>Check of a .zip, without saving anything.</summary>
    ThemeCheckDto Check(byte[] zip, string fileName);

    /// <summary>Adds a theme; refused if it is invalid or if its name is already taken. <paramref name="byName" />: display name of who adds it.</summary>
    Task<ThemeDto> AddAsync(byte[] zip, string fileName, AppUser user, string? byName, CancellationToken ct);

    /// <summary>Replaces the .zip of an added theme (same identifier, people's choices kept).</summary>
    Task<ThemeDto> ReplaceAsync(string id, byte[] zip, string fileName, AppUser user, string? byName, CancellationToken ct);

    /// <summary>Version (fingerprint of the .zip) of each added theme, per identifier.</summary>
    Task<IReadOnlyDictionary<string, string>> VersionsAsync(CancellationToken ct);

    /// <summary>
    ///     Adds (<paramref name="replace" /> false) or replaces with a new version the theme of a .zip from the themes folder, already read and
    ///     checked as on manual import; audited "imported from the folder".
    /// </summary>
    Task ImportFromFolderAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, bool replace, CancellationToken ct);

    /// <summary>
    ///     Adds (<paramref name="replace" /> false) or replaces with its new version a theme shipped with the application, its .zip already read and
    ///     checked as on manual import; people's choices and default theme kept; audited "Shipped theme updated: name".
    /// </summary>
    Task ImportShippedAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, bool replace, CancellationToken ct);

    /// <summary>Deletes an added theme; whoever had chosen it goes back to the default theme.</summary>
    Task DeleteAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>.zip of a theme (shipped ones included) and its file name.</summary>
    Task<(byte[] Zip, string FileName)> DownloadAsync(string id, CancellationToken ct);

    /// <summary>Theme of the person.</summary>
    Task<MyThemeDto> GetMineAsync(AppUser user, CancellationToken ct);

    /// <summary>The person's choice; null or empty: back to the default theme.</summary>
    Task<MyThemeDto> SetMineAsync(AppUser user, string? theme, CancellationToken ct);

    /// <summary>Email colours taken from the default theme.</summary>
    Task RefreshMailPaletteAsync(CancellationToken ct);
}

internal sealed class ThemeService : IThemeService
{
    private const string AuditKey = "interface.themes";

    private readonly IDbContextFactory<WilcoDbContext> _Contexts;
    private readonly ISettingsService _Settings;
    private readonly IAuditService _Audit;
    private readonly TimeProvider _Time;
    private readonly ILogger<ThemeService> _Logger;

    /// <summary>One theme choice at a time per person (read then written): two tabs at the same time do not fail.</summary>
    private readonly KeyedLocks _MineLocks = new();

    public ThemeService(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, IAuditService audit, TimeProvider time,
        ILogger<ThemeService> logger)
    {
        (_Contexts, _Settings, _Audit, _Time, _Logger) = (contexts, settings, audit, time, logger);
        _Settings.Changed += definition =>
        {
            if (definition.Key == InterfaceSettings.Theme.Key)
                _ = RefreshQuietlyAsync();
        };
    }

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ThemeDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var rows = await db.Themes.AsNoTracking().OrderBy(t => t.ImportedAt).ThenBy(t => t.Name).Select(t => new { t.Id, t.Name, t.Manifest, t.ImportedAt, t.ImportedBy }).ToListAsync(ct);
        var users = await db.UserThemes.AsNoTracking().GroupBy(u => u.ThemeId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, StringComparer.Ordinal, ct);
        // The added ones first, in the order they were imported (the first one always stays on top), the shipped one after (wilco).
        var list = rows.Select(r => Describe(r.Id, Parse(r.Manifest), users) with { ImportedAt = r.ImportedAt, ImportedBy = r.ImportedBy }).ToList();
        list.AddRange(BuiltInThemes.All.Select(b => Describe(b.Id, b.Manifest, users, builtIn: true)));
        return list;
    }

    public async Task<ThemeCatalogDto> CatalogAsync(CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var rows = await db.Themes.AsNoTracking().Select(t => new { t.Id, t.Manifest, t.Version }).ToListAsync(ct);
        var themes = BuiltInThemes.All.Select(b => new ThemeCatalogEntry { Id = b.Id, Version = "base", Manifest = b.Manifest }).ToList();
        themes.AddRange(rows.Select(r => new ThemeCatalogEntry { Id = r.Id, Version = r.Version, Manifest = Parse(r.Manifest) }));
        var wanted = _Settings.GetText(InterfaceSettings.Theme);
        return new ThemeCatalogDto { Default = themes.Any(t => t.Id == wanted) ? wanted : ThemeTokens.BaseId, Themes = themes };
    }

    /// <summary>Unpacked files of a theme, per number and version: a served image no longer reads the whole archive again (one entry per theme).</summary>
    private readonly ConcurrentDictionary<string, (string Version, IReadOnlyDictionary<string, ThemeFileDto> Files)> _Files = new(StringComparer.Ordinal);

    public async Task<ThemeFileDto?> FileAsync(string id, string path, CancellationToken ct)
    {
        ThemeHead? head;
        await using (var db = await _Contexts.CreateDbContextAsync(ct))
            head = await db.Themes.AsNoTracking().Where(t => t.Id == id).Select(t => new ThemeHead(t.Manifest, t.Version)).FirstOrDefaultAsync(ct);
        if (head is null)
            return null;
        var manifest = Parse(head.Manifest);
        // Only the files the manifest cites (already checked when added) come out.
        if (path != manifest.Logo && path != manifest.Spinner && path != manifest.LogoMail && !manifest.Backgrounds.Values.Contains(path, StringComparer.Ordinal)
            && manifest.Typography?.Fonts.Any(f => f.File == path) != true)
            return null;
        if (!_Files.TryGetValue(id, out var kept) || kept.Version != head.Version)
        {
            if (await FindAsync(id, ct) is not { } row)
                return null;
            kept = (row.Version, ThemePackage.Read(row.Archive, int.MaxValue).Files);
            _Files[id] = kept;
        }

        return kept.Files.GetValueOrDefault(path);
    }

    private sealed record ThemeHead(string Manifest, string Version);

    public ThemeCheckDto Check(byte[] zip, string fileName)
    {
        var reading = ThemePackage.Read(zip, MaxBytes);
        return new ThemeCheckDto
        {
            FileName = Path.GetFileName(fileName ?? ""), Size = zip.Length, Name = reading.Name, Error = reading.Error, Lines = reading.Lines,
            Light = reading.Manifest is { } light ? ThemeTokens.Preview(light, dark: false) : null,
            Dark = reading.Manifest is { } dark ? ThemeTokens.Preview(dark, dark: true) : null,
            // Shown in an img tag (no script runs in it), after the check of the SVG.
            Spinner = reading.Manifest?.Spinner is { } spinner && reading.Files.TryGetValue(spinner, out var file)
                ? $"data:{file.ContentType};base64,{Convert.ToBase64String(file.Content)}"
                : null
        };
    }

    public async Task<ThemeDto> AddAsync(byte[] zip, string fileName, AppUser user, string? byName, CancellationToken ct)
    {
        var manifest = Validate(zip);
        return await InsertAsync(ThemeTokens.Slug(manifest.Name), manifest, zip, fileName, user, By(user, byName), nameof(Messages.AuditText_Theme_Added), ct);
    }

    private async Task<ThemeDto> InsertAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, AppUser user, string by, string auditText,
        CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        if (BuiltInThemes.IsBuiltIn(id) || await db.Themes.AnyAsync(t => t.Id == id, ct))
            throw ApiException.Conflict(F(Messages.Theme_Error_Exists, manifest.Name));
        var row = new ThemeRow
        {
            Id = id, Name = manifest.Name, Manifest = JsonSerializer.Serialize(manifest, _Json), Archive = zip, Version = Version(zip),
            ImportedAt = _Time.GetUtcNow(), ImportedBy = by
        };
        db.Themes.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Two imports of the same name at the same time: the second is refused as a duplicate, never a 500 error.
            throw ApiException.Conflict(F(Messages.Theme_Error_Exists, manifest.Name));
        }

        await _Audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, AuditKey,
            new AuditContext { EntityName = $"Thème « {manifest.Name} »", Detail = AuditDetail.Of(auditText, fileName, zip.Length, manifest.Name) });
        if (DefaultId == id)
            await RefreshMailPaletteAsync(ct);
        return Describe(id, manifest, new Dictionary<string, int>()) with { ImportedAt = row.ImportedAt, ImportedBy = row.ImportedBy };
    }

    public async Task<ThemeDto> ReplaceAsync(string id, byte[] zip, string fileName, AppUser user, string? byName, CancellationToken ct)
    {
        Editable(id);
        var manifest = Validate(zip);
        return await UpdateAsync(id, manifest, zip, fileName, user, By(user, byName), nameof(Messages.AuditText_Theme_Replaced), ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> VersionsAsync(CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        return await db.Themes.AsNoTracking().ToDictionaryAsync(t => t.Id, t => t.Version, StringComparer.Ordinal, ct);
    }

    public async Task ImportFromFolderAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, bool replace, CancellationToken ct)
    {
        var by = Messages.Theme_Folder_ImportedBy;
        if (replace)
            await UpdateAsync(id, manifest, zip, fileName, AppUser.System, by, nameof(Messages.AuditText_Theme_ImportedNewVersion), ct);
        else
            await InsertAsync(id, manifest, zip, fileName, AppUser.System, by, nameof(Messages.AuditText_Theme_Imported), ct);
    }

    public async Task ImportShippedAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, bool replace, CancellationToken ct)
    {
        var by = Messages.Theme_Shipped_ImportedBy;
        if (replace)
            await UpdateAsync(id, manifest, zip, fileName, AppUser.System, by, nameof(Messages.AuditText_Theme_Shipped), ct);
        else
            await InsertAsync(id, manifest, zip, fileName, AppUser.System, by, nameof(Messages.AuditText_Theme_Shipped), ct);
    }

    private async Task<ThemeDto> UpdateAsync(string id, ThemeManifest manifest, byte[] zip, string fileName, AppUser user, string by, string auditText,
        CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var row = await db.Themes.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw NotFound(id);
        (row.Name, row.Manifest, row.Archive, row.Version, row.ImportedAt, row.ImportedBy) =
            (manifest.Name, JsonSerializer.Serialize(manifest, _Json), zip, Version(zip), _Time.GetUtcNow(), by);
        await db.SaveChangesAsync(ct);
        await _Audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, AuditKey,
            new AuditContext { EntityName = $"Thème « {manifest.Name} »", Detail = AuditDetail.Of(auditText, fileName, zip.Length, manifest.Name) });
        if (DefaultId == id)
            await RefreshMailPaletteAsync(ct);
        var users = await db.UserThemes.CountAsync(u => u.ThemeId == id, ct);
        return Describe(id, manifest, new Dictionary<string, int> { [id] = users }) with { ImportedAt = row.ImportedAt, ImportedBy = row.ImportedBy };
    }

    public async Task DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        Editable(id);
        if (DefaultId == id)
            throw ApiException.Conflict(Messages.Theme_Error_IsDefault);
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var row = await db.Themes.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw NotFound(id);
        // Trash: the theme goes there (archive included); the accounts that had chosen it go back to the default theme.
        var users = await db.UserThemes.CountAsync(u => u.ThemeId == id, ct);
        TrashBin.Add(db, TrashKinds.Theme, row.Name, new ThemeTrashSnapshot { Theme = row, Users = users }, user, _Time.GetUtcNow());
        db.Themes.Remove(row);
        db.UserThemes.RemoveRange(db.UserThemes.Where(u => u.ThemeId == id));
        await db.SaveChangesAsync(ct);
        await _Audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, AuditKey,
            new AuditContext { EntityName = $"Thème « {row.Name} »", Detail = AuditDetail.Of(nameof(Messages.AuditText_Theme_Deleted)) });
    }

    public async Task<(byte[] Zip, string FileName)> DownloadAsync(string id, CancellationToken ct)
    {
        if (BuiltInThemes.Find(id) is { } builtIn)
            return (ThemePackage.Zip(builtIn, new Dictionary<string, ThemeFileDto>()), $"{id}-theme.zip");
        var row = await FindAsync(id, ct) ?? throw NotFound(id);
        return (row.Archive, $"{row.Id}-theme.zip");
    }

    public async Task<MyThemeDto> GetMineAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var chosen = (await db.UserThemes.AsNoTracking().FirstOrDefaultAsync(u => u.OwnerId == user.Id, ct))?.ThemeId;
        return await DescribeMineAsync(db, chosen, ct);
    }

    public async Task<MyThemeDto> SetMineAsync(AppUser user, string? theme, CancellationToken ct)
    {
        using var held = await _MineLocks.EnterAsync(user.Id, ct);
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        var chosen = TextRules.NullIfBlank(theme);
        if (chosen is not null && !BuiltInThemes.IsBuiltIn(chosen) && !await db.Themes.AnyAsync(t => t.Id == chosen, ct))
            throw NotFound(chosen);
        var row = await db.UserThemes.FindAsync([user.Id], ct);
        if (chosen is null)
        {
            if (row is not null)
                db.UserThemes.Remove(row);
        }
        else
        {
            if (row is null)
            {
                row = new UserThemeRow { OwnerId = user.Id, ThemeId = chosen };
                db.UserThemes.Add(row);
            }

            row.ThemeId = chosen;
            row.UpdatedAt = _Time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
        return await DescribeMineAsync(db, chosen, ct);
    }

    public async Task RefreshMailPaletteAsync(CancellationToken ct)
    {
        var id = DefaultId;
        var version = "base";
        var manifest = BuiltInThemes.Find(id);
        if (manifest is null)
        {
            var row = await FindAsync(id, ct);
            manifest = row is null ? BuiltInThemes.Base : Parse(row.Manifest);
            version = row?.Version ?? version;
        }

        MailPalette.Set(MailPalette.From(manifest, id, version));
    }

    private async Task RefreshQuietlyAsync()
    {
        try
        {
            await RefreshMailPaletteAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or TimeoutException or Npgsql.NpgsqlException)
        {
            _Logger.LogWarning(ex, "Couleurs des mails non relues après le changement du thème par défaut");
        }
    }

    private async Task<MyThemeDto> DescribeMineAsync(WilcoDbContext db, string? chosen, CancellationToken ct)
    {
        var imported = await db.Themes.AsNoTracking().Select(t => t.Id).ToListAsync(ct);
        var fallback = BuiltInThemes.Existing(DefaultId, imported)!;
        // A chosen theme that no longer exists (deleted): the default theme is followed.
        chosen = BuiltInThemes.Existing(chosen, imported, null);
        return new MyThemeDto { Chosen = chosen, Default = fallback, Effective = chosen ?? fallback };
    }

    private async Task<ThemeRow?> FindAsync(string id, CancellationToken ct)
    {
        await using var db = await _Contexts.CreateDbContextAsync(ct);
        return await db.Themes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
    }

    private static string By(AppUser user, string? byName) => string.IsNullOrWhiteSpace(byName) ? user.Email : byName.Trim()[..Math.Min(byName.Trim().Length, 256)];

    private string DefaultId => _Settings.GetText(InterfaceSettings.Theme);

    private long MaxBytes => _Settings.GetInteger(SecuritySettings.ThemeMaxMegabytes) * 1024 * 1024;

    private ThemeManifest Validate(byte[] zip)
    {
        var reading = ThemePackage.Read(zip, MaxBytes);
        return reading.Manifest ?? throw ApiException.Validation(reading.Error ?? Messages.Theme_Error_Manifest);
    }

    private static void Editable(string id)
    {
        if (BuiltInThemes.IsBuiltIn(id))
            throw ApiException.Validation(Messages.Theme_Error_BuiltIn);
    }

    private static ApiException NotFound(string id) => ApiException.NotFound(F(Messages.Theme_Error_NotFound, id));

    private static ThemeManifest Parse(string json) => JsonSerializer.Deserialize<ThemeManifest>(json, _Json)!;

    private static string Version(byte[] zip) => ThemeFolderRules.Fingerprint(zip);

    private static ThemeDto Describe(string id, ThemeManifest manifest, IReadOnlyDictionary<string, int> users, bool builtIn = false) => new()
    {
        Id = id, Name = manifest.Name, BuiltIn = builtIn, Users = users.GetValueOrDefault(id),
        Light = ThemeTokens.Preview(manifest, dark: false), Dark = ThemeTokens.Preview(manifest, dark: true),
        Typography = manifest.Typography
    };
}

/// <summary>Email colours read again at startup, once the parameters are loaded.</summary>
internal sealed class ThemeMailPaletteLoader(IThemeService themes, ILogger<ThemeMailPaletteLoader> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await themes.RefreshMailPaletteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couleurs des mails : thème par défaut illisible, thème de base gardé");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
