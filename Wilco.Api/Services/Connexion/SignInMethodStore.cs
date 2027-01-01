using System.Globalization;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services.Connexion;

/// <summary>OpenID provider ready to serve, secret in clear text: never leaves the API, nor a log (<see cref="ToString" />).</summary>
internal sealed record OidcProvider(
    string Id,
    SignInProviderKind Kind,
    string ButtonName,
    string? Tenant,
    string Authority,
    string ClientId,
    string Secret,
    string Scopes,
    string? GroupsClaim,
    bool GraphGranted,
    string ReturnPath = SignInRules.ReturnPath)
{
    public string SourceLabel => SignInRules.SourceLabel(Kind, ButtonName);

    public override string ToString() => $"{nameof(OidcProvider)} {{ Id = {Id}, Kind = {Kind}, Authority = {Authority} }}";
}

/// <summary>Directory ready to serve, password in clear text: never leaves the API, nor a log (<see cref="ToString" />).</summary>
internal sealed record DirectoryConfig(
    IReadOnlyList<DirectoryServer> Servers,
    string BindUser,
    string Password,
    string BaseDn,
    DirectoryLoginField LoginWith,
    string? UserFilter,
    string? TrustedCertificates)
{
    public string Domain => SignInRules.DomainOf(BaseDn);

    public override string ToString() => $"{nameof(DirectoryConfig)} {{ Servers = {Servers.Count}, BindUser = {BindUser} }}";
}

/// <summary>
///     Sign-in methods of Settings › Security: OpenID providers and directory, secrets encrypted (master key), never returned.
///     Without any provider in the database, the one from the server configuration (AzureAd:TenantId, AzureAd:WebClientId, AzureAd:WebClientSecret)
///     serves as fallback: the previous Microsoft button stays.
/// </summary>
public interface ISignInMethodStore
{
    Task<SignInMethodsDto> GetAsync(CancellationToken ct);
    Task<SignInProviderDto> AddProviderAsync(SignInProviderRequest request, AppUser user, CancellationToken ct);
    Task<SignInProviderDto> UpdateProviderAsync(string id, SignInProviderRequest request, AppUser user, CancellationToken ct);
    Task DeleteProviderAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>The English address is registered at the provider (Entra application set up by wilco): it now sends it.</summary>
    Task UseEnglishReturnPathAsync(string id, AppUser user, CancellationToken ct);
    Task<DirectorySettingsDto> SetDirectoryAsync(DirectorySettingsRequest request, AppUser user, CancellationToken ct);
    Task DeleteDirectoryAsync(AppUser user, CancellationToken ct);

    /// <summary>Buttons of the sign-in page and domain of the directory.</summary>
    Task<SignInOptionsDto> OptionsAsync(CancellationToken ct);
}

internal interface ISignInSecrets
{
    /// <summary>Active providers (the configuration one as fallback), secrets decrypted.</summary>
    Task<IReadOnlyList<OidcProvider>> ProvidersAsync(CancellationToken ct);

    Task<OidcProvider?> ProviderAsync(string id, CancellationToken ct);

    /// <summary>
    ///     False if the source this person came through (directory, provider) is disabled or removed. A secret that cannot be read does not count
    ///     as such; a person never seen at a sign-in has no source here: true.
    /// </summary>
    Task<bool> SourceActiveAsync(string principalId, CancellationToken ct);

    /// <summary>Provider as it would be with this setting (assistant test): secret entered, otherwise the saved one.</summary>
    Task<OidcProvider> DraftAsync(string? id, SignInProviderRequest request, CancellationToken ct);

    /// <summary>Active directory, or null.</summary>
    Task<DirectoryConfig?> DirectoryAsync(CancellationToken ct);

    /// <summary>Directory as it would be with this setting (test): password entered, otherwise the saved one.</summary>
    Task<DirectoryConfig> DirectoryDraftAsync(DirectorySettingsRequest request, CancellationToken ct);

