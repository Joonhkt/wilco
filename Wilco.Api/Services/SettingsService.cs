using Wilco.Connecteur;
using System.Collections.Concurrent;
using System.Globalization;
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
///     Application parameters (Settings page): value saved in the database, otherwise the catalogue default; the server
///     configuration never gives their value.
///     Synchronous reads without the database (values in memory, loaded at startup before the other services and on each save):
///     a service can read a parameter on each use, the change applies at once.
/// </summary>
/// <remarks>The reads the connector needs (integer, boolean, text) come from <see cref="IConnecteurSettings" />.</remarks>
public interface ISettingsService : IConnecteurSettings
{
    double GetDecimal(SettingDefinition definition);

    /// <summary>All parameters and their value in force, in the order of the page.</summary>
    IReadOnlyList<SettingDto> List();

    /// <summary>Values of the public parameters (useful to the interface of any signed-in person).</summary>
    IReadOnlyDictionary<string, string> PublicValues();

    /// <summary>
    ///     Saves a value. <paramref name="signature" />: answer of an administrator passkey, required to switch off the arming of prod by
    ///     passkey only (<see cref="ProductionPasskeyGuard" />).
    /// </summary>
    Task<SettingDto> SetAsync(string key, string value, AppUser user, CancellationToken ct, PasskeyResponseRequest? signature = null);

    /// <summary>Forgets the saved value: back to the default. Never signed: the arming of prod by passkey is switched off with <see cref="SetAsync" />.</summary>
    Task<SettingDto> ResetAsync(string key, AppUser user, CancellationToken ct);

    Task ReloadAsync(CancellationToken ct);


    /// <summary>
    ///     Only once per database: saves the installation presets (<c>Wilco:SettingsPreset</c> file, SETTINGS_PRESET variable,
    ///     <see cref="SettingsPreset" />) whose parameter has no value yet, traced in the audit as a system change. Without the
    ///     variable, nothing; variable given but file missing, nothing is marked: the file is read at the next startup.
    /// </summary>
    Task ImportPresetAsync(CancellationToken ct);

    /// <summary>
    ///     New database only: its default language is the one of <c>Wilco:Language</c> (WILCO_LANGUAGE of the docker compose), unless the presets
    ///     gave one. An installed wilco keeps its own.
    /// </summary>
    Task StartInLanguageAsync(CancellationToken ct);

    /// <summary>A parameter changed (saved or reset).</summary>
    event Action<SettingDefinition>? Changed;
}

