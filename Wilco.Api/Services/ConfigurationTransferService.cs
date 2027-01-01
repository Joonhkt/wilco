using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Wilco.Api.Configuration;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Services;

/// <summary>
///     Administration › Export / Import: the JSON parts of the configuration (Settings, Datacenters and PBS, Permissions and groups,
///     Themes and branding, Schedules). Secrets (token of a datacenter, password of an account) come out excluded or encrypted with the
///     export password, never in clear; the import checks everything before writing, then applies the chosen parts in a single
///     transaction (nothing is written if one part fails).
/// </summary>
public interface IConfigurationTransferService
{
    /// <summary>Number of rows of each part (Export window).</summary>
    Task<ConfigurationSummaryDto> SummaryAsync(CancellationToken ct);

    /// <summary>The <c>.zip</c> package of the requested parts.</summary>
    Task<ConfigurationExportDto> ExportAsync(ConfigurationExportRequest request, AppUser user, CancellationToken ct);

    /// <summary>Checks a package (<paramref name="apply" /> false: nothing is written) or applies it.</summary>
    Task<ConfigurationImportReportDto> ImportAsync(ConfigurationImportRequest request, bool apply, AppUser user, CancellationToken ct);

    /// <summary>The demo package can be loaded: it is there (demo image) and the database has no datacenter.</summary>
    Task<ConfigurationDemoDto> DemoAsync(CancellationToken ct);

    /// <summary>Loads the demo package (JSON parts, merge): without arming, refused outside the demo or on an already filled database.</summary>
    Task<ConfigurationImportReportDto> LoadDemoAsync(AppUser user, CancellationToken ct);
}