    /// <summary>
    ///     Result of a test: kept on the saved provider (<paramref name="id" />); if successful, its setting is also remembered, so that
    ///     the assistant that saves it as is right after does not show it as "Not tested".
    /// </summary>
    Task RecordProviderTestAsync(OidcProvider tested, string? id, bool ok, bool graphGranted, CancellationToken ct);

    /// <summary>Successful sign-in through this provider: it works ("Works", dated), without waiting for a test.</summary>
    Task RecordProviderSignInAsync(string id, CancellationToken ct);
    Task RecordDirectoryTestAsync(bool ok, int? people, int? groups, CancellationToken ct);
}

internal sealed class SignInMethodStore(
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    IAuditService audit,
    IConfiguration configuration,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    ISettingsService settings,
    IRoleCatalog roles,
    Wilco.Api.Services.EndpointUrlRules urls,
    TimeProvider time,
    ILogger<SignInMethodStore> logger,
    Wilco.Connecteur.Zone.Passkeys.RegistrePortees? portees = null) : ISignInMethodStore, ISignInSecrets
{
    // Last successfully tested setting (fingerprint, secret included, never the secret itself): a provider saved with exactly this
    // setting keeps that test; any other setting goes back to "Not tested".
    private TestedDraft? _LastTested;

    private sealed record TestedDraft(string Fingerprint, bool GraphGranted, DateTimeOffset At);

    public async Task<SignInMethodsDto> GetAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.SignInProviders.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct);
        var people = await db.ExternalPeople.AsNoTracking().GroupBy(p => p.Source).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var counts = people.ToDictionary(p => p.Key, p => p.Count, StringComparer.Ordinal);
        var providers = rows.Select(r => ToDto(r, counts.GetValueOrDefault(r.Id))).ToList();
        if (rows.Count == 0 && ConfigurationProvider() is { } fallback)
            providers.Add(new SignInProviderDto
            {
                Id = fallback.Id, Kind = fallback.Kind, ButtonName = fallback.ButtonName, Tenant = fallback.Tenant, ClientId = fallback.ClientId,
                HasSecret = true, Scopes = fallback.Scopes, GroupsClaim = fallback.GroupsClaim ?? "", FromConfiguration = true,
                PeopleCount = counts.GetValueOrDefault(fallback.Id), ReturnPath = fallback.ReturnPath
            });

        var directory = await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == 1, ct);
        return new SignInMethodsDto
        {
            LocalAccountCount = await db.Users.CountAsync(u => !u.BreakGlass, ct),
            BreakGlassAccounts = (await db.Users.AsNoTracking().Where(u => u.BreakGlass).OrderBy(u => u.CreatedAt).ToListAsync(ct))
                .Select(BreakGlassService.ToDto).ToList(),
            Providers = providers,
            Directory = ToDto(directory, counts.GetValueOrDefault(SignInRules.DirectorySource)),
            RedirectUri = RedirectUri()
        };
    }

    public async Task<SignInProviderDto> AddProviderAsync(SignInProviderRequest request, AppUser user, CancellationToken ct)
    {
        if (SignInValidator.Provider(request, false) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var row = new SignInProviderRow { Id = Guid.NewGuid().ToString("N")[..12], CreatedAt = now, CreatedBy = user.Email };
        Apply(row, request);
        KeepTest(row);
        db.SignInProviders.Add(row);
        await db.SaveChangesAsync(ct);
        await AuditAsync(user, row.Id, row.ButtonName, $"ajout du fournisseur {row.Kind} « {row.ButtonName} » (client {row.ClientId})");
        return ToDto(row, 0);
    }

    public async Task<SignInProviderDto> UpdateProviderAsync(string id, SignInProviderRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.SignInProviders.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.Connexion_Error_ProviderNotFound);
        // Secret kept only for the same destination.
        if (SignInValidator.Provider(request, row.Secret is not null && SignInRules.SameProviderDestination(row.Kind, row.Tenant, row.Issuer, row.ClientId, request)) is { } error)
            throw ApiException.Validation(error);

        if (row.Enabled && !request.Enabled)
            await EnsureAdminLeftAsync(db, row.Id, row.ButtonName, user, ct);
        var secretChanged = !string.IsNullOrWhiteSpace(request.Secret);
        var previousExpiry = row.SecretExpiresOn;
        // Whoever answers at another address signs its people in: both are said.
        var (address, client) = (AddressOf(row), row.ClientId);
        Apply(row, request);
        if (row.LastTestOk is null)
            KeepTest(row);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await SaveAsync(db, row.Enabled ? null : row.Id, ct);
        await AuditAsync(user, row.Id, row.ButtonName,
            $"fournisseur {row.Kind} « {row.ButtonName} » modifié{(AddressOf(row) != address ? $", adresse : {address} → {AddressOf(row)}" : "")}" +
            $"{(row.ClientId != client ? $", application : {client} → {row.ClientId}" : "")}{(secretChanged ? ", secret remplacé" : "")}" +
            $"{(row.SecretExpiresOn != previousExpiry ? $", expiration du secret : {row.SecretExpiresOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "inconnue"}" : "")}{(row.Enabled ? "" : ", désactivé")}");
        return ToDto(row, await db.ExternalPeople.CountAsync(p => p.Source == id, ct));
    }

    public async Task UseEnglishReturnPathAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.SignInProviders.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } row || row.ReturnPath == SignInRules.ReturnPath)
            return;
        row.ReturnPath = SignInRules.ReturnPath;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await db.SaveChangesAsync(ct);
        await AuditAsync(user, row.Id, row.ButtonName, $"fournisseur {row.Kind} « {row.ButtonName} » : adresse de retour {SignInRules.ReturnPath}");
    }

    /// <summary>
    ///     Safeguard: cutting a source signs its people out at once, the caller included. Refused (traced) if they are the only admins and no
    ///     break-glass account can come in: nobody could turn it on again. A caller who comes through no source (server configuration) can.
    /// </summary>
    private async Task EnsureAdminLeftAsync(WilcoDbContext db, string source, string name, AppUser user, CancellationToken ct)
    {
        var people = await db.ExternalPeople.AsNoTracking().Select(p => new { p.Id, p.Source, p.AppRoles }).ToListAsync(ct);
        if (AccountRules.LocalId(user.Id) is null && people.All(p => p.Id != user.Id))
            return;
        var state = await AdminGrantNotifier.ReadAsync(db, await roles.FunctionsAsync(ct), ct);
        // Admin through an Entra application role as well: it is not an assignment.
        var admins = AdminLossRules.Admins(state with { Assignments = [.. state.Assignments, .. people.SelectMany(p => AccessRules.FromLegacyRoles(p.Id, p.AppRoles))] });
        var cut = people.Where(p => p.Source == source).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (admins.Count == 0 || admins.Any(a => !cut.Contains(a.Id)) || await db.Users.AnyAsync(u => u.BreakGlass && u.Enabled, ct))
            return;
        var message = Text.F(Messages.Connexion_Error_LastAdminSource, name);
        await audit.LogAsync(user, AuditActions.SignInMethod, AuditEntityTypes.Setting, source, new AuditContext { EntityName = name, Success = false, Details = message });
        throw ApiException.InvalidState(message);
    }

    /// <summary>
    ///     Saves the change; <paramref name="cut" />: source it removes or disables, whose people lose their API tokens in the same transaction, then
    ///     their signed passkey scopes.
    /// </summary>
    private async Task SaveAsync(WilcoDbContext db, string? cut, CancellationToken ct)
    {
        if (cut is null)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            await RevokeSourceTokensAsync(db, cut, ct);
            await transaction.CommitAsync(ct);
        }

        if (portees is null)
            return;
        // Only those who hold a scope, now or kept for a schedule: a directory may have thousands of people.
        var kept = await db.PasskeyJobScopes.Where(s => s.RevokedAt == null).Select(s => s.UserId).Distinct().ToListAsync(CancellationToken.None);
        var holders = portees.Personnes().Concat(kept).ToHashSet(StringComparer.Ordinal);
        foreach (var person in await db.ExternalPeople.Where(p => p.Source == cut && holders.Contains(p.Id)).Select(p => p.Id).ToListAsync(CancellationToken.None))
            portees.RevoquerPersonne(person);
    }

    /// <summary>
    ///     Source removed or disabled: the API tokens of the people who came through it are revoked (nothing re-reads them there any more, they
    ///     would keep their rights until expiry).
    /// </summary>
    private async Task RevokeSourceTokensAsync(WilcoDbContext db, string source, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var owners = db.ExternalPeople.Where(p => p.Source == source).Select(p => p.Id);
        var revoked = await db.ApiTokens.Where(t => owners.Contains(t.OwnerId) && t.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAt, now), ct);
        if (revoked > 0)
            logger.LogWarning("Source de connexion {Source} retirée ou désactivée : {Count} jeton(s) d'API de ses personnes révoqué(s)", source, revoked);
    }

    public async Task DeleteProviderAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.SignInProviders.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound(Messages.Connexion_Error_ProviderNotFound);
        if (row.Enabled)
            await EnsureAdminLeftAsync(db, row.Id, row.ButtonName, user, ct);
        db.SignInProviders.Remove(row);
        await SaveAsync(db, row.Id, ct);
        await AuditAsync(user, row.Id, row.ButtonName, $"fournisseur {row.Kind} « {row.ButtonName} » retiré");
    }

    public async Task<DirectorySettingsDto> SetDirectoryAsync(DirectorySettingsRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Directories.FirstOrDefaultAsync(d => d.Id == 1, ct);
        // Password kept only for the same directory and the same account.
        if (SignInValidator.Directory(request, KeepsPassword(row, request)) is { } error)
            throw ApiException.Validation(error);
        if (!string.IsNullOrWhiteSpace(request.TrustCertificatePem) && CaCertificatePem.Validate(request.TrustCertificatePem) is { } caError)
            throw ApiException.Validation(caError);
        // Same guard as the test: the read account is never sent to this machine or its link-local network. A directory being turned off is not contacted.
        if (request.Enabled)
            foreach (var server in new[] { request.Server, request.BackupServer }.Select(SignInRules.ParseServer).OfType<DirectoryServer>())
                await urls.EnsureHostAllowedAsync(server.Host, ct);

        if (row is { Enabled: true } && !request.Enabled)
            await EnsureAdminLeftAsync(db, SignInRules.DirectorySource, row.Server, user, ct);
        if (row is null)
        {
            row = new DirectoryRow();
            db.Directories.Add(row);
        }

        var passwordChanged = !string.IsNullOrEmpty(request.Password);
        ApplyDirectory(row, request);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await SaveAsync(db, row.Enabled ? null : SignInRules.DirectorySource, ct);
        await AuditAsync(user, SignInRules.DirectorySource, row.Server,
            $"annuaire {row.Server} (base {row.BaseDn}, compte {row.BindUser}){(passwordChanged ? ", mot de passe remplacé" : "")}" +
            $"{(string.IsNullOrWhiteSpace(request.TrustCertificatePem) ? "" : ", autorité ajoutée à la confiance")}{(row.Enabled ? "" : ", désactivé")}");
        return ToDto(row, await db.ExternalPeople.CountAsync(p => p.Source == SignInRules.DirectorySource, ct));
    }

    public async Task DeleteDirectoryAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Directories.FirstOrDefaultAsync(d => d.Id == 1, ct) ?? throw ApiException.NotFound(Messages.Connexion_Error_DirectoryNotFound);
        if (row.Enabled)
            await EnsureAdminLeftAsync(db, SignInRules.DirectorySource, row.Server, user, ct);
        db.Directories.Remove(row);
        await SaveAsync(db, SignInRules.DirectorySource, ct);
        await AuditAsync(user, SignInRules.DirectorySource, row.Server, $"annuaire {row.Server} retiré");
    }

    public async Task<SignInOptionsDto> OptionsAsync(CancellationToken ct)
    {
        var providers = await ProvidersAsync(ct);
        var directory = await DirectoryAsync(ct);
        return new SignInOptionsDto
        {
            Buttons = providers.Select(p => new SignInButtonDto(p.Id, p.Kind, p.ButtonName)).ToList(),
            DirectoryDomain = directory?.Domain
        };
    }

    // ------------------------------------------------------------------------------------------- Secrets (API seulement)

    public async Task<IReadOnlyList<OidcProvider>> ProvidersAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.SignInProviders.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct);
        if (rows.Count == 0)
            return ConfigurationProvider() is { } fallback ? [fallback] : [];
        return rows.Where(r => r.Enabled).Select(ToProvider).OfType<OidcProvider>().ToList();
    }

    public async Task<OidcProvider?> ProviderAsync(string id, CancellationToken ct) =>
        (await ProvidersAsync(ct)).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    public async Task<bool> SourceActiveAsync(string principalId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // One query: read at each request of a person who came from outside.
        var state = await db.ExternalPeople.Where(p => p.Id == principalId).Select(p => new
        {
            p.Source,
            Active = p.Source == SignInRules.DirectorySource
                ? db.Directories.Any(d => d.Id == 1 && d.Enabled)
                : db.SignInProviders.Any(s => s.Id == p.Source && s.Enabled)
        }).FirstOrDefaultAsync(ct);
        return state is null || state.Active || state.Source == SignInRules.ConfigurationProviderId && ConfigurationProvider() is not null;
    }

    public async Task<OidcProvider> DraftAsync(string? id, SignInProviderRequest request, CancellationToken ct)
    {
        string? stored = null;
        if (id is not null)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            // Secret kept only if the destination is the same: otherwise "Test" would send it to the entered address.
            stored = await db.SignInProviders.AsNoTracking().Where(p => p.Id == id).FirstOrDefaultAsync(ct) is { } kept
                     && SignInRules.SameProviderDestination(kept.Kind, kept.Tenant, kept.Issuer, kept.ClientId, request)
                ? kept.Secret
                : null;
        }

        if (SignInValidator.Provider(request, stored is not null) is { } error)
            throw ApiException.Validation(error);
        var secret = string.IsNullOrWhiteSpace(request.Secret) ? Decrypt(stored) ?? "" : request.Secret.Trim();
        return new OidcProvider(id ?? "test", request.Kind, request.ButtonName.Trim(), request.Tenant?.Trim(),
            SignInRules.Authority(request.Kind, request.Tenant, request.Issuer)!, request.ClientId.Trim(), secret, SignInRules.Scopes(request.Scopes),
            SignInRules.GroupsClaim(request.Kind, request.GroupsClaim), false);
    }

    public async Task<DirectoryConfig?> DirectoryAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == 1, ct);
        return row is { Enabled: true } ? ToConfig(row, Decrypt(row.Password)) : null;
    }

    public async Task<DirectoryConfig> DirectoryDraftAsync(DirectorySettingsRequest request, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Directories.AsNoTracking().FirstOrDefaultAsync(d => d.Id == 1, ct);
        // "Test" with another host and an empty password: the kept password is not sent to the entered host.
        var keeps = KeepsPassword(row, request);
        if (SignInValidator.Directory(request, keeps) is { } error)
            throw ApiException.Validation(error);
        var draft = new DirectoryRow { TrustedCertificates = row?.TrustedCertificates };
        ApplyDirectory(draft, request with { Password = null });
        return ToConfig(draft, string.IsNullOrEmpty(request.Password) ? keeps ? Decrypt(row?.Password) : null : request.Password)!;
    }

    private static bool KeepsPassword(DirectoryRow? row, DirectorySettingsRequest request) =>
        row?.Password is not null && SignInRules.SameDirectoryDestination(row.Server, row.BackupServer, row.BindUser, request);

    public async Task RecordProviderTestAsync(OidcProvider tested, string? id, bool ok, bool graphGranted, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (ok)
            _LastTested = new TestedDraft(Fingerprint(tested), graphGranted, now);
        if (id is null)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.SignInProviders.Where(p => p.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(p => p.LastTestOk, ok).SetProperty(p => p.LastTestAt, now).SetProperty(p => p.GraphGranted, graphGranted), ct);
    }

    public async Task RecordProviderSignInAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.SignInProviders.Where(p => p.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(p => p.LastTestOk, true).SetProperty(p => p.LastTestAt, time.GetUtcNow()), ct);
    }

    /// <summary>Setting saved as tested successfully just before (assistant): "Works", on the test date.</summary>
    private void KeepTest(SignInProviderRow row)
    {
        if (_LastTested is not { } tested || ToProvider(row) is not { } provider || !string.Equals(Fingerprint(provider), tested.Fingerprint, StringComparison.Ordinal))
            return;
        row.LastTestOk = true;
        row.LastTestAt = tested.At;
        row.GraphGranted = tested.GraphGranted;
    }

    /// <summary>Fingerprint of the setting that matters for the test (issuer, client, secret, scopes, groups): SHA-256, never the secret in clear text.</summary>
    private static string Fingerprint(OidcProvider provider) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
        string.Join('\n', provider.Kind, provider.Authority, provider.ClientId, provider.Secret, provider.Scopes, provider.GroupsClaim))));

    public async Task RecordDirectoryTestAsync(bool ok, int? people, int? groups, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Directories.ExecuteUpdateAsync(u => u
            .SetProperty(d => d.LastTestOk, ok).SetProperty(d => d.LastTestAt, time.GetUtcNow())
            .SetProperty(d => d.PeopleCount, d => people ?? d.PeopleCount).SetProperty(d => d.GroupCount, d => groups ?? d.GroupCount), ct);
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>
    ///     Fallback: Entra ID Web application from the configuration (ENTRA_TENANT_ID, ENTRA_WEB_CLIENT_ID, ENTRA_WEB_CLIENT_SECRET). COMPATIBILITY,
    ///     source of the import, which stores it as an Entra provider with its secret in the vault.
    /// </summary>
    private OidcProvider? ConfigurationProvider()
    {
        var tenant = configuration["AzureAd:TenantId"];
        var client = configuration["AzureAd:WebClientId"];
        var secret = configuration["AzureAd:WebClientSecret"];
        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(secret))
            return null;
        return new OidcProvider(SignInRules.ConfigurationProviderId, SignInProviderKind.Entra, SignInRules.DefaultButtonName(SignInProviderKind.Entra), tenant.Trim(),
            SignInRules.Authority(SignInProviderKind.Entra, tenant, null)!, client.Trim(), secret.Trim(), SignInRules.Scopes(null), "groups", false,
            SignInRules.LegacyReturnPath); // fallback of an old installation: its application carries the old address
    }

    private static string AddressOf(SignInProviderRow row) => SignInRules.Authority(row.Kind, row.Tenant, row.Issuer) ?? "";

    private OidcProvider? ToProvider(SignInProviderRow row)
    {
        var secret = Decrypt(row.Secret);
        if (secret is null || SignInRules.Authority(row.Kind, row.Tenant, row.Issuer) is not { } authority)
            return null;
        return new OidcProvider(row.Id, row.Kind, row.ButtonName, row.Tenant, authority, row.ClientId, secret, SignInRules.Scopes(row.Scopes),
            SignInRules.GroupsClaim(row.Kind, row.GroupsClaim), row.GraphGranted, SignInRules.StoredReturnPath(row.ReturnPath));
    }

    private static DirectoryConfig? ToConfig(DirectoryRow row, string? password)
    {
        var servers = new[] { row.Server, row.BackupServer }.Select(SignInRules.ParseServer).OfType<DirectoryServer>().ToList();
        return servers.Count == 0 || password is null
            ? null
            : new DirectoryConfig(servers, row.BindUser, password, row.BaseDn, row.LoginWith, row.UserFilter, row.TrustedCertificates);
    }

    private void Apply(SignInProviderRow row, SignInProviderRequest request)
    {
        row.Kind = request.Kind;
        row.ButtonName = request.ButtonName.Trim();
        row.Tenant = request.Kind == SignInProviderKind.Entra ? request.Tenant?.Trim() : null;
        row.Issuer = request.Kind is SignInProviderKind.Entra or SignInProviderKind.Google ? null : request.Issuer?.Trim().TrimEnd('/');
        row.ClientId = request.ClientId.Trim();
        if (!string.IsNullOrWhiteSpace(request.Secret))
        {
            row.Secret = encryption.Encrypt(request.Secret.Trim());
            row.LastTestOk = null;
        }

        row.SecretExpiresOn = request.Kind == SignInProviderKind.Entra ? request.SecretExpiresOn : null;
        row.Scopes = (request.Scopes ?? "").Trim();
        row.GroupsClaim = (request.GroupsClaim ?? "").Trim();
        row.Enabled = request.Enabled;
        if (request.EnglishReturnPath is { } english)
            row.ReturnPath = english ? SignInRules.ReturnPath : SignInRules.LegacyReturnPath;
    }

    private void ApplyDirectory(DirectoryRow row, DirectorySettingsRequest request)
    {
        row.Enabled = request.Enabled;
        row.Server = request.Server.Trim();
        row.BackupServer = TextRules.NullIfBlank(request.BackupServer);
        row.BindUser = request.BindUser.Trim();
        if (!string.IsNullOrEmpty(request.Password))
            row.Password = encryption.Encrypt(request.Password);
        row.BaseDn = request.BaseDn.Trim();
        row.LoginWith = request.LoginWith;
        row.UserFilter = TextRules.NullIfBlank(request.UserFilter);
        if (CaCertificatePem.Normalize(request.TrustCertificatePem) is { } trusted)
            row.TrustedCertificates = CaCertificatePem.Normalize(string.Join('\n', row.TrustedCertificates ?? "", trusted)) ?? trusted;
    }

    private string? Decrypt(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return null;
        try
        {
            return encryption.Decrypt(stored);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            // Master key changed: the secret must be entered again, nothing of its value is logged.
            logger.LogWarning("Secret d'une méthode de connexion illisible (clé maître changée ?)");
            return null;
        }
    }

    private string? RedirectUri() =>
        publicAddress.Url is { Length: > 0 } url ? url.TrimEnd('/') + SignInRules.ReturnPath : null;

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private SignInProviderDto ToDto(SignInProviderRow row, int people) => new()
    {
        Id = row.Id,
        Kind = row.Kind,
        ButtonName = row.ButtonName,
        Tenant = row.Tenant,
        Issuer = row.Issuer,
        ClientId = row.ClientId,
        HasSecret = row.Secret is not null,
        SecretExpiresOn = row.SecretExpiresOn,
        SecretExpiry = SignInRules.SecretExpiry(row.SecretExpiresOn, Today, (int)settings.GetInteger(ConnexionSettings.SecretExpiryWarningDays)),
        SecretDaysLeft = row.SecretExpiresOn is { } expires ? SignInRules.SecretDaysLeft(expires, Today) : null,
        Scopes = row.Scopes,
        GroupsClaim = row.GroupsClaim,
        Enabled = row.Enabled,
        LastTestOk = row.LastTestOk,
        LastTestAt = row.LastTestAt,
        GraphGranted = row.GraphGranted,
        PeopleCount = people,
        ReturnPath = SignInRules.StoredReturnPath(row.ReturnPath)
    };

    private static DirectorySettingsDto ToDto(DirectoryRow? row, int people) => row is null
        ? new DirectorySettingsDto()
        : new DirectorySettingsDto
        {
            Configured = true,
            Enabled = row.Enabled,
            Server = row.Server,
            BackupServer = row.BackupServer,
            BindUser = row.BindUser,
            HasPassword = row.Password is not null,
            BaseDn = row.BaseDn,
            LoginWith = row.LoginWith,
            UserFilter = row.UserFilter,
            TrustedAuthorities = CaCertificatePem.Describe(row.TrustedCertificates),
            DomainLabel = SignInRules.DomainOf(row.BaseDn),
            LastTestOk = row.LastTestOk,
            LastTestAt = row.LastTestAt,
            PeopleCount = row.PeopleCount ?? (people > 0 ? people : null),
            GroupCount = row.GroupCount
        };

    private Task AuditAsync(AppUser user, string id, string? name, string details) =>
        audit.LogAsync(user, AuditActions.SignInMethod, AuditEntityTypes.Setting, id, new AuditContext { EntityName = name, Details = details });

    internal static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