internal sealed class SettingsService(
    IDbContextFactory<WilcoDbContext> contexts,
    IConfiguration configuration,
    IAuditService audit,
    TimeProvider time,
    ProductionPasskeyGuard passkeyGuard,
    ILogger<SettingsService> logger,
    IServiceProvider? services = null) : ISettingsService, IDisposable
{
    /// <summary>Row that marks the installation presets as taken up (never taken up a second time).</summary>
    internal const string PresetMarker = "systeme.prereglages";

    /// <summary>Configuration key of the path of the presets file (in the container).</summary>
    internal const string PresetPathKey = "Wilco:SettingsPreset";

    /// <summary>Prefix of the reserved rows of the parameters table (outside the catalogue).</summary>
    internal const string SystemPrefix = "systeme.";

    private volatile ConcurrentDictionary<string, SettingRow> _Saved = new(StringComparer.Ordinal);

    // One write at a time: two simultaneous saves of the same key (double click) inserted the row twice (internal error).
    private readonly SemaphoreSlim _Writes = new(1, 1);

    public void Dispose() => _Writes.Dispose();

    public event Action<SettingDefinition>? Changed;

    public long GetInteger(SettingDefinition definition) => SettingRules.AsInteger(definition, Current(definition).Value);

    public double GetDecimal(SettingDefinition definition) => SettingRules.AsDecimal(definition, Current(definition).Value);

    public bool GetBoolean(SettingDefinition definition) => SettingRules.AsBoolean(Current(definition).Value);

    public string GetText(SettingDefinition definition) => Current(definition).Value;

    public IReadOnlyList<SettingDto> List() => SettingsCatalog.All.Select(ToDto).ToList();

    public IReadOnlyDictionary<string, string> PublicValues() =>
        SettingsCatalog.All.Where(d => d.Public).ToDictionary(d => d.Key, d => Current(d).Value, StringComparer.Ordinal);

    public async Task<SettingDto> SetAsync(string key, string value, AppUser user, CancellationToken ct, PasskeyResponseRequest? signature = null)
    {
        var definition = Find(key);
        RefuseSecurityByToken(definition, user);
        var (normalized, error) = SettingRules.Normalize(definition, value);
        if (error is not null)
            throw ApiException.Validation(error);

        string before;
        SettingRow row;
        await _Writes.WaitAsync(ct);
        try
        {
            // Checks under the lock: two simultaneous saves of the pair never cross it.
            await RefuseCrossedAsync(definition, normalized!, ct);
            await RefuseUnsignedAsync(definition, normalized!, signature, user, ct);
            before = Current(definition).Value;
            // Saved without change: nothing written, nothing traced in the audit.
            // A value equal to the default is never kept in the database ("Modified" and "Default x · revert" stay consistent): the row is deleted.
            var toDefault = string.Equals(normalized, definition.Default, StringComparison.Ordinal);
            if (string.Equals(before, normalized, StringComparison.Ordinal))
            {
                if (toDefault && _Saved.ContainsKey(key))
                {
                    await using var cleanup = await contexts.CreateDbContextAsync(ct);
                    await cleanup.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);
                    _Saved.TryRemove(key, out _);
                }

                return ToDto(definition);
            }

            row = new SettingRow { Key = key, Value = normalized!, UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email };
            // Before the new address: at no moment does the previous secret stand beside it.
            ct.ThrowIfCancellationRequested();
            await ForgetBoundSecretsAsync(definition, before, row.Value);
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (toDefault)
            {
                await db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);
                _Saved.TryRemove(key, out _);
            }
            else
            {
                var existing = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
                if (existing is null)
                    db.AppSettings.Add(row);
                else
                {
                    existing.Value = row.Value;
                    existing.UpdatedAt = row.UpdatedAt;
                    existing.UpdatedBy = row.UpdatedBy;
                }

                await db.SaveChangesAsync(ct);
                _Saved[key] = row;
            }
        }
        finally
        {
            _Writes.Release();
        }

        // Switched off: it went through only because it was signed (RefuseUnsignedAsync).
        var signed = ProductionPasskeyGuard.SwitchesOff(definition, row.Value, SettingRules.AsBoolean(before)) ? " " + AuditDetail.Of(nameof(Messages.Settings_Audit_Signed)) : "";
        await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, key,
            new AuditContext { EntityName = definition.Label, Detail = Show(definition, before) + " → " + Show(definition, row.Value) + signed });
        Raise(definition);
        return ToDto(definition);
    }

    /// <summary>
    ///     Loki, Prometheus or Grafana address changed origin: the secret tied to it is erased, it is given again
    ///     for the new address; otherwise "Test" sent the kept token to the typed address.
    /// </summary>
    internal async Task ForgetBoundSecretsAsync(SettingDefinition definition, string before, string after)
    {
        if (services is null || BoundSecretRules.SameOrigin(before, after))
            return;
        foreach (var secret in services.GetServices<AddressBoundSecret>().Where(s => s.Address.Key == definition.Key))
        {
            // Goes to completion even if the request is cancelled: never one of several secrets left.
            await secret.ForgetAsync(CancellationToken.None);
            logger.LogInformation("Adresse {Key} changée : {Secret} effacé", definition.Key, secret.Label);
        }
    }

    /// <summary>
    ///     Security settings (Security group, secured zone included: passkeys, arming code and durations, console, account
    ///     lockout…): never by an API token, like arming ("Close security"); otherwise a stolen token switches off the
    ///     passkey or the arming code. Only place: write, back to default and import (<see cref="ConfigurationTransferService" />).
    /// </summary>
    internal static void RefuseSecurityByToken(SettingDefinition definition, AppUser user)
    {
        if (user.TokenId is not null && ClosedToToken(definition))
            throw ApiException.Forbidden(Messages.Error_ApiToken_NoSecuritySettings);
    }

    /// <summary>Setting a token never changes: Security group, or secured zone.</summary>
    internal static bool ClosedToToken(SettingDefinition definition) =>
        definition.Group == SettingGroups.Security || definition.Key.StartsWith(ZonePrefix, StringComparison.Ordinal);

    private const string ZonePrefix = "securite.zone.";

    public async Task<SettingDto> ResetAsync(string key, AppUser user, CancellationToken ct)
    {
        var definition = Find(key);
        RefuseSecurityByToken(definition, user);
        string before;
        await _Writes.WaitAsync(ct);
        try
        {
            before = Current(definition).Value;
            // Already at its default value: nothing to reset, nothing traced.
            if (!_Saved.ContainsKey(key))
                return ToDto(definition);
            // Same checks as on save, on the default value.
            await RefuseCrossedAsync(definition, definition.Default, ct);
            await RefuseUnsignedAsync(definition, definition.Default, null, user, ct);
            ct.ThrowIfCancellationRequested();
            await ForgetBoundSecretsAsync(definition, before, definition.Default);
            await using (var db = await contexts.CreateDbContextAsync(ct))
                await db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);

            _Saved.TryRemove(key, out _);
        }
        finally
        {
            _Writes.Release();
        }

        await audit.LogAsync(user, AuditActions.SettingUpdate, AuditEntityTypes.Setting, key,
            new AuditContext { EntityName = definition.Label, Detail = Show(definition, before) + " → " + Show(definition, Current(definition).Value) + " " + AuditDetail.Of(nameof(Messages.Settings_Audit_Reset)) });
        Raise(definition);
        return ToDto(definition);
    }

    /// <summary>
    ///     Cross-checks of a value: start / end or warning / critical pair never crossed; arming of prod by passkey never switched on without
    ///     an address or an administrator passkey, nor its address emptied while it is on (nobody could arm anymore).
    /// </summary>
    private async Task RefuseCrossedAsync(SettingDefinition definition, string value, CancellationToken ct)
    {
        if (definition.Type == SettingType.Integer && SettingRules.OrderRefusal(definition, SettingRules.AsInteger(definition, value), GetInteger) is { } order)
            throw ApiException.Validation(order);
        if (definition.Type == SettingType.Decimal && SettingRules.OrderRefusal(definition, SettingRules.AsDecimal(definition, value), GetDecimal) is { } decimalOrder)
            throw ApiException.Validation(decimalOrder);
        // Datacenters of the report email: an unknown identifier is refused (otherwise the email went out empty of its figures, saying nothing).
        if (definition.Key == RapportMailSettings.Datacenters.Key && services?.GetService<IDatacenterRepository>() is { } known
            && ReportMailRender.UnknownDatacenter(ReportMailPageRules.SplitIds(value), (await known.GetAllAsync(ct)).Select(d => d.Id)) is { } unknown)
            throw ApiException.Validation(ReportMailRender.UnknownDatacenterText(unknown));
        if (await passkeyGuard.RefusalAsync(definition, value, Current(ZoneSettings.PasskeyOrigin).Value, ct) is { } notReady)
            throw ApiException.Validation(notReady);
        if (passkeyGuard.OriginRefusal(definition, value, GetBoolean(ZoneSettings.ProductionPasskey)) is { } originInUse)
            throw ApiException.Validation(originInUse);
    }

    /// <summary>Arming of prod by passkey switched off: refused without the signature of an administrator passkey, taken under the write lock.</summary>
    private async Task RefuseUnsignedAsync(SettingDefinition definition, string value, PasskeyResponseRequest? signature, AppUser user, CancellationToken ct)
    {
        if (await passkeyGuard.SwitchOffRefusalAsync(definition, value, GetBoolean(ZoneSettings.ProductionPasskey), signature, user, ct) is { } unsigned)
            throw ApiException.Forbidden(unsigned);
    }

    public async Task ReloadAsync(CancellationToken ct)
    {
        // Under the write lock: a save made during the reload is never overwritten by the old value.
        await _Writes.WaitAsync(ct);
        try
        {
            await ReloadLockedAsync(ct);
        }
        finally
        {
            _Writes.Release();
        }
    }

    private async Task ReloadLockedAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AppSettings.AsNoTracking().ToListAsync(ct);
        // New dictionary swapped in one go: no defaults visible during the reload.
        var fresh = new ConcurrentDictionary<string, SettingRow>(StringComparer.Ordinal);
        // "systeme.*" rows (taking up the configuration, encrypted Claude API key): never parameters.
        foreach (var row in rows.Where(r => !r.Key.StartsWith(SystemPrefix, StringComparison.Ordinal)))
        {
            // A key removed from the catalogue (deleted function) stays in the database without effect.
            if (SettingsCatalog.Find(row.Key) is not { } definition)
                logger.LogInformation("Paramètre enregistré inconnu du catalogue, ignoré : {Key}", row.Key);
            // Value refused by this version (stricter bounds or check): the default applies, said once at startup.
            else if (SettingRules.Validate(definition, row.Value) is not null)
                logger.LogWarning("Paramètre enregistré refusé par cette version (illisible ou hors bornes), défaut appliqué : {Key} = « {Value} », défaut « {Default} »",
                    row.Key, row.Value, definition.Default);
            fresh[row.Key] = row;
        }

        var previous = _Saved;
        _Saved = fresh;
        foreach (var key in previous.Keys.Union(fresh.Keys, StringComparer.Ordinal))
        {
            previous.TryGetValue(key, out var before);
            fresh.TryGetValue(key, out var after);
            if (!string.Equals(before?.Value, after?.Value, StringComparison.Ordinal) && SettingsCatalog.Find(key) is { } changed)
                Raise(changed);
        }

        AppIdentity.Set(GetText(IdentitySettings.AppName));
        ApplyUsageThresholds();
        ApplyDefaultLanguage();
    }

    /// <summary>
    ///     Default language (Settings › Interface) set as the culture of background processing (Lab jobs, demo, schedulers): their
    ///     titles and messages no longer take the language of the server's system. A request keeps the language of the person calling.
    /// </summary>
    private void ApplyDefaultLanguage()
    {
        var culture = Languages.CultureOf(Languages.Effective(null, GetText(InterfaceSettings.Language)));
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    public async Task ImportPresetAsync(CancellationToken ct)
    {
        var path = configuration[PresetPathKey];
        if (string.IsNullOrWhiteSpace(path))
            return;

        var now = time.GetUtcNow();
        var imported = new List<SettingRow>();
        IReadOnlyList<(string Id, string Name)> renamed = [];
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.AppSettings.AnyAsync(s => s.Key == PresetMarker, ct))
                return;
            if (!File.Exists(path))
            {
                logger.LogWarning("Préréglages : fichier {Path} introuvable, rien de repris (relu au prochain démarrage)", path);
                return;
            }

            var preset = new FileInfo(path).Length > SettingsPreset.MaxBytes
                ? new SettingsPreset.Result([], [], $"fichier de plus de {SettingsPreset.MaxBytes / 1024} Kio")
                : SettingsPreset.Parse(await File.ReadAllTextAsync(path, ct));
            if (preset.Error is not null)
            {
                logger.LogWarning("Préréglages : fichier {Path} refusé ({Error}), rien de repris", path, preset.Error);
                return;
            }

            foreach (var ignored in preset.Ignored)
                logger.LogWarning("Préréglages : {Ignored}, ignoré", ignored);
            var saved = (await db.AppSettings.Select(s => s.Key).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            foreach (var entry in preset.Values)
            {
                if (saved.Contains(entry.Definition.Key))
                {
                    logger.LogInformation("Préréglages : {Key} a déjà une valeur en base, gardée", entry.Definition.Key);
                    continue;
                }

                var row = new SettingRow { Key = entry.Definition.Key, Value = entry.Value, UpdatedAt = now, UpdatedBy = AppUser.System.Email };
                db.AppSettings.Add(row);
                imported.Add(row);
            }

            renamed = await RenameRolesAsync(db, preset.Roles, now, ct);
            db.AppSettings.Add(new SettingRow { Key = PresetMarker, Value = Path.GetFileName(path), UpdatedAt = now, UpdatedBy = AppUser.System.Email });
            await db.SaveChangesAsync(ct);
        }

        foreach (var (id, name) in renamed)
        {
            logger.LogInformation("Préréglages : rôle {Role} nommé « {Name} »", id, name);
            await audit.LogAsync(AppUser.System, AuditActions.RoleUpdate, AuditEntityTypes.Role, id, new AuditContext
            {
                EntityName = name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Settings_RolePreset), Path.GetFileName(path))
            });
        }

        foreach (var row in imported)
        {
            var definition = SettingsCatalog.Find(row.Key)!;
            _Saved[row.Key] = row;
            logger.LogInformation("Préréglages : {Key} = {Value} enregistré", row.Key, row.Value);
            await audit.LogAsync(AppUser.System, AuditActions.SettingUpdate, AuditEntityTypes.Setting, row.Key, new AuditContext
            {
                EntityName = definition.Label,
                Detail = Show(definition, definition.Default) + " → " + Show(definition, row.Value) + " "
                         + AuditDetail.Of(nameof(Messages.Settings_Audit_Preset), Path.GetFileName(path))
            });
            Raise(definition);
        }
    }

    public async Task StartInLanguageAsync(CancellationToken ct)
    {
        if (Languages.Normalize(configuration["Wilco:Language"]) is not { } language || language == InterfaceSettings.Language.Default)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.AppSettings.AnyAsync(s => s.Key == InterfaceSettings.Language.Key, ct)
            || FirstLaunchRules.IsInstalled(await FirstLaunchService.FactsAsync(db, ct)))
            return;
        var row = new SettingRow { Key = InterfaceSettings.Language.Key, Value = language, UpdatedAt = time.GetUtcNow(), UpdatedBy = AppUser.System.Email };
        db.AppSettings.Add(row);
        await db.SaveChangesAsync(ct);
        _Saved[row.Key] = row;
        ApplyDefaultLanguage();
    }

    /// <summary>
    ///     Built-in roles renamed by the presets (white label): a role still with its original name takes that of the file, a role
    ///     not yet created is created under this name with its original functions; a name already taken is discarded.
    /// </summary>
    private async Task<IReadOnlyList<(string Id, string Name)>> RenameRolesAsync(WilcoDbContext db, IReadOnlyList<SettingsPreset.RoleEntry> roles,
        DateTimeOffset now, CancellationToken ct)
    {
        var renamed = new List<(string, string)>();
        foreach (var role in roles)
        {
            var origin = FunctionCatalog.BuiltInOrigin(role.Id)!;
            var row = await db.Roles.FirstOrDefaultAsync(r => r.Id == role.Id, ct);
            if (await db.Roles.AnyAsync(r => r.Name == role.Name && r.Id != role.Id, ct) || db.Roles.Local.Any(r => r.Name == role.Name && r.Id != role.Id))
                logger.LogWarning("Préréglages : nom « {Name} » déjà pris par un autre rôle, {Role} garde le sien", role.Name, role.Id);
            else if (row is null)
            {
                db.Roles.Add(new RoleRow
                {
                    Id = origin.Id, Name = role.Name, Description = origin.Description, Functions = [.. origin.Functions], BuiltIn = true, CreatedAt = now,
                    CreatedBy = "system"
                });
                renamed.Add((role.Id, role.Name));
            }
            else if (row.BuiltIn && row.Name == origin.Name && row.Name != role.Name)
            {
                row.Name = role.Name;
                row.UpdatedAt = now;
                row.UpdatedBy = AppUser.System.Email;
                renamed.Add((role.Id, role.Name));
            }
        }

        return renamed;
    }

    private (string Value, SettingSource Source) Current(SettingDefinition definition) =>
        Resolve(definition, _Saved.TryGetValue(definition.Key, out var row) ? row : null);

    /// <summary>Value in force of a row read only once: a saved row that became out of bounds (bounds changed by a version) no longer applies.</summary>
    internal static (string Value, SettingSource Source) Resolve(SettingDefinition definition, SettingRow? row) =>
        row is not null && SettingRules.Validate(definition, row.Value) is null
            ? (row.Value, SettingSource.Saved)
            : (definition.Default, SettingSource.Default);

    private SettingDto ToDto(SettingDefinition definition)
    {
        // A single read of the row: a back to default or a reload between two reads must not bring the list down.
        var saved = _Saved.TryGetValue(definition.Key, out var current) ? current : null;
        return BuildDto(definition, saved);
    }

    internal static SettingDto BuildDto(SettingDefinition definition, SettingRow? saved)
    {
        var (value, source) = Resolve(definition, saved);
        var row = source == SettingSource.Saved ? saved : null;
        var ignored = source == SettingSource.Default ? saved?.Value : null;
        return new SettingDto
        {
            Key = definition.Key, Group = definition.Group, Label = definition.Label, Description = definition.Description, Type = definition.Type,
            Default = definition.Default, Min = definition.Min, Max = definition.Max, Unit = definition.Unit, Choices = definition.Choices ?? [],
            RequiresRestart = definition.RequiresRestart, Value = value, Source = source, UpdatedAt = row?.UpdatedAt, UpdatedBy = row?.UpdatedBy,
            IgnoredValue = ignored
        };
    }

    /// <summary>Signals a change; the application name, kept in memory for all texts, is read again here and nowhere else.</summary>
    private void Raise(SettingDefinition definition)
    {
        if (definition.Key == IdentitySettings.AppName.Key)
            AppIdentity.Set(GetText(definition));
        if (definition.Key == InterfaceSettings.Language.Key)
            ApplyDefaultLanguage();
        if (definition.Key == FicheVmSettings.UsageWarningPercent.Key || definition.Key == FicheVmSettings.UsageCriticalPercent.Key)
            ApplyUsageThresholds();
        Changed?.Invoke(definition);
    }

    /// <summary>Gauge thresholds ("Gauges in orange / in red"), kept in memory for the report email.</summary>
    private void ApplyUsageThresholds() =>
        UsageThresholds.Set(UsageThresholds.Of(GetInteger(FicheVmSettings.UsageWarningPercent), GetInteger(FicheVmSettings.UsageCriticalPercent)));

    private static SettingDefinition Find(string key) =>
        SettingsCatalog.Find(key) ?? throw new ApiException(ApiErrorCodes.SettingUnknown, F(Messages.Error_Setting_Unknown, key), StatusCodes.Status404NotFound);

    /// <summary>The value and its unit, the unit in the language of whoever will read the log.</summary>
    private static AuditDetail Show(SettingDefinition definition, string value) =>
        string.IsNullOrEmpty(definition.Unit) ? value : AuditDetail.Verbatim(value + " ") + AuditDetail.Ui(definition.Unit);
}

/// <summary>
///     Loads the saved values at startup (after the migrations), before the services read them: first hosted service
///     registered, it finishes before the others start (a "restart required" parameter is therefore read from the database). Takes up on the way,
///     only once, the installation presets.
/// </summary>
internal sealed class SettingsLoader(ISettingsService settings) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await settings.ReloadAsync(cancellationToken);
        await settings.ImportPresetAsync(cancellationToken);
        await settings.StartInLanguageAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