internal sealed class ConfigurationTransferService(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    ISettingsService settings,
    IAuditService audit,
    IConfigurationDatabaseService database,
    IDatacenterRepository datacenters,
    IArmingService arming,
    IAccessResolver access,
    IAiKeyStore aiKeys,
    IBrandService brand,
    IOptions<WilcoOptions> options,
    IMemoryCache ciphers,
    TimeProvider time,
    CoffreTransfert coffre,
    ICoffreSecrets coffreSecrets,
    IAccessContext caller,
    ProductionPasskeyGuard passkeyGuard,
    EndpointUrlRules? urls = null,
    IPbsServerRepository? backupServers = null,
    IJobRunner? jobs = null,
    IAuditRepository? journal = null,
    IEtatWilcoService? state = null,
    IHttpContextAccessor? http = null,
    IRightsService? rights = null) : IConfigurationTransferService
{
    private const long Megabyte = 1024 * 1024;

    /// <summary>JSON of the owner columns of a schedule, as the scheduler writes it.</summary>
    private static readonly JsonSerializerOptions _OwnerJson = new(JsonSerializerDefaults.Web);

    private const string SettingsTable = "AppSettings";

    private const string EndpointsTable = "Endpoints";
    private const string ObjectGroupsTable = "ObjectGroups";
    private const string ObjectGroupMembersTable = "ObjectGroupMembers";
    private const string NotificationChoicesTable = "NotificationChoices";

    /// <summary>The tables of each part; their secret columns (encrypted in the database with the API key, or a mere hash).</summary>
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<ITable>> _Parts = new Dictionary<string, IReadOnlyList<ITable>>(StringComparer.Ordinal)
    {
        // "systeme.*" rows (internal markers, encrypted Claude API key): never exported, never imported nor removed.
        [ConfigurationParts.Settings] =
        [
            new Table<SettingRow>(SettingsTable, db => db.AppSettings.Where(s => !s.Key.StartsWith(SettingsService.SystemPrefix)))
            {
                Skip = row => row[nameof(SettingRow.Key)] is JsonValue key && key.TryGetValue<string>(out var text) && text.StartsWith(SettingsService.SystemPrefix, StringComparison.Ordinal),
                // Application address: mail links and OpenID redirect URIs; changed only when armed, through its window.
                Withheld = IsPublicAddress,
                // Value that the Settings screen would refuse (bounds, "javascript:" link, checks specific to a setting): file refused.
                Invalid = SettingRefusal,
                // Author and date: whoever imports, now; those of the file count neither for the summary nor for the write.
                Author = (row, author) =>
                {
                    row.UpdatedBy = author.User.Email;
                    row.UpdatedAt = author.Now;
                }
            }
        ],
        [ConfigurationParts.Datacenters] =
        [
            new Table<EndpointRow>(EndpointsTable, db => db.Endpoints,
                new Secret(nameof(EndpointRow.TokenSecret), MasterEncrypted: true,
                    Vault: row => Text(row, "Id") is { } id ? CleSecret.DuPointAcces(id) : null))
            {
                Destination = SecretDestinations.Of,
                // Replace only removes what "Delete" would remove (environments and Lab datacenter kept).
                KeepRefusal = (db, row, ct) => DatacenterService.LaboRefusalAsync(db, row.Id, row.Name, ct),
                Label = row => row.Name
            },
            // Docker hosts: tied to a datacenter (foreign key), so in its part, after it; no secret (public host key).
            new Table<DockerHostRow>("DockerHosts", db => db.DockerHosts)
        ],
        [ConfigurationParts.Rights] =
        [
            // Role forged in the file: a function outside the catalogue is refused.
            new Table<RoleRow>("Roles", db => db.Roles)
            {
                Invalid = row => ConfigurationImportRules.UnknownFunction(Texts(row, nameof(RoleRow.Functions))) is { } unknown
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Configuration_UnknownFunction, Text(row, nameof(RoleRow.Name)) ?? "?", unknown)
                    : null
            },
            new Table<UserRow>("Users", db => db.Users, new Secret(nameof(UserRow.PasswordHash), MasterEncrypted: false))
            {
                // Password and address of an admin: only their own page, or a reset confirmed by another admin, changes them. The address counts: a reset
                // goes there. The break-glass mark is never set or removed by a file on an account that is already here.
                Kept = (row, author) => author.Admins.Contains(row.Id) || row.BreakGlass ? AdminColumns : [nameof(UserRow.BreakGlass)],
                Label = row => row.Login
            },
            new Table<GroupRow>("Groups", db => db.Groups),
            new Table<GroupMemberRow>("GroupMembers", db => db.GroupMembers),
            // Object groups, before the permissions granted on them: without them, an imported permission would apply to nothing. A built-in group
            // ("dc:…") is computed, never saved: neither read nor written.
            new Table<ObjectGroupRow>(ObjectGroupsTable, db => db.ObjectGroups)
            {
                Skip = row => Text(row, nameof(ObjectGroupRow.Id)) is not { } id || ObjectGroupRules.BuiltInDatacenter(id) is not null
            },
            new Table<ObjectGroupMemberRow>(ObjectGroupMembersTable, db => db.ObjectGroupMembers),
            new Table<RoleAssignmentRow>("RoleAssignments", db => db.RoleAssignments),
            // Default notifications of the roles (profiles): those of a person remain theirs, outside the file; older file: table absent.
            new Table<NotificationChoiceRow>(NotificationChoicesTable, db => db.NotificationChoices.Where(c => c.IsProfile))
            {
                Skip = row => row[nameof(NotificationChoiceRow.IsProfile)] is not JsonValue profile || !profile.TryGetValue<bool>(out var on) || !on
            }
        ],
        [ConfigurationParts.Themes] = [new Table<ThemeRow>("Themes", db => db.Themes), new Table<BrandAssetRow>("BrandAssets", db => db.BrandAssets)],
        [ConfigurationParts.Schedules] =
        [
            new Table<ActionScheduleRow>("ActionSchedules", db => db.ActionSchedules)
            {
                // Owner: whoever imports, never an account written in the file; at the set time, the rest runs with their permissions of the moment.
                // Arming never imported (closed by default): whoever imports re-arms through the normal path (editing the schedule).
                // Switched off: a file starts nothing by itself. The same one here stays as it is.
                AuthorColumns =
                [
                    nameof(ActionScheduleRow.Active), nameof(ActionScheduleRow.NextRunAt), nameof(ActionScheduleRow.UpdatedAt), nameof(ActionScheduleRow.UserId), nameof(ActionScheduleRow.UserEmail),
                    nameof(ActionScheduleRow.UserRolesJson), nameof(ActionScheduleRow.AccessJson), nameof(ActionScheduleRow.PbsArmed),
                    nameof(ActionScheduleRow.Arming), nameof(ActionScheduleRow.LastOutcome), nameof(ActionScheduleRow.LastMessage), nameof(ActionScheduleRow.StoppedByDeparture)
                ],
                Author = (row, author) =>
                {
                    row.UserId = author.User.Id;
                    row.UserEmail = author.User.Email;
                    row.UserRolesJson = JsonSerializer.Serialize(author.User.Roles, _OwnerJson);
                    // Imported by an API/MCP key: its limits stay on what it brings.
                    row.AccessJson = JsonSerializer.Serialize(new AccessInputs(author.User.Id, author.User.Email, [], [], author.Inputs?.Key, author.Inputs?.KeyId),
                        _OwnerJson);
                    row.UpdatedAt = author.Now;
                    row.PbsArmed = false;
                    row.Arming = null;
                    row.Active = false;
                    row.NextRunAt = null;
                    // Off until a person switches it on: nothing that would make it one wilco stopped here.
                    row.LastOutcome = null;
                    row.LastMessage = null;
                    row.StoppedByDeparture = null;
                }
            }
        ],
        // Firewall profiles: merge by key (the mark of the applied rules); their applications remain specific to the installation.
        [ConfigurationParts.FirewallProfiles] = [new Table<FirewallProfileRow>("FirewallProfiles", db => db.FirewallProfiles)],
        // SMTP password, Teams webhook URL, API keys and password of a reverse proxy are encrypted or excluded like the other
        // secrets; private SSH keys (Docker, nodes) only encrypted: without an export password, these tables are not exported at all.
        [ConfigurationParts.Integrations] =
        [
            new Table<IntegrationRow>("Integrations", db => db.Integrations,
                new Secret(nameof(IntegrationRow.Secret), MasterEncrypted: true,
                    Vault: row => IntegrationKey(row) is { } type ? SecretsIntegrations.Cle(SecretsIntegrations.Integrations, type) : null))
            {
                Destination = SecretDestinations.Of
            },
            new Table<ReverseProxyRow>("ReverseProxies", db => db.ReverseProxies,
                new Secret(nameof(ReverseProxyRow.Secret), MasterEncrypted: true,
                    Vault: row => Text(row, "Id") is { } id ? SecretsIntegrations.Cle(SecretsIntegrations.ReverseProxies, id) : null))
            {
                Destination = SecretDestinations.Of,
                // Path read by "cat" on the HAProxy host: validated as on saving.
                Invalid = row => Text(row, nameof(ReverseProxyRow.ConfigPath)) is { } path && !Entities.Validation.ReverseProxyValidator.IsHaproxyConfigPath(path)
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadConfigPath, Text(row, nameof(ReverseProxyRow.Name)) ?? "?")
                    : null
            },
            new Table<DockerKeyRow>("DockerKeys", db => db.DockerKeys,
                new Secret(nameof(DockerKeyRow.PrivateKey), MasterEncrypted: true,
                    Vault: row => row["Id"] is JsonValue id && id.TryGetValue<int>(out var n)
                        ? SecretsIntegrations.Cle(SecretsIntegrations.Docker, n.ToString(CultureInfo.InvariantCulture))
                        : null)) { SecretsOnly = true, Destination = SecretDestinations.Of },
            new Table<NodeSshKeyRow>("NodeSshKeys", db => db.NodeSshKeys,
                new Secret(nameof(NodeSshKeyRow.PrivateKey), MasterEncrypted: true,
                    Vault: _ => CleSecret.DeLaCleSsh())) { SecretsOnly = true, Destination = SecretDestinations.Of }
        ]
    };

    public async Task<ConfigurationSummaryDto> SummaryAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var parts = new List<ConfigurationPartInfo>();
        foreach (var (key, tables) in _Parts)
        {
            var count = 0;
            foreach (var table in tables)
                count += await table.CountAsync(db, ct);
            parts.Add(new ConfigurationPartInfo(key, ConfigurationParts.FileOf(key), count));
        }

        var targets = (await ServersAsync(ct)).Select(d => new ConfigurationArmTarget(d.ToRef(), d.Kind)).ToList();
        return new ConfigurationSummaryDto { Parts = parts, DatabaseBytes = await database.SizeAsync(ct), Targets = targets };
    }

    public async Task<ConfigurationExportDto> ExportAsync(ConfigurationExportRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await ExportCoreAsync(request, user, ct);
        }
        catch (Exception ex) when (Audited(ex))
        {
            await audit.LogAsync(user, AuditActions.ConfigurationExport, AuditEntityTypes.Setting, "configuration", new AuditContext
            {
                EntityName = "Configuration",
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Configuration_Export), request.Database ? "base complète" : string.Join(", ", request.Parts),
                    SecretsWord(request.Secrets))
            }.Failed(ex.Message));
            throw;
        }
    }

    private async Task<ConfigurationExportDto> ExportCoreAsync(ConfigurationExportRequest request, AppUser user, CancellationToken ct)
    {
        var keys = request.Database ? [.. ConfigurationParts.All] : ConfigurationParts.All.Where(request.Parts.Contains).ToList();
        if (keys.Count == 0)
            throw ApiException.Validation(Messages.Configuration_NoPart);
        if (request.Database && request.Secrets != ConfigurationSecrets.Encrypted)
            throw ApiException.Validation(Messages.Configuration_DatabaseNeedsPassword);
        ConfigurationCipher? cipher = null;
        byte[]? salt = null;
        if (request.Secrets == ConfigurationSecrets.Encrypted)
        {
            var minLength = (int)settings.GetInteger(ConfigurationTransferSettings.PasswordMinLength);
            if (!ConfigurationImportRules.PasswordValid(request.Password, minLength))
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_PasswordTooShort, minLength));
            salt = ConfigurationCipher.NewSalt();
            cipher = ConfigurationCipher.Derive(request.Password, salt, ConfigurationCipher.DefaultIterations);
        }

        // Secrets or database: "Permissions and accounts" and arming of each datacenter, refusal audited.
        if (ConfigurationImportRules.ExportGuarded(request.Secrets, request.Database))
        {
            RequireRights(Messages.Configuration_RightsExportCeiling);
            await RequireArmedAsync(user, request.Database ? Messages.Configuration_DatabaseLocked : Messages.Configuration_SecretsLocked, ct);
        }

        var dump = request.Database ? await database.DumpAsync(ct) : null;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var parts = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var infos = new List<ConfigurationPartInfo>();
        foreach (var key in keys)
        {
            var part = new JsonObject();
            var count = 0;
            foreach (var table in _Parts[key])
            {
                if (table.SecretsOnly && cipher is null)
                    continue;
                var rows = await table.ExportAsync(db, secret => cipher is null ? null : cipher.Encrypt(secret), new SecretReader(null, encryption, coffreSecrets), ct);
                count += rows.Count;
                part[table.Name] = new JsonArray([.. rows]);
            }

            parts[key] = part;
            infos.Add(new ConfigurationPartInfo(key, ConfigurationParts.FileOf(key), count));
        }

        var now = time.GetUtcNow();
        var manifest = new ConfigurationManifest
        {
            AppVersion = BuildVersion.Of(typeof(ConfigurationTransferService).Assembly), ExportedAt = now, ExportedBy = user.Email,
            Secrets = request.Secrets, Salt = salt is null ? null : Convert.ToBase64String(salt),
            Iterations = cipher is null ? 0 : ConfigurationCipher.DefaultIterations, Check = cipher?.NewCheck(), Parts = infos,
            DatabaseBytes = dump?.LongLength ?? 0
        };
        var content = ConfigurationPackage.Write(manifest, parts, dump is null ? null : cipher!.EncryptBytes(dump));
        await audit.LogAsync(user, AuditActions.ConfigurationExport, AuditEntityTypes.Setting, "configuration", new AuditContext
        {
            EntityName = "Configuration",
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Configuration_Export), request.Database ? "base complète" : string.Join(", ", keys),
                SecretsWord(request.Secrets))
        });
        return new ConfigurationExportDto
        {
            FileName = ConfigurationPackage.FileName(now, time.LocalTimeZone), ContentBase64 = Convert.ToBase64String(content),
            Secrets = request.Secrets, Parts = infos
        };
    }

    public Task<ConfigurationImportReportDto> ImportAsync(ConfigurationImportRequest request, bool apply, AppUser user, CancellationToken ct) =>
        ImportAsync(request, apply, user, demo: false, ct);

    private async Task<ConfigurationImportReportDto> ImportAsync(ConfigurationImportRequest request, bool apply, AppUser user, bool demo, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var trace = new ImportTrace();
        try
        {
            return await ImportCoreAsync(request, apply, user, demo, trace, ct);
        }
        catch (Exception ex) when (apply && Audited(ex))
        {
            await audit.LogAsync(user, AuditActions.ConfigurationImport, AuditEntityTypes.Setting, "configuration", new AuditContext
            {
                EntityName = "Configuration",
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Configuration_Import), request.Database ? "base complète" : ModesText(trace.Request ?? request),
                    trace.Manifest?.AppVersion ?? "?", trace.Manifest is { } manifest ? SecretsWord(manifest.Secrets) : "?")
            }.Failed(ex.Message));
            throw;
        }
    }

    /// <summary>
    ///     Import key: the PBKDF2 derivation (600,000 iterations) is done only once per password and per file, the following
    ///     clicks (Merge, Replace, Import) find it in memory. Only a key that decrypts the witness is kept.
    /// </summary>
    private ConfigurationCipher ImportCipher(string password, ConfigurationManifest manifest)
    {
        // Iterations and salt come from the file: out of bounds, the derivation could block the server for a very long time.
        if (!ConfigurationImportRules.KdfInBounds(manifest.Iterations, manifest.Salt))
            throw ApiException.BadRequest(Messages.Configuration_NotAPackage, "chiffrement : itérations ou sel hors bornes");
        var salt = Convert.FromBase64String(manifest.Salt ?? "");
        var key = "config-cipher:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{manifest.Iterations}|{Convert.ToBase64String(salt)}|{password}")));
        if (ciphers.TryGetValue(key, out ConfigurationCipher? known) && known is not null && known.Matches(manifest.Check))
            return known;
        var cipher = ConfigurationCipher.Derive(password, salt, manifest.Iterations);
        if (!cipher.Matches(manifest.Check))
            throw new ApiException(ApiErrorCodes.ConfigurationPasswordWrong, Messages.Configuration_PasswordWrong, StatusCodes.Status400BadRequest);
        ciphers.Set(key, cipher, TimeSpan.FromMinutes(settings.GetInteger(ConfigurationTransferSettings.CipherMinutes)));
        return cipher;
    }

    /// <summary>
    ///     "Production arming by passkey" turned on by the file: refused as in Settings if there is neither a passkey address nor an
    ///     administrator passkey (no one could arm production any more).
    /// </summary>
    /// <summary>
    ///     Addresses of the datacenters and PBS of the file checked as on input (format, then neither loopback, nor link-local, nor
    ///     cloud metadata, <see cref="EndpointUrlRules" />), from the check onwards: otherwise the imported token would go to the forged address.
    ///     http refused outside the demo, as on input (<see cref="EndpointUrlRules.AllowsPlainHttp" />); all the refused addresses are returned.
    /// </summary>
    private async Task<IReadOnlyList<string>> EndpointUrlRefusalsAsync(ConfigurationPackageContent package, CancellationToken ct)
    {
        var refusals = new List<string>();
        if (urls is null || !package.Parts.TryGetValue(ConfigurationParts.Datacenters, out var part))
            return refusals;
        foreach (var row in ConfigurationPackage.Rows(part, EndpointsTable))
        {
            var name = Text(row, nameof(EndpointRow.Name)) ?? "?";
            var apiUrl = Text(row, nameof(EndpointRow.ApiUrl));
            var fallbacks = Texts(row, nameof(EndpointRow.FallbackUrls)).ToList();
            var error = Entities.Validation.ProxmoxValidator.ApiUrl(apiUrl, urls.AllowsPlainHttp)
                        ?? Entities.Validation.ProxmoxValidator.FallbackUrls(apiUrl, fallbacks, urls.AllowsPlainHttp);
            if (error is null)
                try
                {
                    await urls.EnsureUrlsAllowedAsync([apiUrl!, .. fallbacks], ct);
                }
                catch (ApiException refused)
                {
                    error = refused.Message;
                }
            if (error is not null)
                refusals.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadEndpointUrl, name, error));
        }

        return refusals;
    }

    /// <summary>
    ///     Passkey settings of the file, under the rules of the Settings page. The arming by passkey is never switched off by an import, which
    ///     carries no signature: a row that switches it off, Replace without its row, or the whole database (its content is not read here).
    /// </summary>
    private async Task RefusePasskeyArmingAsync(ConfigurationImportRequest request, ConfigurationPackageContent package, CancellationToken ct)
    {
        var armingOn = settings.GetBoolean(ZoneSettings.ProductionPasskey);
        if (armingOn && request.Database)
            throw ApiException.Validation(Messages.Error_Setting_ProductionPasskeyOffImport);
        if (!request.Modes.TryGetValue(ConfigurationParts.Settings, out var mode) || !package.Parts.TryGetValue(ConfigurationParts.Settings, out var part))
            return;
        List<string?> FileValues(SettingDefinition definition) => [.. ConfigurationPackage.Rows(part, SettingsTable)
            .Where(row => row[nameof(SettingRow.Key)] is JsonValue key && key.TryGetValue<string>(out var text) && text == definition.Key)
            .Select(row => row[nameof(SettingRow.Value)] is JsonValue value && value.TryGetValue<string>(out var content) ? content : null)];
        string? FileValue(SettingDefinition definition) => FileValues(definition).FirstOrDefault();
        // Every row counts: a key written twice does not hide the one that switches it off.
        var armingRows = FileValues(ZoneSettings.ProductionPasskey);
        if (armingOn && (armingRows.Any(v => v is null || !SettingRules.AsBoolean(v)) || (armingRows.Count == 0 && mode == ConfigurationImportMode.Replace)))
            throw ApiException.Validation(Messages.Error_Setting_ProductionPasskeyOffImport);
        var wanted = armingRows.FirstOrDefault();
        var fileOrigin = FileValue(ZoneSettings.PasskeyOrigin);
        if (wanted is null && fileOrigin is null)
            return;
        var replace = mode == ConfigurationImportMode.Replace;
        // Replace removes the settings absent from the file: an absent address then means "empty", absent arming "off".
        var origin = fileOrigin ?? (replace ? "" : settings.GetText(ZoneSettings.PasskeyOrigin));
        var passkeyOn = wanted is not null ? SettingRules.AsBoolean(wanted) : !replace && settings.GetBoolean(ZoneSettings.ProductionPasskey);
        if (wanted is not null && await passkeyGuard.RefusalAsync(ZoneSettings.ProductionPasskey, wanted, origin, ct) is { } refusal)
            throw ApiException.Validation(refusal);
        // As in Settings: the passkey address is not emptied or broken while arming by passkey is on.
        if (fileOrigin is not null && passkeyGuard.OriginRefusal(ZoneSettings.PasskeyOrigin, fileOrigin, passkeyOn) is { } originRefusal)
            throw ApiException.Validation(originRefusal);
    }

    /// <summary>Armed by passkey, a production is taken out of production with a signature, which an import does not carry: the file is refused.</summary>
    private async Task RefuseLeavingProductionAsync(ConfigurationImportRequest request, ConfigurationPackageContent package, CancellationToken ct)
    {
        if (!settings.GetBoolean(ZoneSettings.ProductionPasskey) || !request.Modes.ContainsKey(ConfigurationParts.Datacenters)
            || !package.Parts.TryGetValue(ConfigurationParts.Datacenters, out var part))
            return;
        // Protection absent from the file: unchanged. Written, only "Production" keeps it, as a number or as text.
        var lowered = ConfigurationPackage.Rows(part, EndpointsTable)
            .Where(row => row.TryGetPropertyValue(nameof(EndpointRow.Protection), out var value) && !IsProduction(value))
            .Select(row => Text(row, nameof(EndpointRow.Id))).OfType<string>().ToList();
        if (lowered.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var names = await db.Endpoints.Where(e => lowered.Contains(e.Id) && e.Protection == DatacenterProtection.Production)
            .OrderBy(e => e.Name).Select(e => e.Name).ToListAsync(ct);
        if (names.Count > 0)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_LeaveProductionImport, ObjectList.Block(names)));
    }

    private static bool IsProduction(JsonNode? value) =>
        value is JsonValue written && (written.TryGetValue<int>(out var number)
            ? number == (int)DatacenterProtection.Production
            : written.TryGetValue<string>(out var text) && text == nameof(DatacenterProtection.Production));

    private async Task<ConfigurationImportReportDto> ImportCoreAsync(ConfigurationImportRequest request, bool apply, AppUser user, bool demo, ImportTrace trace,
        CancellationToken ct)
    {
        var limit = settings.GetInteger(ConfigurationTransferSettings.ImportMaxMegabytes) * Megabyte;
        if (request.ContentBase64.Length / 4 * 3 > limit)
            throw ApiException.Validation(Messages.Configuration_TooLarge);
        ConfigurationPackageContent package;
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(request.ContentBase64);
            package = ConfigurationPackage.Read(bytes, limit);
        }
        catch (Exception ex) when (ex is ConfigurationPackageException or FormatException)
        {
            throw ApiException.BadRequest(Messages.Configuration_NotAPackage, ex.Message);
        }

        var manifest = package.Manifest;
        trace.Manifest = manifest;
        // The client sends all the parts; only those of the file are written, so only they require permissions and arming.
        request = request with { Modes = request.Modes.Where(m => package.Parts.ContainsKey(m.Key)).ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal) };
        trace.Request = request;
        var version = ConfigurationImportRules.CompareVersion(manifest.AppVersion, BuildVersion.Of(typeof(ConfigurationTransferService).Assembly));
        ConfigurationCipher? cipher = null;
        if (manifest.Secrets == ConfigurationSecrets.Encrypted)
        {
            if (string.IsNullOrEmpty(request.Password))
                throw new ApiException(ApiErrorCodes.ConfigurationPasswordRequired, Messages.Configuration_PasswordRequired, StatusCodes.Status400BadRequest);
            cipher = ImportCipher(request.Password, manifest);
        }

        // Version refused before any write (no backup, no restore, no transaction).
        if (apply && !ConfigurationImportRules.Accepts(version))
            throw ApiException.Validation(Messages.Configuration_VersionNewer);
        if (package.Database is not null && cipher is null)
            throw ApiException.BadRequest(Messages.Configuration_NotAPackage, "base sans chiffrement");
        var code = package.Database is null ? null : ConfigurationImportRules.ConfirmationCode(bytes);
        if (apply && user.TokenId is not null && TouchesSecuritySettings(request, package))
            throw ApiException.Forbidden(Messages.Error_ApiToken_NoSecuritySettings);
        // All or nothing: all the errors of the file are listed together from the check onwards, before any reading of the database; a single one
        // refuses the whole file. Production passkey first (its precise refusal: origin, arming).
        var errors = new List<string>();
        try
        {
            await RefusePasskeyArmingAsync(request, package, ct);
            await RefuseLeavingProductionAsync(request, package, ct);
        }
        catch (ApiException refused) when (refused.StatusCode == StatusCodes.Status400BadRequest)
        {
            errors.Add(refused.Message);
        }

        // Forged rows (role with an unknown function, HAProxy path, unknown or out-of-bounds setting, value of the wrong type).
        // Passkey settings refused above: their precise refusal is enough, without the general refusal of the same row.
        var passkeyRefused = errors.Count > 0;
        foreach (var (key, part) in package.Parts)
            foreach (var table in _Parts.GetValueOrDefault(key) ?? [])
                errors.AddRange(table.Refusals([.. ConfigurationPackage.Rows(part, table.Name).Where(row => !passkeyRefused || table.Name != SettingsTable
                    || Text(row, nameof(SettingRow.Key)) is not { } name || (name != ZoneSettings.PasskeyOrigin.Key && name != ZoneSettings.ProductionPasskey.Key))]));
        errors.AddRange(SettingOrderRefusals(request, package));
        errors.AddRange(await EndpointUrlRefusalsAsync(package, ct));
        // Old direct permissions: the Permissions part no longer imports them (no conversion on import: object groups do not
        // travel in this part); those of the database, carried over, remain valid.
        if (LegacyRights(request, package) is > 0 and var legacy)
            errors.Add(Words.Format(legacy, Messages.Configuration_LegacyRights_One, Messages.Configuration_LegacyRights_Many));
        if (errors.Count > 0)
            throw ApiException.Validation(ErrorList(errors, (int)settings.GetInteger(ConfigurationTransferSettings.ImportErrorsShown)));
        if (apply && request.Database)
        {
            // Same mandatory check as the import by parts, in addition to the retyped code.
            await using var check = await contexts.CreateDbContextAsync(ct);
            RequireVerified(request.VerificationToken, await StampAsync(check, bytes, package, request, ct), demo);
            return await ReplaceDatabaseAsync(request, package, cipher!, code, version, user, ct);
        }

        // Permissions, datacenters or integrations written: arming of each datacenter, and "Permissions and accounts" for permissions (otherwise
        // the "Export / import" function alone would amount to administrator). The demo package (file of the image, empty database) is exempt.
        if (apply && !demo)
        {
            if (ConfigurationImportRules.ImportNeedsRights(request.Modes.Keys))
                RequireRights(Messages.Configuration_RightsImportCeiling);
            if (ConfigurationImportRules.ImportNeedsArming(request.Modes.Keys))
                await RequireArmedAsync(user, Messages.Configuration_SecretsLocked, ct);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        // The check writes too, then everything is undone: what the database would refuse is said before the import.
        // A single image of the database: a change made by someone else meanwhile is never taken for one of the file.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        // Check token: the file, the state of the tables it touches and what changes the effect of the import (modes per part, whole
        // database); at import, a file, a configuration or a mode changed since (other administrator, other tab) refuse
        // the import instead of writing something other than the displayed summary. It is mandatory (except for the demo package).
        var stamp = await StampAsync(db, bytes, package, request, ct);
        if (apply)
            RequireVerified(request.VerificationToken, stamp, demo);
        var now = time.GetUtcNow();
        var reports = new List<ConfigurationPartReportDto>();
        // Check without what the import asks for: the secrets of the file are not compared with those kept here (the answer would tell them).
        var blind = !apply && cipher is not null && (!caller.Allows(Capabilities.RightsManage) || (await UnarmedAsync(user, ct)).Count > 0);
        var before = await SecretDestinations.ReadAsync(db, ct);
        var dockers = await db.DockerHosts.AsNoTracking().ToListAsync(ct);
        var points = await db.Endpoints.Select(e => e.Id).ToListAsync(ct);
        // What people hold until now: the admins whose access the file does not touch, then whatever the file takes away, revoked once it is written.
        var held = rights is not null && package.Parts.ContainsKey(ConfigurationParts.Rights) ? await rights.HeldAsync(ct) : null;
        var author = new ImportAuthor(user, now, http?.HttpContext is { } context ? WilcoClaimsTransformation.InputsOf(context) : null)
        {
            Admins = held is null ? new HashSet<string>() : held.Accounts.Where(id => AdminLossRules.IsAdmin(held.State.WithUserEnabled(id, true), id)).ToHashSet(StringComparer.Ordinal)
        };
        var settingsWarnings = new List<string>();
        var legacySkipped = new List<string>();
        foreach (var (key, part) in package.Parts)
        {
            var mode = request.Modes.TryGetValue(key, out var chosen) ? chosen : ConfigurationImportMode.Merge;
            var write = request.Modes.ContainsKey(key) && (apply || !request.Database);
            var diff = ConfigurationDiff.Empty;
            var warnings = key == ConfigurationParts.Settings ? settingsWarnings : [];
            var changes = key == ConfigurationParts.Rights ? new RightsChanges() : null;
            var count = 0;
            var publicAddressWithheld = false;
            var secrets = new SecretReader(cipher, encryption, coffreSecrets) { Blind = blind };
            if (key == ConfigurationParts.Rights)
            {
                legacySkipped.AddRange(SkipLegacyObjectGroups(part, warnings));
                await MatchUsersByLoginAsync(db, part, warnings, ct);
                await MatchObjectGroupsByNameAsync(db, part, warnings, ct);
                await MatchRolesByNameAsync(db, part, ct);
                await MatchRightsByIdentityAsync(db, part, warnings, ct);
            }
            if (key == ConfigurationParts.Datacenters)
                await GiveFreeNumbersAsync(db, part, mode, warnings, ct);
            if (key == ConfigurationParts.Schedules)
                await MatchSchedulesAsync(db, part, ct);
            foreach (var table in _Parts[key])
            {
                // Table absent from the file (older file): neither read nor emptied (Replace); private SSH key never read from a file without secrets.
                if (!ConfigurationPackage.Imports(part, table.Name, table.SecretsOnly, secrets.Excluded))
                    continue;
                var rows = ConfigurationPackage.Rows(part, table.Name);
                if (table.Withheld is { } withheld && rows.Any(withheld))
                    publicAddressWithheld = true;
                count += rows.Count;
                diff += await table.ImportAsync(db, rows, mode, secrets, write, author, changes, warnings, errors, ct);
            }

            if (changes is not null)
                warnings.AddRange(await changes.DescribeAsync(db, ct));
            if (blind && _Parts[key].Any(t => t.HasSecrets))
                warnings.Add(Messages.Configuration_Warning_SecretsNotCompared);
            if (key == ConfigurationParts.Schedules && diff.Added + diff.Replaced > 0)
                warnings.Add(Messages.Configuration_Warning_SchedulesOff);

            if (manifest.Secrets == ConfigurationSecrets.Excluded && key == ConfigurationParts.Datacenters && diff.Added > 0)
                warnings.Add(Messages.Configuration_Warning_Reconnect);
            if (publicAddressWithheld)
                warnings.Add(Messages.Configuration_Warning_PublicAddressWithheld);
            reports.Add(new ConfigurationPartReportDto(key, count, diff, warnings, publicAddressWithheld));
        }

        // Schedules of a datacenter that is neither here nor in the parts ticked: said with what to tick, not with the name of a database rule.
        if (SchedulesWithoutDatacenter(db, points) is { Count: > 0 } lost)
            errors.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_ScheduleDatacenter, ObjectList.Values(lost)));

        // Row unreadable once completed by the database (mandatory column absent from a new row): the whole file is refused, the
        // transaction is not committed (nothing written).
        if (errors.Count > 0)
            throw ApiException.Validation(ErrorList(errors, (int)settings.GetInteger(ConfigurationTransferSettings.ImportErrorsShown)));

        // A passkey signed the schedule as it was: written or removed by the file, it is signed again, as after an edit.
        var schedules = db.ChangeTracker.Entries<ActionScheduleRow>().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => PasskeyScheduling.Owner("plan", e.Entity.Id)).ToList();
        await SaveAsync(db, ct);
        if (schedules.Count > 0)
            await db.PasskeyJobScopes.Where(s => schedules.Contains(s.Reference)).ExecuteDeleteAsync(ct);
        await db.AskForChangedDockersAsync(dockers, time, ct);
        await WaitForAutomaticTasksAsync(db, points, demo, now, ct);
        // Admin given to, or taken from, someone else: the file does not replace the second admin who confirms it on the Permissions page.
        if (held is not null && !demo && request.Modes.ContainsKey(ConfigurationParts.Rights) 
            && await rights!.ImportRefusalAsync(held, db, user, ct) is { } alone)
            throw ApiException.Validation(alone);
        // Secret kept here whose row now goes elsewhere, or that is gone: taken out of the vault with it, whatever the file says.
        var after = await SecretDestinations.ReadAsync(db, ct);
        var moved = SecretDestinations.Moved(before, after, coffreSecrets).Concat(SecretDestinations.Removed(before, after, coffreSecrets)).ToList();
        foreach (var row in SecretDestinations.BoundSettings.Keys.Where(r => moved.Contains(SecretsIntegrations.Cle(SecretsIntegrations.Settings, r))))
            if (await db.AppSettings.Where(s => s.Key == row).ExecuteDeleteAsync(ct) > 0)
                settingsWarnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_SettingSecretCleared,
                    Entities.Localization.Text.T(SecretDestinations.BoundSettings[row].Label)));
        if (apply)
        {
            foreach (var table in _Parts.Where(p => request.Modes.ContainsKey(p.Key)).SelectMany(p => p.Value))
                await table.ResetSequenceAsync(db, ct);
            if (request.Modes.ContainsKey(ConfigurationParts.Datacenters))
                await OperationCounterStore.CatchUpEndpointsAsync(db, ct);
            ct.ThrowIfCancellationRequested();
            var erasure = new VaultErasure(coffreSecrets);
            try
            {
                erasure.Erase(moved);
                await transaction.CommitAsync(CancellationToken.None);
            }
            catch
            {
                erasure.PutBack();
                throw;
            }

            // Committed: what follows goes to its end even if the request is gone. Permissions first (a removed one does not stay active): caches of
            // effective permissions and roles forgotten, open front ends notified.
            if (request.Modes.ContainsKey(ConfigurationParts.Rights))
                access.Invalidate();
            if (request.Modes.ContainsKey(ConfigurationParts.Settings))
                await settings.ReloadAsync(CancellationToken.None);
            // Logo imported with the Themes: the logo kept in memory is forgotten.
            if (request.Modes.ContainsKey(ConfigurationParts.Themes))
                brand.Forget();
        }
        else
            await transaction.RollbackAsync(ct);

        // The check too: its answer compares the file with what is kept here.
        var written = AuditDetail.Of(nameof(Messages.AuditText_Configuration_Import), request.Database ? "base complète" : ModesText(request), manifest.AppVersion,
            SecretsWord(manifest.Secrets));
        await audit.LogAsync(user, AuditActions.ConfigurationImport, AuditEntityTypes.Setting, "configuration", new AuditContext
        {
            EntityName = "Configuration",
            Detail = !apply ? AuditDetail.Of(nameof(Messages.AuditText_Configuration_Check)) + written
                : legacySkipped.Count == 0 ? written
                : AuditDetail.Of(nameof(Messages.AuditText_Configuration_ImportLegacySkipped), ModesText(request), manifest.AppVersion,
                    SecretsWord(manifest.Secrets), ObjectList.Block(legacySkipped))
        });
        if (apply && held is not null && request.Modes.ContainsKey(ConfigurationParts.Rights))
            await rights!.RevokeLostAsync(held, user, CancellationToken.None);
        // Tokens of an old configuration: moved at once from the database to the connector's vault.
        if (apply && !options.Value.VaultBackToDatabase)
            await coffre.TransfererAsync(CancellationToken.None);

        return new ConfigurationImportReportDto
        {
            AppVersion = manifest.AppVersion, ExportedAt = manifest.ExportedAt, ExportedBy = manifest.ExportedBy, Secrets = manifest.Secrets, Version = version,
            Applied = apply, Parts = reports, DatabaseBytes = manifest.DatabaseBytes, ConfirmationCode = code, VerificationToken = stamp
        };
    }

    /// <summary>A datacenter or a PBS that the file adds is like one added by hand: nothing automatic there before a person allows it.</summary>
    private static async Task WaitForAutomaticTasksAsync(WilcoDbContext db, List<string> before, bool demo, DateTimeOffset now, CancellationToken ct)
    {
        var after = await db.Endpoints.Select(e => e.Id).ToListAsync(ct);
        foreach (var gone in before.Except(after))
            await db.EndAutomaticWaitAsync(gone, ct);
        if (demo)
            return;
        foreach (var added in after.Except(before))
            db.AddAutomaticWait(added, now);
        await SaveAsync(db, ct);
    }

    /// <summary>Writes the rows; what the database refuses (value already taken, missing link or column) is said with its table and its rule.</summary>
    private static async Task SaveAsync(WilcoDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException refused && refused.SqlState.StartsWith('2'))
        {
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseRefused, refused.TableName ?? "?",
                refused.ConstraintName ?? refused.ColumnName ?? refused.SqlState));
        }
        catch (InvalidOperationException) when (db.ChangeTracker.Entries().Any(e => e.State == EntityState.Modified))
        {
            // Two existing rows given the same unique value (or the one of each other): refused before it reaches the database.
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseRefused,
                db.ChangeTracker.Entries().First(e => e.State == EntityState.Modified).Metadata.GetTableName(), "unique"));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure })
        {
            throw new ApiException(ApiErrorCodes.ConfigurationStale, Messages.Configuration_Stale, StatusCodes.Status409Conflict);
        }
    }

    /// <summary>The import only applies what has been checked: token absent (outside the demo) or different from the current hash = refusal.</summary>
    private static void RequireVerified(string? token, string stamp, bool demo)
    {
        if (!demo && string.IsNullOrEmpty(token))
            throw new ApiException(ApiErrorCodes.ConfigurationNotVerified, Messages.Configuration_NotVerified, StatusCodes.Status400BadRequest);
        if (token is { Length: > 0 } && !string.Equals(token, stamp, StringComparison.Ordinal))
            throw new ApiException(ApiErrorCodes.ConfigurationStale, Messages.Configuration_Stale, StatusCodes.Status409Conflict);
    }

    /// <summary>
    ///     Hash of the file, the modes chosen per part, the "whole database" option and the current state of the tables of its parts
    ///     (sorted rows): the token returned by the check.
    /// </summary>
    private static async Task<string> StampAsync(WilcoDbContext db, byte[] file, ConfigurationPackageContent package, ConfigurationImportRequest request, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(SHA256.HashData(file));
        hash.AppendData(Encoding.UTF8.GetBytes(request.Database ? "database;" : "parts;"));
        foreach (var (key, mode) in request.Modes.OrderBy(m => m.Key, StringComparer.Ordinal))
            hash.AppendData(Encoding.UTF8.GetBytes($"{key}={(int)mode};"));
        foreach (var key in package.Parts.Keys.Order(StringComparer.Ordinal))
            foreach (var table in _Parts.GetValueOrDefault(key) ?? [])
                hash.AppendData(await table.FingerprintAsync(db, ct));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    ///     All the errors of a file in one message: a single one as is; otherwise their number, then the first <paramref name="shown" />
    ///     (one per line, without the repeated "File refused:") and the number of the others.
    /// </summary>
    internal static string ErrorList(IReadOnlyList<string> errors, int shown)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 1)
            return errors[0];
        shown = Math.Max(1, shown);
        var prefix = string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadSetting, "");
        var lines = errors.Take(shown).Select(e => "• " + (e.StartsWith(prefix, StringComparison.Ordinal) ? e[prefix.Length..] : e));
        var text = string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Errors, errors.Count) + "\n" + string.Join("\n", lines);
        return errors.Count > shown ? text + "\n" + Words.Format(errors.Count - shown, Messages.Configuration_ErrorsMore_One, Messages.Configuration_ErrorsMore_Many) : text;
    }

    /// <summary>
    ///     Pairs of settings ordered (<see cref="SettingRules.OrderedPairs" />, the rule of the Settings screen): value from the file, otherwise the one
    ///     in force (Merge) or the default (Replace removes the settings absent from the file).
    /// </summary>
    private IEnumerable<string> SettingOrderRefusals(ConfigurationImportRequest request, ConfigurationPackageContent package)
    {
        if (!request.Modes.TryGetValue(ConfigurationParts.Settings, out var mode) || !package.Parts.TryGetValue(ConfigurationParts.Settings, out var part))
            return [];
        var file = new Dictionary<SettingDefinition, double>();
        foreach (var row in ConfigurationPackage.Rows(part, SettingsTable))
            if (Text(row, nameof(SettingRow.Key)) is { } key && SettingsCatalog.Find(key) is { Type: SettingType.Integer or SettingType.Decimal } definition
                && row[nameof(SettingRow.Value)] is JsonValue value && value.TryGetValue<string>(out var text) && SettingRules.Validate(definition, text) is null)
                file[definition] = definition.Type == SettingType.Integer ? SettingRules.AsInteger(definition, text) : SettingRules.AsDecimal(definition, text);
        double Current(SettingDefinition definition) =>
            file.TryGetValue(definition, out var number) ? number
            : mode == ConfigurationImportMode.Replace ? SettingRules.AsDecimal(definition, definition.Default)
            : definition.Type == SettingType.Integer ? settings.GetInteger(definition) : settings.GetDecimal(definition);
        return [.. file.Select(f => SettingRules.OrderRefusal(f.Key, f.Value, Current)).OfType<string>()
            .Select(refusal => string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadSetting, refusal))];
    }

    /// <summary>
    ///     An account of the file whose Login already exists here under another Id is matched with the local account (its Id replaces that of the
    ///     file in the accounts, group members and permissions), instead of being added: the Login is unique in the database.
    /// </summary>
    private static async Task MatchUsersByLoginAsync(WilcoDbContext db, JsonObject part, List<string> warnings, CancellationToken ct)
    {
        var users = ConfigurationPackage.Rows(part, "Users");
        if (users.Count == 0)
            return;
        var current = (await db.Users.AsNoTracking().Select(u => new { u.Id, u.Login }).ToListAsync(ct)).Select(u => (u.Id, u.Login)).ToList();
        var file = users.Select(u => (Id: u["Id"]?.GetValue<string>() ?? "", Login: u["Login"]?.GetValue<string>() ?? "")).Where(u => u.Id.Length > 0 && u.Login.Length > 0);
        var map = ConfigurationImportRules.UserIdMap(file, current);
        if (map.Count == 0)
            return;
        foreach (var row in users.Where(u => u["Id"]?.GetValue<string>() is { } id && map.ContainsKey(id)))
            row["Id"] = map[row["Id"]!.GetValue<string>()];
        foreach (var row in ConfigurationPackage.Rows(part, "GroupMembers").Where(r => r["UserId"]?.GetValue<string>() is { } id && map.ContainsKey(id)))
            row["UserId"] = map[row["UserId"]!.GetValue<string>()];
        foreach (var row in ConfigurationPackage.Rows(part, "RoleAssignments").Where(r => IsUserPrincipal(r["PrincipalType"]) && r["PrincipalId"]?.GetValue<string>() is { } id && map.ContainsKey(id)))
            row["PrincipalId"] = map[row["PrincipalId"]!.GetValue<string>()];
        warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_UsersMatched, map.Count));
    }

    /// <summary>
    ///     Default notifications of a role of the file: matched with the local role of the same name (its identifier replaces that of the file),
    ///     otherwise they would go to a role that does not exist here.
    /// </summary>
    private static async Task MatchRolesByNameAsync(WilcoDbContext db, JsonObject part, CancellationToken ct)
    {
        var choices = ConfigurationPackage.Rows(part, NotificationChoicesTable);
        if (choices.Count == 0)
            return;
        var here = (await db.Roles.AsNoTracking().Select(r => new { r.Id, r.Name }).ToListAsync(ct)).ToDictionary(r => r.Name, r => r.Id, StringComparer.Ordinal);
        var map = ConfigurationPackage.Rows(part, "Roles")
            .Where(r => Text(r, nameof(RoleRow.Id)) is not null && Text(r, nameof(RoleRow.Name)) is { } name && here.ContainsKey(name))
            .ToDictionary(r => Text(r, nameof(RoleRow.Id))!, r => here[Text(r, nameof(RoleRow.Name))!], StringComparer.Ordinal);
        foreach (var row in choices.Where(c => Text(c, nameof(NotificationChoiceRow.OwnerId)) is { } id && map.ContainsKey(id)))
            row[nameof(NotificationChoiceRow.OwnerId)] = map[Text(row, nameof(NotificationChoiceRow.OwnerId))!];
    }

    /// <summary>
    ///     Numbers of the datacenters (and of the PBS servers) of the file: one known here keeps its number of here, and one whose number is held by another
    ///     here takes the next free one, never one already given. Said at the check: the backups of its nodes are filed under its number.
    /// </summary>
    private static async Task GiveFreeNumbersAsync(WilcoDbContext db, JsonObject part, ConfigurationImportMode mode, List<string> warnings, CancellationToken ct)
    {
        var rows = ConfigurationPackage.Rows(part, EndpointsTable);
        var here = await db.Endpoints.AsNoTracking().Select(e => new { e.Id, e.Kind, e.Name, e.Number }).ToListAsync(ct);
        var known = here.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var arriving = rows.Where(r => Text(r, nameof(EndpointRow.Id)) is { } id && !known.ContainsKey(id)).ToList();
        foreach (var row in rows.Except(arriving))
            if (Text(row, nameof(EndpointRow.Id)) is { } id)
                row[nameof(EndpointRow.Number)] = known[id].Number;

        var inFile = rows.Select(r => Text(r, nameof(EndpointRow.Id))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var kind in arriving.GroupBy(r => IsEnum(r[nameof(EndpointRow.Kind)], EndpointKind.Pbs) ? EndpointKind.Pbs : EndpointKind.Pve))
        {
            var taken = new HashSet<int>();
            foreach (var one in here.Where(e => e.Kind == kind.Key))
                // Replace: the one absent from the file leaves with its number, unless it cannot be removed.
                if (mode == ConfigurationImportMode.Merge || inFile.Contains(one.Id) || await DatacenterService.LaboRefusalAsync(db, one.Id, one.Name, ct) is not null)
                    taken.Add(one.Number);
            var counter = OperationCounterStore.EndpointKey(kind.Key);
            var given = await db.OperationCounters.Where(c => c.Key == counter).Select(c => c.Value).FirstOrDefaultAsync(ct);
            var last = here.Where(e => e.Kind == kind.Key).Select(e => e.Number).Concat(kind.Select(NumberOf)).Append(given).Max();
            foreach (var row in kind)
            {
                var number = NumberOf(row);
                if (number > 0 && taken.Add(number))
                    continue;
                row[nameof(EndpointRow.Number)] = ++last;
                if (number > 0)
                    warnings.Add(string.Format(CultureInfo.CurrentCulture, kind.Key == EndpointKind.Pve ? Messages.Configuration_Warning_NumberTaken : Messages.Configuration_Warning_PbsNumberTaken,
                        Text(row, nameof(EndpointRow.Name)) ?? "?", number, last));
            }
        }

        static int NumberOf(JsonObject row) => row[nameof(EndpointRow.Number)] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
    }

    /// <summary>
    ///     "Carried over" object groups of an older file (<c>Imported</c> property, absent from the model): the rule that bounded them
    ///     (a datacenter without its Lab, a pool without creation) no longer exists, imported as is they would open more than in
    ///     the original installation. They are left aside with their objects, their place in other groups and the permissions granted on
    ///     them; an object of a kind unknown here too. Each group left aside is named; returns their names (audit log).
    /// </summary>
    private static List<string> SkipLegacyObjectGroups(JsonObject part, List<string> warnings)
    {
        var legacy = ConfigurationPackage.Rows(part, ObjectGroupsTable)
            .Where(row => row["Imported"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on).ToList();
        var ids = legacy.Select(row => Text(row, nameof(ObjectGroupRow.Id))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var names = legacy.Select(row => Text(row, nameof(ObjectGroupRow.Name)) ?? Text(row, nameof(ObjectGroupRow.Id)) ?? "?").ToList();
        Remove(ObjectGroupsTable, legacy.Contains);
        var unknown = Remove(ObjectGroupMembersTable, row => !KnownKind(row[nameof(ObjectGroupMemberRow.Type)]));
        Remove(ObjectGroupMembersTable, row => Text(row, nameof(ObjectGroupMemberRow.GroupId)) is { } group && ids.Contains(group)
            || IsEnum(row[nameof(ObjectGroupMemberRow.Type)], ObjectMemberType.Group) && Text(row, nameof(ObjectGroupMemberRow.MemberId)) is { } member && ids.Contains(member));
        Remove("RoleAssignments", row => IsEnum(row[nameof(RoleAssignmentRow.ScopeType)], ScopeType.Group)
            && Text(row, nameof(RoleAssignmentRow.ScopeId)) is { } scope && ids.Contains(scope));
        foreach (var name in names)
            warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_LegacyObjectGroupSkipped, name));
        if (unknown > 0)
            warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_UnknownObjectKindSkipped, unknown));
        return names;

        int Remove(string table, Func<JsonObject, bool> skipped)
        {
            if (!part.TryGetPropertyValue(table, out var node) || node is not JsonArray rows)
                return 0;
            var gone = rows.OfType<JsonObject>().Where(skipped).ToList();
            foreach (var row in gone)
                rows.Remove(row);
            return gone.Count;
        }

        // Kind written as a number (file format): known only if it exists here; text: left to the reading of the row.
        static bool KnownKind(JsonNode? type) =>
            type is not JsonValue value || !value.TryGetValue<int>(out var number) || Enum.IsDefined((ObjectMemberType)number);
    }

    /// <summary>
    ///     An object group of the file whose name already exists here under another identifier is matched with the local group (its identifier
    ///     replaces that of the file in the groups, their objects, the groups that contain it and the permissions granted on it), instead
    ///     of being added: the name is unique in the database.
    /// </summary>
    private static async Task MatchObjectGroupsByNameAsync(WilcoDbContext db, JsonObject part, List<string> warnings, CancellationToken ct)
    {
        var groups = ConfigurationPackage.Rows(part, ObjectGroupsTable);
        if (groups.Count == 0)
            return;
        var current = await db.ObjectGroups.AsNoTracking().Select(g => new { g.Id, g.Name }).ToListAsync(ct);
        var ids = current.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var byName = current.ToDictionary(g => g.Name, g => g.Id, StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in groups)
            if (Text(row, nameof(ObjectGroupRow.Id)) is { } id && !ids.Contains(id) && Text(row, nameof(ObjectGroupRow.Name)) is { } name
                && byName.TryGetValue(name, out var here))
                map[id] = here;
        if (map.Count == 0)
            return;
        Rename(groups, nameof(ObjectGroupRow.Id), _ => true);
        var members = ConfigurationPackage.Rows(part, ObjectGroupMembersTable);
        Rename(members, nameof(ObjectGroupMemberRow.GroupId), _ => true);
        Rename(members, nameof(ObjectGroupMemberRow.MemberId), row => IsEnum(row[nameof(ObjectGroupMemberRow.Type)], ObjectMemberType.Group));
        Rename(ConfigurationPackage.Rows(part, "RoleAssignments"), nameof(RoleAssignmentRow.ScopeId), row => IsEnum(row[nameof(RoleAssignmentRow.ScopeType)], ScopeType.Group));
        warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_ObjectGroupsMatched, map.Count));

        void Rename(IReadOnlyList<JsonObject> rows, string property, Func<JsonObject, bool> concerned)
        {
            foreach (var row in rows.Where(r => concerned(r) && Text(r, property) is { } id && map.ContainsKey(id)))
                row[property] = map[Text(row, property)!];
        }
    }

    /// <summary>
    ///     Permission of the file already present here (same holder, role and scope) under another number, or duplicated in the file (export
    ///     from before the unique index): matched with the local permission (or the first one), not added; otherwise the unique index cancelled the
    ///     whole import. The number says nothing about another installation: the one of a permission given to someone else here is never reused,
    ///     that permission would be taken away.
    /// </summary>
    private static async Task MatchRightsByIdentityAsync(WilcoDbContext db, JsonObject part, List<string> warnings, CancellationToken ct)
    {
        var rights = ConfigurationPackage.Rows(part, "RoleAssignments");
        if (rights.Count == 0)
            return;
        var here = await db.RoleAssignments.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
        var known = here.Values.ToDictionary(a => Identity(a.PrincipalType, a.PrincipalId, a.Profile, a.ScopeType, a.ScopeId), a => a.Id, StringComparer.Ordinal);
        var read = new List<(JsonObject Row, long Id, string Identity, string Holder)>();
        foreach (var row in rights)
        {
            if (EnumOf<PrincipalType>(row[nameof(RoleAssignmentRow.PrincipalType)]) is not { } principal || Text(row, nameof(RoleAssignmentRow.PrincipalId)) is not { } holder
                || Text(row, nameof(RoleAssignmentRow.Profile)) is not { } profile || EnumOf<ScopeType>(row[nameof(RoleAssignmentRow.ScopeType)]) is not { } scope
                || row[nameof(RoleAssignmentRow.Id)] is not JsonValue idValue || !idValue.TryGetValue<long>(out var id))
                continue;
            var scopeId = Text(row, nameof(RoleAssignmentRow.ScopeId));
            read.Add((row, id, Identity(principal, holder, profile, scope, scopeId), Identity(principal, holder, "", scope, scopeId)));
        }

        var kept = read.Where(r => known.ContainsKey(r.Identity)).Select(r => known[r.Identity]).ToHashSet();
        var (matched, added) = (0, 0L);
        foreach (var (row, id, identity, holder) in read)
        {
            if (known.TryGetValue(identity, out var number))
            {
                if (number == id)
                    continue;
                row[nameof(RoleAssignmentRow.Id)] = number;
                matched++;
                continue;
            }

            // Same number, holder and scope: the role changed since the export, it is updated. Anything else is added, PostgreSQL numbers it.
            var updates = here.TryGetValue(id, out var old) && !kept.Contains(id) && Identity(old.PrincipalType, old.PrincipalId, "", old.ScopeType, old.ScopeId) == holder;
            known[identity] = old is null || updates ? id : --added;
            row[nameof(RoleAssignmentRow.Id)] = known[identity];
        }

        if (matched > 0)
            warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_RightsAlreadyPresent, matched));

        static string Identity(PrincipalType principal, string holder, string profile, ScopeType scope, string? scopeId) =>
            string.Join('\u001f', principal, holder, profile, scope, scopeId ?? "\0");
    }

    /// <summary>
    ///     Schedules of the file: the same one is known by its creation time, not by its number, which another schedule may have here. That other one stays as
    ///     it is, and the one of the file takes the next free number.
    /// </summary>
    private static async Task MatchSchedulesAsync(WilcoDbContext db, JsonObject part, CancellationToken ct)
    {
        var rows = ConfigurationPackage.Rows(part, "ActionSchedules");
        var here = await db.ActionSchedules.AsNoTracking().Select(s => new { s.Id, s.Name, s.DatacenterId, s.CreatedAt }).ToListAsync(ct);
        var last = here.Select(s => s.Id).Concat(rows.Select(NumberOf)).DefaultIfEmpty(0).Max();
        var taken = new HashSet<int>();
        foreach (var row in rows.Where(r => NumberOf(r) > 0))
        {
            var (number, created) = (NumberOf(row), row[nameof(ActionScheduleRow.CreatedAt)] is JsonValue value && value.TryGetValue<DateTimeOffset>(out var at) ? at : default);
            var same = here.FirstOrDefault(s => s.Id == number && s.CreatedAt == created)
                       ?? here.FirstOrDefault(s => s.CreatedAt == created && s.Name == Text(row, nameof(ActionScheduleRow.Name))
                                                   && s.DatacenterId == Text(row, nameof(ActionScheduleRow.DatacenterId)));
            var target = same?.Id ?? (here.Any(s => s.Id == number) ? ++last : number);
            if (!taken.Add(target))
                taken.Add(target = ++last);
            row[nameof(ActionScheduleRow.Id)] = target;
        }

        static int NumberOf(JsonObject row) => row[nameof(ActionScheduleRow.Id)] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
    }

    /// <summary>Names of the schedules about to be written whose datacenter would not exist.</summary>
    private static List<string> SchedulesWithoutDatacenter(WilcoDbContext db, List<string> here)
    {
        var written = db.ChangeTracker.Entries<ActionScheduleRow>().Where(e => e.State is EntityState.Added or EntityState.Modified).Select(e => e.Entity).ToList();
        if (written.Count == 0)
            return [];
        var servers = db.ChangeTracker.Entries<EndpointRow>().ToList();
        var known = here.Except(servers.Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id)).Concat(servers.Where(e => e.State == EntityState.Added).Select(e => e.Entity.Id))
            .ToHashSet(StringComparer.Ordinal);
        return [.. written.Where(s => !known.Contains(s.DatacenterId)).Select(s => s.Name)];
    }

    private static TEnum? EnumOf<TEnum>(JsonNode? node) where TEnum : struct, Enum =>
        node is not JsonValue value ? null
        : value.TryGetValue<int>(out var number) ? (TEnum)Enum.ToObject(typeof(TEnum), number)
        : value.TryGetValue<string>(out var text) && Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed) ? parsed
        : null;

    private static bool IsUserPrincipal(JsonNode? type) => IsEnum(type, PrincipalType.User);

    /// <summary>Value of an enumeration in a row of the file: its number (written by the export) or its name.</summary>
    private static bool IsEnum<TEnum>(JsonNode? type, TEnum expected) where TEnum : struct, Enum =>
        type is JsonValue value && (value.TryGetValue<int>(out var number) ? number == Convert.ToInt32(expected, CultureInfo.InvariantCulture)
            : value.TryGetValue<string>(out var text) && string.Equals(text, expected.ToString(), StringComparison.OrdinalIgnoreCase));

    public async Task<ConfigurationDemoDto> DemoAsync(CancellationToken ct)
    {
        if (!File.Exists(options.Value.DemoPackagePath))
            return new ConfigurationDemoDto();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return new ConfigurationDemoDto { Available = !await db.Endpoints.AnyAsync(ct) };
    }

    public async Task<ConfigurationImportReportDto> LoadDemoAsync(AppUser user, CancellationToken ct)
    {
        if (!(await DemoAsync(ct)).Available)
            throw ApiException.InvalidState(Messages.Configuration_DemoUnavailable);
        var content = await File.ReadAllBytesAsync(options.Value.DemoPackagePath, ct);
        return await ImportAsync(new ConfigurationImportRequest
        {
            ContentBase64 = Convert.ToBase64String(content), Password = ConfigurationDemo.Password,
            Modes = ConfigurationParts.All.ToDictionary(p => p, _ => ConfigurationImportMode.Merge)
        }, apply: true, user, demo: true, ct);
    }

    /// <summary>
    ///     Total replacement: code typed again, arming of each datacenter, database decrypted, then automatic backup, restore and
    ///     migrations (the backup is put back if one fails). Noted in the audit log of the restored database.
    /// </summary>
    private async Task<ConfigurationImportReportDto> ReplaceDatabaseAsync(ConfigurationImportRequest request, ConfigurationPackageContent package,
        ConfigurationCipher cipher, string? code, ConfigurationVersionStatus version, AppUser user, CancellationToken ct)
    {
        if (package.Database is null || code is null)
            throw ApiException.Validation(Messages.Configuration_NoDatabase);
        if (!string.Equals(request.ConfirmationCode?.Trim(), code, StringComparison.Ordinal))
            throw ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_DatabaseRetype, code));
        RequireRights(Messages.Configuration_RightsImportCeiling);
        await RequireArmedAsync(user, Messages.Configuration_DatabaseLocked, ct);
        if (!cipher.TryDecryptBytes(package.Database, out var dump))
            throw new ApiException(ApiErrorCodes.ConfigurationPasswordWrong, Messages.Configuration_PasswordWrong, StatusCodes.Status400BadRequest);
        using var replacement = jobs?.EnterDatabaseReplacement();
        var held = rights is null ? null : await rights.HeldAsync(ct);
        Dictionary<CleSecret, SecretDestination> before;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            before = await SecretDestinations.ReadAsync(db, ct);
        var erasure = new VaultErasure(coffreSecrets);
        string backup;
        try
        {
            backup = await database.ReplaceAsync(dump, async (db, token) =>
            {
                await DatabaseReplacement.HoldPlannedAsync(db, time.GetUtcNow(), token);
                await SignOutStore.WriteAsync(db, SignOutStore.Everyone, time.GetUtcNow().ToUnixTimeMilliseconds(), token);
                await DatabaseReplacement.EraseMovedSecretsAsync(db, before, coffreSecrets, erasure, token);
            }, ct);
        }
        catch
        {
            erasure.PutBack();
            throw;
        }

        // Replaced: what follows goes to its end even if the request is gone, permissions first.
        access.Invalidate();
        await settings.ReloadAsync(CancellationToken.None);
        aiKeys.Forget();
        brand.Forget();
        // The audit chain goes on from the last line of this database, in the open: the entry below says so.
        if (journal is not null)
            await journal.AcceptDatabaseAsync(CancellationToken.None);
        state?.RelireChaine();
        if (jobs is not null)
            await jobs.DatabaseReplacedAsync(CancellationToken.None);
        var manifest = package.Manifest;
        await audit.LogAsync(user, AuditActions.ConfigurationImport, AuditEntityTypes.Setting, "configuration", new AuditContext
        {
            EntityName = "Configuration",
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Configuration_Import), $"base complète (sauvegarde {backup})", manifest.AppVersion,
                SecretsWord(manifest.Secrets))
        });
        if (held is not null)
            await rights!.RevokeLostAsync(held, user, CancellationToken.None);
        return new ConfigurationImportReportDto
        {
            AppVersion = manifest.AppVersion, ExportedAt = manifest.ExportedAt, ExportedBy = manifest.ExportedBy, Secrets = manifest.Secrets, Version = version,
            Applied = true, DatabaseBytes = manifest.DatabaseBytes, Backup = backup
        };
    }

    /// <summary>
    ///     Full database, exported secrets, imported permissions, datacenters or integrations: all access to the datacenters depends on it, each must be
    ///     armed (none on an empty database). <paramref name="message" />: the refusal, with the list of datacenters to arm.
    /// </summary>
    private async Task RequireArmedAsync(AppUser user, string message, CancellationToken ct)
    {
        var unarmed = await UnarmedAsync(user, ct);
        if (unarmed.Count > 0)
            throw ApiException.Locked(string.Format(CultureInfo.CurrentCulture, message, string.Join(", ", unarmed)), unarmed[0]);
    }

    private async Task<List<string>> UnarmedAsync(AppUser user, CancellationToken ct) =>
        [.. (await ServersAsync(ct)).Where(d => !arming.IsArmed(user.ArmingId, d)).Select(d => d.Name)];

    /// <summary>Datacenters, then PBS servers: the secrets of both are in the file.</summary>
    private async Task<IReadOnlyList<DatacenterRecord>> ServersAsync(CancellationToken ct) =>
        [.. await datacenters.GetAllAsync(ct), .. backupServers is null ? [] : await backupServers.GetAllAsync(ct)];

    /// <summary>Secrets exported or permissions imported: the "Permissions and accounts" function on everything, in addition to "Export / import"
    /// (no. 2 and 3).</summary>
    private void RequireRights(string ceiling)
    {
        if (!caller.Allows(Capabilities.RightsManage))
            throw ApiException.Forbidden(Messages.Configuration_RightsNeeded);
        // Secrets taken out, permissions imported or database replaced: no ceiling can be checked row by row, only whoever has all permissions can do it.
        if (caller.Current is { } current && !GrantCeilingRules.IsFullAdmin(current.Grants))
            throw ApiException.Forbidden(ceiling);
    }

    private static string ModesText(ConfigurationImportRequest request) =>
        string.Join(", ", request.Modes.Select(m => $"{m.Key} ({(m.Value == ConfigurationImportMode.Replace ? "remplacer" : "fusionner")})"));

    /// <summary>Failure noted in the audit log: everything except cancellation and the request to retype the code (normal step of replacing the
    /// database).</summary>
    private static bool Audited(Exception ex) =>
        ex is not OperationCanceledException && ex is not ApiException { Code: ApiErrorCodes.ConfirmationRequired };

    /// <summary>What the import has already read from the file, to note a failure.</summary>
    private sealed class ImportTrace
    {
        public ConfigurationManifest? Manifest { get; set; }

        /// <summary>The request reduced to the parts of the file.</summary>
        public ConfigurationImportRequest? Request { get; set; }
    }

    private static string SecretsWord(ConfigurationSecrets secrets) => secrets == ConfigurationSecrets.Encrypted ? "secrets chiffrés" : "secrets exclus";

    /// <summary>
    ///     A secret column; <paramref name="MasterEncrypted" />: encrypted in the database with the API key (to decrypt before export).
    /// </summary>
    /// <remarks><paramref name="Vault" />: empty column in the database, secret in the connector's vault, under the key derived from the row.</remarks>
    private sealed record Secret(string Property, bool MasterEncrypted, Func<JsonObject, CleSecret?>? Vault = null);

    /// <summary>Who imports, when, and with which inputs of rights (limits of an API/MCP key).</summary>
    private sealed record ImportAuthor(AppUser User, DateTimeOffset Now, AccessInputs? Inputs)
    {
        /// <summary>Local accounts that are admin here before the import (or would be if they were active).</summary>
        public IReadOnlySet<string> Admins { get; init; } = new HashSet<string>();
    }

    /// <summary>What lets someone sign in as an admin: an import leaves it as it is here.</summary>
    private static IReadOnlyList<string> AdminColumns =>
    [
        nameof(UserRow.PasswordHash), nameof(UserRow.MustChangePassword), nameof(UserRow.PasswordChangedAt), nameof(UserRow.Email), nameof(UserRow.EmailVerifiedAt),
        nameof(UserRow.BreakGlass)
    ];

    /// <summary>Type of an integration (name of the enumeration, as in the vault), read as a number or as text.</summary>
    private static string? IntegrationKey(JsonObject row) =>
        row[nameof(IntegrationRow.Type)] is JsonValue value
            ? value.TryGetValue<int>(out var n) && Enum.IsDefined((IntegrationType)n) ? ((IntegrationType)n).ToString()
            : value.TryGetValue<string>(out var text) && Enum.TryParse<IntegrationType>(text, out var parsed) ? parsed.ToString() : null
            : null;

    /// <summary>
    ///     Setting of the file checked as on input (<see cref="SettingRules.Validate" />); a key outside the catalog is refused, named
    ///     (otherwise it would be written and go out again in every export).
    /// </summary>
    internal static string? SettingRefusal(JsonObject row)
    {
        if (row[nameof(SettingRow.Key)] is not JsonValue key || !key.TryGetValue<string>(out var name))
            return string.Format(CultureInfo.CurrentCulture, Messages.Configuration_UnreadableSetting, "?");
        if (SettingsCatalog.Find(name) is not { } definition)
            return string.Format(CultureInfo.CurrentCulture, Messages.Configuration_UnknownSetting, name);
        if (row[nameof(SettingRow.Value)] is not JsonValue value || !value.TryGetValue<string>(out var text))
            return string.Format(CultureInfo.CurrentCulture, Messages.Configuration_UnreadableSetting, Entities.Localization.Text.T(definition.Label));
        return SettingRules.Validate(definition, text) is { } error ? string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadSetting, error) : null;
    }

    private static IEnumerable<string> Texts(JsonObject row, string property) =>
        row[property] is JsonArray items ? items.Select(i => i is JsonValue v && v.TryGetValue<string>(out var t) ? t : "").ToList() : [];

    private static string? Text(JsonObject row, string property) =>
        row[property] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    /// <summary>Reading of the secrets of a file: decrypted with the export password; absent if excluded.</summary>
    private sealed class SecretReader(ConfigurationCipher? cipher, IEncryptionService encryption, ICoffreSecrets coffre)
    {
        /// <summary>The secrets of the file are not compared with those kept here.</summary>
        public bool Blind { get; init; }

        /// <summary>Secret of a row kept in the vault (empty column), in clear in memory only; <c>null</c> if not there.</summary>
        public string? FromVault(Secret secret, JsonObject row) => VaultKey(secret, row) is { } cle ? coffre.Lire(cle) : null;

        private static CleSecret? VaultKey(Secret secret, JsonObject row) => secret.Vault?.Invoke(row);

        public bool Excluded => cipher is null;

        public string? Plain(JsonNode? node) =>
            cipher is not null && node is JsonValue value && value.TryGetValue<string>(out var text) && cipher.TryDecrypt(text, out var plain) ? plain : null;

        public IEncryptionService Encryption => encryption;
    }

    /// <summary>
    ///     Import that would change a security setting, refused to a token (<see cref="SettingsService.RefuseSecurityByToken" />): whole database,
    ///     Settings part in Replace (it also removes the settings absent from the file), or a row of the Security group in the file
    ///     (except the application address, never imported).
    /// </summary>
    internal static bool TouchesSecuritySettings(ConfigurationImportRequest request, ConfigurationPackageContent package) =>
        request.Database
        || (request.Modes.TryGetValue(ConfigurationParts.Settings, out var mode)
            && (mode == ConfigurationImportMode.Replace
                || (package.Parts.TryGetValue(ConfigurationParts.Settings, out var part)
                    && ConfigurationPackage.Rows(part, SettingsTable).Any(row => !IsPublicAddress(row)
                        && row[nameof(SettingRow.Key)] is JsonValue key && key.TryGetValue<string>(out var text)
                        && SettingsCatalog.Find(text) is { } definition && SettingsService.ClosedToToken(definition)))));

    /// <summary>
    ///     Permissions of an old direct scope (datacenter, pool, VM) in the Permissions part chosen at import: refused
    ///     (<see cref="Entities.Validation.RightsValidator.IsLegacyScope" />); 0 if the part is not imported.
    /// </summary>
    internal static int LegacyRights(ConfigurationImportRequest request, ConfigurationPackageContent package) =>
        request.Modes.ContainsKey(ConfigurationParts.Rights) && package.Parts.TryGetValue(ConfigurationParts.Rights, out var part)
            ? ConfigurationPackage.Rows(part, "RoleAssignments").Count(row => row["ScopeType"] is JsonValue value
                && (value.TryGetValue<int>(out var number) ? Enum.IsDefined((ScopeType)number) && Entities.Validation.RightsValidator.IsLegacyScope((ScopeType)number)
                    : value.TryGetValue<string>(out var text) && Enum.TryParse<ScopeType>(text, true, out var scope) && Entities.Validation.RightsValidator.IsLegacyScope(scope)))
            : 0;

    /// <summary>Row of the application address (never imported: it is set when armed, in Settings › Security).</summary>
    private static bool IsPublicAddress(JsonObject row) =>
        row[nameof(SettingRow.Key)] is JsonValue key && key.TryGetValue<string>(out var text) && text == SecuritySettings.PublicAddress.Key;

    private interface ITable
    {
        string Name { get; }

        /// <summary>Rows exported but never imported: neither written nor removed (Replace).</summary>
        Func<JsonObject, bool>? Withheld { get; }

        /// <summary>Table whose row is meaningless without its secret (private SSH key): exported and imported only encrypted.</summary>
        bool SecretsOnly { get; }

        bool HasSecrets { get; }

        /// <summary>Refusal of a row of the file (value that a normal input would not have let through), otherwise null.</summary>
        Func<JsonObject, string?>? Invalid { get; }

        /// <summary>Refusals of the rows of the file, without reading the database: <see cref="Invalid" />, then value of the wrong type (unreadable
        /// row).</summary>
        IEnumerable<string> Refusals(IReadOnlyList<JsonObject> rows);

        /// <summary>Hash of the rows in the database (sorted), for the check token.</summary>
        Task<byte[]> FingerprintAsync(WilcoDbContext db, CancellationToken ct);

        Task<int> CountAsync(WilcoDbContext db, CancellationToken ct);
        Task<IReadOnlyList<JsonObject>> ExportAsync(WilcoDbContext db, Func<string, string?> protect, SecretReader sources, CancellationToken ct);

        Task<ConfigurationDiff> ImportAsync(WilcoDbContext db, IReadOnlyList<JsonObject> rows, ConfigurationImportMode mode, SecretReader secrets, bool write,
            ImportAuthor author, RightsChanges? changes, List<string> warnings, List<string> errors, CancellationToken ct);

        Task ResetSequenceAsync(WilcoDbContext db, CancellationToken ct);
    }

    /// <summary>A table of a part: rows serialized as is (C# property names), primary key read from the EF model.</summary>
    private sealed class Table<T>(string name, Func<WilcoDbContext, IQueryable<T>> set, params Secret[] secrets) : ITable where T : class
    {
        private static readonly JsonSerializerOptions _Json = new();
        private readonly HashSet<string> _SecretAndVolatile = [.. secrets.Select(s => s.Property), .. ConfigurationImportRules.VolatileColumns];

        public string Name => name;

        public bool SecretsOnly { get; init; }

        public bool HasSecrets => secrets.Length > 0;

        /// <summary>Where the secret of a row goes: the file changes it without providing the secret, the old one is erased rather than sent elsewhere.</summary>
        public Func<T, SecretDestination>? Destination { get; init; }

        /// <summary>Rows of the file outside this table (neither read nor written).</summary>
        public Func<JsonObject, bool>? Skip { get; init; }

        public Func<JsonObject, bool>? Withheld { get; init; }

        public Func<JsonObject, string?>? Invalid { get; init; }

        /// <summary>Columns set by the import (author, date): those of the file do not count.</summary>
        public Action<T, ImportAuthor>? Author { get; init; }

        /// <summary>Columns of a row already here that the file never changes (same values as here in the comparison and in the write).</summary>
        public Func<T, ImportAuthor, IReadOnlyList<string>>? Kept { get; init; }

        /// <summary>Replace: reason to keep a row absent from the file (same refusals as the Delete button); null: it goes.</summary>
        public Func<WilcoDbContext, T, CancellationToken, Task<string?>>? KeepRefusal { get; init; }

        /// <summary>Readable name of a removed row, quoted by the Replace warnings.</summary>
        public Func<T, string>? Label { get; init; }

        /// <summary>Columns that <see cref="Author" /> sets (ignored in the comparison): default date and author.</summary>
        public IReadOnlyList<string> AuthorColumns { get; init; } = _AuthorColumns;

        /// <summary>Reading a row from the file alone: required columns may be absent (the database fills them in for a known row).</summary>
        private static readonly JsonSerializerOptions _Lenient = new()
        {
            TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    info =>
                    {
                        foreach (var property in info.Properties)
                            property.IsRequired = false;
                    }
                }
            }
        };

        private static readonly string[] _AuthorColumns = ["UpdatedAt", "UpdatedBy"];

        public IEnumerable<string> Refusals(IReadOnlyList<JsonObject> rows)
        {
            foreach (var row in rows.Where(r => Skip?.Invoke(r) != true))
                if (Invalid?.Invoke(row) is { } invalid)
                    yield return invalid;
                else if (Withheld?.Invoke(row) != true && Unreadable(row, _Lenient) is { } unreadable)
                    yield return unreadable;
        }

        private string? Unreadable(JsonObject row, JsonSerializerOptions options)
        {
            try
            {
                return row.Deserialize<T>(options) is null ? string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadRow, name, "null") : null;
            }
            catch (JsonException ex)
            {
                return string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadRow, name, ex.Message);
            }
        }

        public async Task<byte[]> FingerprintAsync(WilcoDbContext db, CancellationToken ct)
        {
            var rows = await set(db).AsNoTracking().ToListAsync(ct);
            // Columns the comparison ignores (sign-in date, author): a sign-in between "Check" and "Import" does not change the token.
            var texts = rows.Select(r => Stable(ToJson(r)).ToJsonString()).Order(StringComparer.Ordinal);
            return SHA256.HashData(Encoding.UTF8.GetBytes(name + "\n" + string.Join("\n", texts)));
        }

        private static JsonObject Stable(JsonObject row)
        {
            foreach (var column in ConfigurationImportRules.VolatileColumns.Concat(_AuthorColumns))
                row.Remove(column);
            return row;
        }

        public Task<int> CountAsync(WilcoDbContext db, CancellationToken ct) => set(db).CountAsync(ct);

        public async Task<IReadOnlyList<JsonObject>> ExportAsync(WilcoDbContext db, Func<string, string?> protect, SecretReader sources, CancellationToken ct)
        {
            var rows = await set(db).AsNoTracking().ToListAsync(ct);
            return [.. rows.Select(row => Protect(ToJson(row), protect, sources))];
        }

        public async Task<ConfigurationDiff> ImportAsync(WilcoDbContext db, IReadOnlyList<JsonObject> rows, ConfigurationImportMode mode, SecretReader reader,
            bool write, ImportAuthor author, RightsChanges? changes, List<string> warnings, List<string> errors, CancellationToken ct)
        {
            var keys = db.Model.FindEntityType(typeof(T))!.FindPrimaryKey()!.Properties;
            var existing = await set(db).AsNoTracking().ToListAsync(ct);
            var current = new Dictionary<string, (T Entity, JsonObject Json)>(StringComparer.Ordinal);
            foreach (var entity in existing)
            {
                var json = ToJson(entity);
                if (Withheld?.Invoke(json) != true)
                    current[KeyOf(json, keys)!] = (entity, Readable(json, reader));
            }

            var incoming = new List<(string? Key, JsonObject Row)>();
            var keptAccounts = new List<string>();
            foreach (var row in rows.Where(r => Skip?.Invoke(r) != true && Withheld?.Invoke(r) != true))
            {
                var key = KeyOf(row, keys);
                var copy = (JsonObject)row.DeepClone();
                // Older file: a column added since is missing from the row; absent = unchanged, never reset to its default value.
                if (key is not null && current.TryGetValue(key, out var known))
                    foreach (var (property, value) in known.Json.Where(p => !copy.ContainsKey(p.Key) && secrets.All(s => s.Property != p.Key)).ToList())
                        copy[property] = value?.DeepClone();
                if (!reader.Excluded)
                    foreach (var secret in secrets)
                        copy[secret.Property] = reader.Plain(row[secret.Property]);
                if (key is not null && Kept is not null && current.TryGetValue(key, out var here))
                {
                    bool Secret(string property) => secrets.Any(s => s.Property == property);
                    var changed = Kept(here.Entity, author).Where(p => !JsonNode.DeepEquals(copy[p], here.Json[p])).ToList();
                    foreach (var property in changed)
                        copy[property] = here.Json[property]?.DeepClone();
                    // Secret absent from the file: nothing was asked. Check that must not compare the secrets: the answer would tell them.
                    if (changed.Any(p => !Secret(p) || (!reader.Excluded && !reader.Blind && row[p] is not null)))
                        keptAccounts.Add(Label?.Invoke(here.Entity) ?? key);
                }

                incoming.Add((key, copy));
            }

            if (keptAccounts.Count > 0)
                warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_AdminAccessKept, ObjectList.Block(keptAccounts)));

            IReadOnlySet<string> ignored = reader.Excluded || reader.Blind ? _SecretAndVolatile : ConfigurationImportRules.VolatileColumns;
            if (Author is not null)
                ignored = new HashSet<string>([.. ignored, .. AuthorColumns], StringComparer.Ordinal);
            var diff = ConfigurationImportRules.Compare(current.ToDictionary(c => c.Key, c => c.Value.Json), incoming, mode, ignored);
            // Secret absent from the file for a row whose address or identifier changes: the old one is not kept (it would be sent elsewhere).
            var cleared = new HashSet<(string Key, string Property)>();
            foreach (var (key, row) in incoming)
                if (key is not null && Destination is not null && current.TryGetValue(key, out var old))
                    foreach (var secret in secrets.Where(s => reader.Excluded || row[s.Property] is null))
                        if (!Reaches(old.Entity, row))
                            cleared.Add((key, secret.Property));
            if (cleared.Count > 0)
                warnings.Add(Messages.Configuration_Warning_SecretCleared);
            // All or nothing: each row, completed by the database, must be readable; otherwise the whole file is refused (check as well as import).
            foreach (var (key, row) in incoming)
                if (key is not null && Unreadable(row, _Json) is { } unreadable)
                    errors.Add(unreadable);
            // Replace: what "Delete" refuses is kept, and what the cascade would erase is reported, at the check as at the import.
            var kept = new HashSet<string>(StringComparer.Ordinal);
            if (mode == ConfigurationImportMode.Replace)
            {
                var incomingKeys = incoming.Select(i => i.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach (var (key, old) in current.Where(c => !incomingKeys.Contains(c.Key)))
                {
                    // The account of whoever imports is never removed: they would otherwise keep a session without an account.
                    if (old.Entity is UserRow account && (account.Id == (AccountRules.LocalId(author.User.Id) ?? author.User.Id) || (account.Email is { Length: > 0 } && string.Equals(account.Email, author.User.Email, StringComparison.OrdinalIgnoreCase))))
                    {
                        kept.Add(key);
                        warnings.Add(Messages.Configuration_Warning_OwnAccountKept);
                    }
                    else if (KeepRefusal is not null && await KeepRefusal(db, old.Entity, ct) is { } refusal)
                    {
                        kept.Add(key);
                        warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_RowKept, refusal));
                    }
                    else if (await CascadeAsync(db, old.Entity, ct) is { Count: > 0 } linked)
                        warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_Warning_Cascade, Label?.Invoke(old.Entity) ?? key,
                            ObjectList.Block(linked)));
                }

                if (kept.Count > 0)
                    diff = diff with { Removed = diff.Removed - kept.Count, Unchanged = diff.Unchanged + kept.Count };
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (changes is not null && errors.Count == 0)
            {
                foreach (var (key, row) in incoming.Where(i => i.Key is not null && seen.Add(i.Key)))
                    if (!current.TryGetValue(key!, out var old))
                        changes.Added(row.Deserialize<T>(_Json)!);
                    else if (!ConfigurationImportRules.SameRow(old.Json, row, ignored))
                        changes.Replaced(row.Deserialize<T>(_Json)!);
                if (mode == ConfigurationImportMode.Replace)
                    foreach (var (_, old) in current.Where(c => !seen.Contains(c.Key) && !kept.Contains(c.Key)))
                        changes.Removed(old.Entity);
                seen.Clear();
            }

            if (!write || errors.Count > 0)
                return diff;

            foreach (var (key, row) in incoming)
            {
                if (key is null || !seen.Add(key))
                    continue;
                var exists = current.TryGetValue(key, out var old);
                if (exists && ConfigurationImportRules.SameRow(old.Json, row, ignored))
                    continue;
                foreach (var secret in secrets)
                    row[secret.Property] = reader.Excluded || row[secret.Property] is null
                        ? exists && !cleared.Contains((key, secret.Property)) ? ToJson(old.Entity)[secret.Property]?.DeepClone() : EmptySecret(db, secret)
                        : JsonValue.Create(secret.MasterEncrypted ? reader.Encryption.Encrypt(row[secret.Property]!.GetValue<string>()) : row[secret.Property]!.GetValue<string>());
                // Rows read above: an unreadable row here refuses the whole import (transaction not committed), it is never skipped.
                var entity = row.Deserialize<T>(_Json) ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Configuration_BadRow, name, "null"));
                Author?.Invoke(entity, author);
                if (exists)
                    db.Update(entity);
                else
                {
                    // "GENERATED ALWAYS" column (role_assignments): PostgreSQL refuses the number from the file, it assigns one.
                    foreach (var always in keys.Where(k => k.GetValueGenerationStrategy() == NpgsqlValueGenerationStrategy.IdentityAlwaysColumn))
                        always.PropertyInfo?.SetValue(entity, Activator.CreateInstance(always.ClrType));
                    db.Add(entity);
                }
            }

            if (mode == ConfigurationImportMode.Replace)
                foreach (var (_, old) in current.Where(c => !seen.Contains(c.Key) && !kept.Contains(c.Key)))
                    db.Remove(old.Entity);

            return diff;
        }

        /// <summary>The secret kept for a row may still go where the file sends it; a row that cannot be read: no.</summary>
        private bool Reaches(T old, JsonObject row)
        {
            try
            {
                return row.Deserialize<T>(_Lenient) is { } now && Destination!(old).Covers(Destination(now));
            }
            catch (JsonException)
            {
                return false;
            }
        }

        public async Task ResetSequenceAsync(WilcoDbContext db, CancellationToken ct)
        {
            // Rows imported with their number: the sequence restarts after the largest one (columns numbered by PostgreSQL only).
            var entity = db.Model.FindEntityType(typeof(T))!;
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            foreach (var key in entity.FindPrimaryKey()!.Properties.Where(p => p.ValueGenerated == ValueGenerated.OnAdd && (p.ClrType == typeof(int) || p.ClrType == typeof(long))))
            {
                var qualified = entity.GetSchema() is { } schema ? $"\"{schema}\".\"{table.Name}\"" : $"\"{table.Name}\"";
                var column = key.GetColumnName(table)!;
                var sql = string.Concat("SELECT setval(pg_get_serial_sequence('", qualified, "', '", column, "'), GREATEST(COALESCE((SELECT MAX(\"", column,
                    "\") FROM ", qualified, "), 0), 1))");
                await db.Database.ExecuteSqlRawAsync(sql, ct);
            }
        }

        /// <summary>
        ///     Rows of other tables that the database would erase along with this row (cascading foreign key): "snapshot_expiries (2)"; reported
        ///     in the check and in the summary, never erased silently.
        /// </summary>
        private static async Task<List<string>> CascadeAsync(WilcoDbContext db, T row, CancellationToken ct)
        {
            var linked = new List<string>();
            var entity = db.Model.FindEntityType(typeof(T))!;
            var principal = db.Entry(row);
            foreach (var fk in entity.GetReferencingForeignKeys().Where(k => k.DeleteBehavior == DeleteBehavior.Cascade && k.Properties.Count == 1))
            {
                var dependent = fk.DeclaringEntityType;
                if (dependent.GetTableName() is not { } tableName)
                    continue;
                var table = StoreObjectIdentifier.Table(tableName, dependent.GetSchema());
                var column = fk.Properties[0].GetColumnName(table);
                var value = principal.Property(fk.PrincipalKey.Properties[0].Name).CurrentValue;
                if (column is null || value is null)
                    continue;
                var qualified = dependent.GetSchema() is { } schema ? $"\"{schema}\".\"{tableName}\"" : $"\"{tableName}\"";
                var count = await db.Database.SqlQueryRaw<int>(string.Concat("SELECT COUNT(*)::int AS \"Value\" FROM ", qualified, " WHERE \"", column, "\" = {0}"), value)
                    .SingleAsync(ct);
                if (count > 0)
                    linked.Add($"{tableName} ({count})");
            }

            return linked;
        }

        private static JsonObject ToJson(T row) => JsonSerializer.SerializeToNode(row, _Json)!.AsObject();

        private static string? KeyOf(JsonObject row, IReadOnlyList<IProperty> keys)
        {
            var parts = new List<string>(keys.Count);
            foreach (var key in keys)
            {
                if (row[key.Name] is not { } value)
                    return null;
                parts.Add(value.ToJsonString());
            }

            return string.Join("|", parts);
        }

        // Secret absent from a new row: empty ("to reconnect") or null depending on the column.
        private static JsonNode? EmptySecret(WilcoDbContext db, Secret secret) =>
            db.Model.FindEntityType(typeof(T))!.FindProperty(secret.Property)!.IsNullable ? null : JsonValue.Create("");

        private JsonObject Protect(JsonObject row, Func<string, string?> protect, SecretReader sources)
        {
            foreach (var secret in secrets)
                row[secret.Property] = row[secret.Property] is JsonValue value && value.TryGetValue<string>(out var stored) && stored.Length > 0
                    ? protect(secret.MasterEncrypted ? TryDecrypt(sources.Encryption, stored) : stored)
                    : sources.FromVault(secret, row) is { Length: > 0 } gardé ? protect(gardé) : null;
            return row;
        }

        // Database row comparable to the file: secrets in clear text (in memory only, never written).
        private JsonObject Readable(JsonObject row, SecretReader sources)
        {
            foreach (var secret in secrets.Where(s => s.MasterEncrypted))
                if (row[secret.Property] is JsonValue value && value.TryGetValue<string>(out var stored) && stored.Length > 0)
                    row[secret.Property] = TryDecrypt(sources.Encryption, stored);
                else if (sources.FromVault(secret, row) is { Length: > 0 } gardé)
                    row[secret.Property] = gardé;
            return row;
        }

        private static string TryDecrypt(IEncryptionService encryption, string stored)
        {
            try
            {
                return encryption.Decrypt(stored);
            }
            catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException or InvalidOperationException or ArgumentException)
            {
                return "";
            }
        }
    }
}
