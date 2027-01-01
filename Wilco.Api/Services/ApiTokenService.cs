using System.Globalization;
using System.Security.Claims;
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
using Wilco.Api.Middleware;
using Wilco.Api.Services.Connexion;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.Services;

/// <summary>Outcome of checking an API token: the person it represents, or the reason for the refusal (for the log).</summary>
internal sealed record ApiTokenAuthentication(ClaimsPrincipal? Principal, string? Failure);

/// <summary>
///     Personal API tokens: the person creates their own (shown only once, kept as a hash), lists and revokes them; a
///     token acts with its owner's rights. Creation, revocation and refused use are audited.
/// </summary>
public interface IApiTokenService
{
    /// <summary>My tokens; <paramref name="functions" />: my current functions (allowed boxes, lost rights).</summary>
    /// <remarks><paramref name="person" />: my current rights: the object groups proposed to the key, and those of my keys that I no longer have.</remarks>
    Task<ApiTokenListDto> ListAsync(AppUser user, IReadOnlySet<string> functions, CancellationToken ct, IReadOnlyCollection<AccessGrant>? person = null);

    /// <summary>Creates a token for <paramref name="owner" /> (identity and roles of the request); the secret is only returned here.</summary>
    /// <remarks>Token rights: never more than <paramref name="functions" /> (the person's functions), otherwise 400.</remarks>
    Task<ApiTokenCreatedDto> CreateAsync(AccessInputs owner, string? ownerName, ApiTokenCreateRequest request, IReadOnlySet<string> functions, AppUser user,
        CancellationToken ct);

    /// <summary>Changes the rights of one of my tokens (widening included), within the limit of <paramref name="functions" />; audited.</summary>
    /// <remarks><paramref name="allowedIps" />: allowed addresses; null: unchanged, empty: all. 400 if unreadable.</remarks>
    Task<ApiTokenDto> UpdateScopeAsync(long id, string scope, string? allowedIps, IReadOnlySet<string> functions, AppUser user, CancellationToken ct,
        IReadOnlyList<string>? perimeter = null);

    /// <summary>Changes the rights of a person's token (administration), within the limit of that person's current rights; audited.</summary>
    Task<ApiTokenDto> UpdateAnyScopeAsync(long id, string scope, AppUser user, CancellationToken ct, IReadOnlyList<string>? perimeter = null);

    /// <summary>Revokes one of my tokens (404 for another's).</summary>
    Task RevokeAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>Revokes all the active tokens of a person (password change); one audit each. Returns their number.</summary>
    Task<int> RevokeAllAsync(string ownerId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Renews one of my tokens (expired or not): a new token with the same name and duration, whose secret is only returned
    ///     here; the old one is revoked (404 for another's).
    /// </summary>
    Task<ApiTokenCreatedDto> RenewAsync(long id, AccessInputs owner, string? ownerName, AppUser user, CancellationToken ct);

    /// <summary>Active tokens of all people (rights administration), never their secret.</summary>
    Task<IReadOnlyList<ApiTokenAdminDto>> ListAllAsync(CancellationToken ct);

    /// <summary>Revokes a person's token (rights administration), audited with its owner.</summary>
    Task RevokeAnyAsync(long id, AppUser user, CancellationToken ct);
}

internal sealed class ApiTokenService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IAuditService audit,
    INotificationEvents events,
    TimeProvider time,
    RefusalAuditThrottle throttle,
    IServiceProvider services,
    ILogger<ApiTokenService> logger) : IApiTokenService
{
    /// <summary>Claim that carries the rights of a restricted token (absent for a token from before).</summary>
    internal const string ScopeClaim = Entities.Constants.Product.Id + ":token-scope";

    /// <summary>Claim that carries the object groups of a narrowed key (absent: everywhere the person has rights).</summary>
    internal const string PerimeterClaim = Entities.Constants.Product.Id + ":token-perimeter";

    /// <summary>Claim that carries the token number in the identity of a call authenticated by token.</summary>
    internal const string TokenIdClaim = Entities.Constants.Product.Id + ":token";

    // Precision of "last use" (displayed to the minute): at most one write per minute and per token.
    private static readonly TimeSpan _TouchInterval = TimeSpan.FromMinutes(1);

    // Name check and addition done one at a time, two simultaneous sends never make two keys.
    private static readonly SemaphoreSlim _CreateGate = new(1, 1);

    // Calls of the last 24 h per token: count kept in memory, written to the database with the last use (at most once a minute).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> _Calls = new();

    public async Task<ApiTokenListDto> ListAsync(AppUser user, IReadOnlySet<string> functions, CancellationToken ct, IReadOnlyCollection<AccessGrant>? person = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var rows = await db.ApiTokens.AsNoTracking().Where(t => t.OwnerId == user.Id && t.RevokedAt == null).OrderByDescending(t => t.CreatedAt)
            .ToListAsync(ct);
        var maxDays = MaxDays(user.Id);
        var groups = person is null ? [] : await ObjectGroupStore.LoadAsync(contexts, ct);
        return new ApiTokenListDto
        {
            Enabled = settings.GetBoolean(ApiTokenSettings.Enabled),
            McpEnabled = settings.GetBoolean(ApiTokenSettings.McpEnabled),
            DefaultDays = (int)Math.Min(settings.GetInteger(ApiTokenSettings.DefaultDays), maxDays),
            MaxDays = (int)maxDays,
            RightsFrozen = ApiTokenRules.FrozenRights(user.Id),
            BreakGlass = ApiTokenRules.NoTokens(user.Id) || await BreakGlassService.IsBreakGlassAsync(db, user.Id, ct),
            Tokens = [.. rows.Select(r => Described(ToDto(r, now, functions), groups, person ?? []))],
            Groups = person is null ? [] : ApiTokenPerimeterRules.Choices(person, groups),
            Available = ApiTokenScopeMap.Offered(person?.ToList() ?? [], user.Roles),
            PasskeyProductions = settings.GetBoolean(ZoneSettings.ProductionPasskey)
                ? [.. (await ProductionsAsync(ct)).Select(d => new ApiTokenProductionDto { Id = d.Id, Name = d.Name, Kind = d.Kind })]
                : []
        };
    }

    /// <summary>Production datacenters and PBS servers (armed by passkey when the setting is active).</summary>
    private async Task<IReadOnlyList<DatacenterRecord>> ProductionsAsync(CancellationToken ct) =>
    [
        .. (await services.GetRequiredService<IDatacenterRepository>().GetAllAsync(ct))
            .Concat(await services.GetRequiredService<IPbsServerRepository>().GetAllAsync(ct))
            .Where(d => d.Protection == DatacenterProtection.Production)
    ];

    /// <summary>
    ///     Production under "Production arming by passkey": a token that writes has its scope signed by the person's passkey,
    ///     one proof per chosen production datacenter; each one is verified by the connector, audited, and must carry exactly the
    ///     action families of its rights, over the whole datacenter, at most up to its expiry <paramref name="expires" />. Empty outside this
    ///     mode, for a read-only token or without production; refusal (nothing is created) otherwise.
    /// </summary>
    private async Task<IReadOnlyList<(string Datacenter, PreuvePortee Preuve)>> SignedScopesAsync(ApiTokenCreateRequest request, string? scope,
        string ownerId, DateTimeOffset expires, AppUser user, CancellationToken ct)
    {
        if (!settings.GetBoolean(ZoneSettings.ProductionPasskey) || !ApiTokenGestures.Writes(scope))
            return [];
        var productions = (await ProductionsAsync(ct)).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        if (productions.Count == 0)
            return [];
        if (request.Passkeys.Count == 0)
            throw ApiException.Validation(Messages.Error_Passkey_TokenUnsigned);

        var passkeys = services.GetRequiredService<IPasskeyService>();
        var familles = ApiTokenGestures.Families(scope);
        var signees = new List<(string, PreuvePortee)>();
        foreach (var proof in request.Passkeys.DistinctBy(p => p.DatacenterId, StringComparer.Ordinal))
        {
            if (!productions.Contains(proof.DatacenterId))
                throw ApiException.Validation(Messages.Error_Passkey_TokenScope);
            var preuve = await passkeys.SignJobAsync(user, proof.DatacenterId, proof.Proof, ct);
            var portee = preuve.Portee;
            if (portee.Job?.StartsWith(PasskeyTokenScopes.Kind + ":", StringComparison.Ordinal) != true || portee.Oid != ownerId
                || portee.Cibles.Count > 0 || portee.Fin > expires || !portee.Gestes.Order(StringComparer.Ordinal).SequenceEqual(familles, StringComparer.Ordinal))
                throw ApiException.Validation(Messages.Error_Passkey_TokenScope);
            signees.Add((proof.DatacenterId, preuve));
        }

        return signees;
    }

    public Task<ApiTokenCreatedDto> CreateAsync(AccessInputs owner, string? ownerName, ApiTokenCreateRequest request, IReadOnlySet<string> functions,
        AppUser user, CancellationToken ct) =>
        CreateCoreAsync(owner, ownerName, request, CheckedScope(request.Scope ?? ApiTokenScopes.ReadAll, functions, owner.TokenRoles, CallerGrants), user, ct, request.Perimeter);

    /// <summary>Requested rights, normalised: 400 if they are unknown or if they exceed the person's functions.</summary>
    private static string CheckedScope(string scope, IReadOnlySet<string> functions, IReadOnlyCollection<string> roles, IReadOnlyList<AccessGrant> person)
    {
        var normalized = ApiTokenScopes.Normalize(ApiTokenScopes.Parse(scope)) ?? throw ApiException.Validation(Messages.Error_ApiToken_ScopeInvalid);
        var grants = ApiTokenScopes.Parse(normalized);
        if (ApiTokenScopes.Beyond(grants, functions, ApiTokenScopeMap.Table).Count > 0 || grants?.Any(g => !ApiTokenScopeMap.RolesAllow(g, roles, person)) == true)
            throw ApiException.Validation(Messages.Error_ApiToken_ScopeBeyond);
        return normalized;
    }

    /// <summary>Rights of the caller, owner of the key (creation, their own key); none outside a computed request.</summary>
    private IReadOnlyList<AccessGrant> CallerGrants => services.GetService<IAccessContext>()?.Current?.Grants ?? [];

    /// <summary>Owner's roles carried by the key (column of the row).</summary>
    private static string[] RowRoles(ApiTokenRow row) => row.Roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    ///     Creation; <paramref name="scope" /> null: renewed token from before, it keeps "All my rights". <paramref name="renews" />: token replaced,
    ///     revoked in the same transaction as the new one is added; already revoked meanwhile, no new one is created.
    /// </summary>
    private async Task<ApiTokenCreatedDto> CreateCoreAsync(AccessInputs owner, string? ownerName, ApiTokenCreateRequest request, string? scope, AppUser user,
        CancellationToken ct, IReadOnlyList<string>? perimeter = null, bool perimeterChecked = false, long? renews = null)
    {
        if (!settings.GetBoolean(ApiTokenSettings.Enabled))
            throw ApiException.Forbidden(Messages.Error_ApiToken_Disabled);
        // Break-glass account, or one from the server configuration: no token (it would remain a way in that no longer goes through the
        // monitored sign-in, or roles never read again). Refusal audited.
        await using (var check = await contexts.CreateDbContextAsync(ct))
        {
            if (ApiTokenRules.NoTokens(owner.PrincipalId) || await BreakGlassService.IsBreakGlassAsync(check, owner.PrincipalId, ct))
            {
                await audit.LogAsync(user, AuditActions.ApiTokenCreate, AuditEntityTypes.User, user.Id, new AuditContext
                {
                    EntityName = request.Name?.Trim(), Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_BreakGlass))
                });
                throw ApiException.Forbidden(Messages.Error_ApiToken_BreakGlass);
            }
        }

        var maxDays = MaxDays(owner.PrincipalId);
        var days = ApiTokenRules.Days(request.Days, Math.Min(settings.GetInteger(ApiTokenSettings.DefaultDays), maxDays));
        if (ApiTokenValidator.Create(request, days, maxDays) is { } error)
            throw ApiException.Validation(error);

        // Object groups: only those where the person has rights; carried over as is on renewal.
        var (groups, groupNames) = perimeterChecked
            ? (AccessRules.PerimeterText(perimeter), await PerimeterNamesAsync(AccessRules.PerimeterOf(string.Join(',', perimeter ?? [])), ct))
            : await CheckedPerimeterAsync(owner, perimeter, false, null, ct);
        var now = time.GetUtcNow();
        var signees = await SignedScopesAsync(request, scope, owner.PrincipalId, now.AddDays(days), user, ct);
        var token = ApiTokenRules.Generate();
        var row = new ApiTokenRow
        {
            OwnerId = owner.PrincipalId,
            OwnerLogin = owner.DisplayName,
            OwnerName = TextRules.NullIfBlank(ownerName),
            Name = request.Name.Trim(),
            Hash = ApiTokenRules.Hash(token),
            Hint = ApiTokenRules.Hint(token),
            Roles = string.Join(',', ApiTokenRules.Scope(owner.PrincipalId, owner.TokenRoles)),
            // A name that holds the separator would be read back as several groups: left out.
            Groups = string.Join(',', owner.Groups.Where(g => !g.Contains(',', StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)),
            Scope = scope,
            Perimeter = groups,
            AllowedIps = ApiTokenIps.Normalize(request.AllowedIps, out _),
            CreatedAt = now,
            ExpiresAt = now.AddDays(days)
        };
        await _CreateGate.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            // Creation: unique name among the person's active keys, a second send is refused, never one key too many (renewal
            // keeps the name of the old one and goes through a confirmation).
            List<ApiTokenRow> names = renews is not null ? [] : await db.ApiTokens.AsNoTracking().Where(t => t.OwnerId == owner.PrincipalId && t.RevokedAt == null).ToListAsync(ct);
            if (names.Any(t => string.Equals(t.Name, row.Name, StringComparison.OrdinalIgnoreCase)
                               && ApiTokenRules.Status(ExpiresAt(t), t.RevokedAt, now) == ApiTokenStatus.Active))
                throw ApiException.Conflict(Messages.Error_ApiToken_NameTaken);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (renews is { } old && !await TryRevokeAsync(db, old, ct))
                throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
            db.ApiTokens.Add(row);
            await db.SaveChangesAsync(ct);
            // Known together with the revocation: a job of the old token goes on under the new one, without a moment where it looks revoked.
            if (renews is { } renewed)
                await db.ApiTokens.Where(t => t.Id == renewed).ExecuteUpdateAsync(set => set.SetProperty(t => t.RenewedAs, row.Id), ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            _CreateGate.Release();
        }

        // Proofs kept with the token: the connector checks them again at each write (PasskeyTokenScopes).
        foreach (var (datacenter, preuve) in signees)
            await services.GetRequiredService<IPasskeyService>().KeepJobAsync(PasskeyTokenScopes.Owner(row.Id, datacenter), preuve, ct);

        await audit.LogAsync(user, AuditActions.ApiTokenCreate, AuditEntityTypes.User, user.Id, new AuditContext
        {
            EntityName = row.Name,
            Detail = groups is null
                ? AuditDetail.Of(nameof(Messages.AuditText_Token_CreatedScope), row.Name, row.Hint, days,
                    row.ExpiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), row.Scope ?? "tous")
                : AuditDetail.Of(nameof(Messages.AuditText_Token_CreatedPerimeter), row.Name, row.Hint, days,
                    row.ExpiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), row.Scope ?? "tous", groupNames)
        });
        Raise(() => Messages.Notif_Engine_ApiTokenCreated, row);
        return new ApiTokenCreatedDto { Token = token, Info = await DescribedAsync(ToDto(row, now), row, ct) };
    }

    public async Task<ApiTokenDto> UpdateScopeAsync(long id, string scope, string? allowedIps, IReadOnlySet<string> functions, AppUser user,
        CancellationToken ct, IReadOnlyList<string>? perimeter = null)
    {
        if (allowedIps is not null && ApiTokenValidator.AllowedIps(allowedIps) is { } error)
            throw ApiException.Validation(error);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == id && t.OwnerId == user.Id && t.RevokedAt == null, ct)
                  ?? throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
        var checkedScope = CheckedScope(scope, functions, RowRoles(row), CallerGrants);
        // Everything is checked before the first write: a refused group also leaves the addresses as they are.
        var checkedPerimeter = perimeter is null ? ((string? Text, string Names)?)null
            : await CheckedPerimeterAsync(OwnerInputs(row), perimeter, false, AccessRules.PerimeterOf(row.Perimeter), ct);
        if (allowedIps is not null && ApiTokenIps.Normalize(allowedIps, out _) is var ips && ips != row.AllowedIps)
        {
            var before = row.AllowedIps ?? "toutes";
            row.AllowedIps = ips;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(user, AuditActions.ApiTokenScope, AuditEntityTypes.User, row.OwnerId, new AuditContext
            {
                EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_Ips), row.Name, row.Hint, row.OwnerLogin, before, ips ?? "toutes")
            });
        }

        if (checkedPerimeter is { } checkedGroups)
            await SavePerimeterAsync(db, row, checkedGroups, user, ct);
        return await DescribedAsync(row.Scope == checkedScope ? ToDto(row, time.GetUtcNow(), functions) : await SaveScopeAsync(db, row, checkedScope, functions, user, ct), row, ct);
    }

    public async Task<ApiTokenDto> UpdateAnyScopeAsync(long id, string scope, AppUser user, CancellationToken ct, IReadOnlyList<string>? perimeter = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == id && t.RevokedAt == null, ct)
                  ?? throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
        var functions = await OwnerFunctionsAsync(row, ct);
        // Another person's key: changed only by someone who has its rights themselves (one can only change what one could have given).
        if (services.GetService<IAccessContext>()?.Current is { } caller && GrantCeilingRules.MissingFunctions(caller.Grants, functions) is { Count: > 0 } missing)
            throw ApiException.Forbidden(GrantCeilingRules.ChangeRefusal(missing)!);
        var checkedScope = CheckedScope(scope, functions, RowRoles(row), await PersonGrantsAsync(row, ct));
        // An administrator narrows another's key, never widens it.
        if (perimeter is not null)
            await SavePerimeterAsync(db, row, perimeter, true, user, ct);
        return await DescribedAsync(row.Scope == checkedScope ? ToDto(row, time.GetUtcNow(), functions) : await SaveScopeAsync(db, row, checkedScope, functions, user, ct), row, ct);
    }

    /// <summary>Current rights of a key's person, without the key's limit.</summary>
    private async Task<IReadOnlyList<AccessGrant>> PersonGrantsAsync(ApiTokenRow row, CancellationToken ct) =>
        (await services.GetRequiredService<IAccessResolver>().ResolveAsync(OwnerInputs(row) with { Key = null }, ct)).Grants;

    /// <summary>Token with its named object groups ("lost" if the person no longer has them); nothing to read for an "everywhere" key.</summary>
    private static ApiTokenDto Described(ApiTokenDto dto, IReadOnlyDictionary<string, ObjectGroupDto> groups, IReadOnlyCollection<AccessGrant> person) =>
        dto.Perimeter is null ? dto : dto with { PerimeterGroups = ApiTokenPerimeterRules.Describe(dto.Perimeter, groups, person) };

    private async Task<ApiTokenDto> DescribedAsync(ApiTokenDto dto, ApiTokenRow row, CancellationToken ct) =>
        dto.Perimeter is null ? dto : Described(dto, await ObjectGroupStore.LoadAsync(contexts, ct), await PersonGrantsAsync(row, ct));

    /// <summary>Inputs of the computation of the rights of a key's owner, without the key's limit.</summary>
    private static AccessInputs OwnerInputs(ApiTokenRow row) => new(row.OwnerId, row.OwnerLogin, Split(row.Roles), Split(row.Groups));

    /// <summary>
    ///     Object groups requested for a key, normalised, and their names for the audit: null ("everywhere") if none; 400 if one is unknown
    ///     or covers nothing the person can do; <paramref name="narrowOnly" /> (an administrator): 400 if they widen the key,
    ///     which had <paramref name="before" />.
    /// </summary>
    private async Task<(string? Text, string Names)> CheckedPerimeterAsync(AccessInputs owner, IReadOnlyList<string>? requested, bool narrowOnly,
        IReadOnlyList<string>? before, CancellationToken ct)
    {
        var ids = AccessRules.PerimeterOf(string.Join(',', requested ?? []));
        if (ids is null && !narrowOnly)
            return (null, PerimeterEverywhere);
        var groups = await ObjectGroupStore.LoadAsync(contexts, ct);
        var person = (await services.GetRequiredService<IAccessResolver>().ResolveAsync(owner with { Key = null }, ct)).Grants;
        // Group named by what was requested: never the name of a group the person does not see.
        if (ids?.FirstOrDefault(id => !AccessRules.PerimeterAllowed(person, id, groups)) is { } beyond)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_ApiToken_PerimeterBeyond, beyond));
        if (narrowOnly && !AccessRules.NarrowsOnly(person, before, ids, groups))
            throw ApiException.Validation(Messages.Error_ApiToken_PerimeterWider);
        return (AccessRules.PerimeterText(ids), Names(ids, groups));
    }

    private const string PerimeterEverywhere = "partout";

    private static string Names(IReadOnlyList<string>? ids, IReadOnlyDictionary<string, ObjectGroupDto> groups) =>
        ids is null ? PerimeterEverywhere : string.Join(", ", ids.Select(id => groups.TryGetValue(id, out var g) ? g.Name : id));

    private async Task<string> PerimeterNamesAsync(IReadOnlyList<string>? ids, CancellationToken ct) =>
        ids is null ? PerimeterEverywhere : Names(ids, await ObjectGroupStore.LoadAsync(contexts, ct));

    /// <summary>Object groups of a key changed (no. 60, before and after in detail); nothing written if they do not change.</summary>
    private async Task SavePerimeterAsync(WilcoDbContext db, ApiTokenRow row, IReadOnlyList<string> perimeter, bool narrowOnly, AppUser user, CancellationToken ct) =>
        await SavePerimeterAsync(db, row, await CheckedPerimeterAsync(OwnerInputs(row), perimeter, narrowOnly, AccessRules.PerimeterOf(row.Perimeter), ct), user, ct);

    /// <summary>Object groups already checked (<see cref="CheckedPerimeterAsync" />): written and traced if they change.</summary>
    private async Task SavePerimeterAsync(WilcoDbContext db, ApiTokenRow row, (string? Text, string Names) checkedGroups, AppUser user, CancellationToken ct)
    {
        var before = AccessRules.PerimeterOf(row.Perimeter);
        var (text, names) = checkedGroups;
        if (string.Equals(text, AccessRules.PerimeterText(before), StringComparison.Ordinal))
            return;
        var beforeNames = await PerimeterNamesAsync(before, ct);
        row.Perimeter = text;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.ApiTokenScope, AuditEntityTypes.User, row.OwnerId, new AuditContext
        {
            EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_Perimeter), row.Name, row.Hint, row.OwnerLogin, beforeNames, names)
        });
        await RecheckMandatesAsync(row.Id);
    }

    private async Task<ApiTokenDto> SaveScopeAsync(WilcoDbContext db, ApiTokenRow row, string scope, IReadOnlySet<string> functions, AppUser user,
        CancellationToken ct)
    {
        var before = row.Scope ?? "tous";
        row.Scope = scope;
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.ApiTokenScope, AuditEntityTypes.User, row.OwnerId, new AuditContext
        {
            EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_Scope), row.Name, row.Hint, row.OwnerLogin, before, scope)
        });
        await RecheckMandatesAsync(row.Id);
        return ToDto(row, time.GetUtcNow(), functions);
    }

    /// <summary>Current functions of the owner, computed as when the token is used (roles and groups it carries).</summary>
    private async Task<IReadOnlySet<string>> OwnerFunctionsAsync(ApiTokenRow row, CancellationToken ct)
    {
        var access = await services.GetRequiredService<IAccessResolver>().ResolveAsync(OwnerInputs(row), ct);
        return access.Grants.Select(g => g.Capability).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Revokes this token if it still is active, in one statement: false if a revocation or a renewal came first.</summary>
    private async Task<bool> TryRevokeAsync(WilcoDbContext db, long id, CancellationToken ct) =>
        await db.ApiTokens.Where(t => t.Id == id && t.RevokedAt == null).ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, time.GetUtcNow()), ct) > 0;

    public async Task RevokeAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.OwnerId == user.Id && t.RevokedAt == null, ct);
        if (row is null || !await TryRevokeAsync(db, id, ct))
            throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
        await audit.LogAsync(user, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, user.Id,
            new AuditContext { EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_Revoked), row.Name, row.Hint) });
        Raise(() => Messages.Notif_Engine_ApiTokenRevoked, row);
        await ForgetSignedScopesAsync(row.Id, ct);
        await RecheckMandatesAsync(row.Id);
    }

    /// <summary>
    ///     Key revoked, rights or object groups changed: its mandates that no longer hold drop right away, reported; a failure
    ///     does not cancel the action (the mandate is also checked again at each use).
    /// </summary>
    private async Task RecheckMandatesAsync(long id)
    {
        try
        {
            if (services.GetService<IApiTokenMandates>() is { } mandates)
                await mandates.RecheckAsync(id, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Mandats de la clé n° {Token} : revérification impossible", id);
        }
    }

    /// <summary>Token revoked: its signed scopes are forgotten (it no longer authenticates anyway).</summary>
    private Task ForgetSignedScopesAsync(long id, CancellationToken ct) =>
        services.GetService<IPasskeyJobScopeStore>()?.DeletePrefixAsync(PasskeyTokenScopes.Prefix(id), ct) ?? Task.CompletedTask;

    public async Task<int> RevokeAllAsync(string ownerId, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = new List<ApiTokenRow>();
        // Read again until none is left: a token renewed meanwhile has given another one, revoked too.
        while (await db.ApiTokens.AsNoTracking().Where(t => t.OwnerId == ownerId && t.RevokedAt == null).ToListAsync(ct) is { Count: > 0 } active)
        {
            foreach (var row in active)
            {
                if (await TryRevokeAsync(db, row.Id, ct))
                    rows.Add(row);
            }
        }

        foreach (var row in rows)
        {
            await audit.LogAsync(user, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, ownerId,
                new AuditContext { EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_RevokedPassword), row.Name, row.Hint) });
            Raise(() => Messages.Notif_Engine_ApiTokenRevoked, row);
            await ForgetSignedScopesAsync(row.Id, ct);
            await RecheckMandatesAsync(row.Id);
        }

        return rows.Count;
    }

    public async Task<ApiTokenCreatedDto> RenewAsync(long id, AccessInputs owner, string? ownerName, AppUser user, CancellationToken ct)
    {
        ApiTokenRow old;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            old = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.OwnerId == user.Id && t.RevokedAt == null, ct)
                  ?? throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
        }

        // Same checks as a creation: a refusal leaves the old one as is.
        // Same rights as the old one (a token from before stays "All my rights"); the intersection on use removes those the person has lost.
        var created = await CreateCoreAsync(owner, ownerName,
            new ApiTokenCreateRequest
            {
                Name = old.Name, Days = ApiTokenRules.RenewDays(old.CreatedAt, old.ExpiresAt, MaxDays(owner.PrincipalId)), AllowedIps = old.AllowedIps
            }, old.Scope, user, ct, AccessRules.PerimeterOf(old.Perimeter), perimeterChecked: true, renews: old.Id);
        await audit.LogAsync(user, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, user.Id,
            new AuditContext { EntityName = old.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_Renewed), old.Name, old.Hint, created.Info.Hint) });
        if (await MoveSchedulesAsync(user.Id, old.Id, created.Info.Id) is > 0 and var moved)
            await audit.LogAsync(user, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, user.Id,
                new AuditContext { EntityName = old.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_SchedulesMoved), moved) });
        await ForgetSignedScopesAsync(old.Id, ct);
        await RecheckMandatesAsync(old.Id);
        return created;
    }

    /// <summary>
    ///     Renewal ("schedules carried over on renewal"): the action sequences, maintenances and snapshot deletions
    ///     scheduled by the old key move to the new one, in one transaction; returns their number. After the point of no return: never cancelled.
    /// </summary>
    private async Task<int> MoveSchedulesAsync(string ownerId, long oldKey, long newKey)
    {
        var marker = $"\"keyId\":{oldKey.ToString(CultureInfo.InvariantCulture)}";
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        var moved = 0;
        foreach (var row in await db.ActionSchedules.Where(r => r.UserId == ownerId && r.AccessJson.Contains(marker)).ToListAsync(CancellationToken.None))
            row.AccessJson = Moved(row.AccessJson, oldKey, newKey, ref moved);
        foreach (var row in await db.ScheduledMaintenances.Where(r => r.UserId == ownerId && r.AccessJson.Contains(marker)).ToListAsync(CancellationToken.None))
            row.AccessJson = Moved(row.AccessJson, oldKey, newKey, ref moved);
        foreach (var row in await db.SnapshotExpiries.Where(r => r.UserId == ownerId && r.AccessJson.Contains(marker)).ToListAsync(CancellationToken.None))
            row.AccessJson = Moved(row.AccessJson, oldKey, newKey, ref moved);
        await db.SaveChangesAsync(CancellationToken.None);
        return moved;
    }

    private static string Moved(string json, long oldKey, long newKey, ref int moved)
    {
        if (System.Text.Json.JsonSerializer.Deserialize<AccessInputs>(json, _AccessJson) is not { } inputs || inputs.KeyId != oldKey)
            return json;
        moved++;
        return System.Text.Json.JsonSerializer.Serialize(inputs with { KeyId = newKey }, _AccessJson);
    }

    private static readonly System.Text.Json.JsonSerializerOptions _AccessJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<ApiTokenAdminDto>> ListAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        var rows = await db.ApiTokens.AsNoTracking().Where(t => t.RevokedAt == null).OrderBy(t => t.OwnerLogin).ThenByDescending(t => t.CreatedAt)
            .ToListAsync(ct);
        var list = new List<ApiTokenAdminDto>();
        var groups = await ObjectGroupStore.LoadAsync(contexts, ct);
        var owners = new Dictionary<string, IReadOnlyList<AccessGrant>>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => ApiTokenRules.Status(ExpiresAt(r), r.RevokedAt, now) == ApiTokenStatus.Active))
        {
            var functions = await OwnerFunctionsAsync(row, ct);
            if (!owners.TryGetValue(row.OwnerId, out var person))
                owners[row.OwnerId] = person = await PersonGrantsAsync(row, ct);
            var before = AccessRules.PerimeterOf(row.Perimeter);
            list.Add(new ApiTokenAdminDto
            {
                OwnerId = row.OwnerId, OwnerLogin = row.OwnerLogin, OwnerName = row.OwnerName, RightsFrozen = ApiTokenRules.FrozenRights(row.OwnerId),
                Token = Described(ToDto(row, now, functions), groups, person), Available = ApiTokenScopeMap.Offered(person, RowRoles(row)),
                // An administrator narrows: the proposed groups cannot widen the key.
                Groups = ApiTokenPerimeterRules.Choices(person, groups, before)
            });
        }

        return list;
    }

    public async Task RevokeAnyAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.RevokedAt == null, ct);
        if (row is null || !await TryRevokeAsync(db, id, ct))
            throw ApiException.NotFound(Messages.Error_ApiToken_NotFound);
        await audit.LogAsync(user, AuditActions.ApiTokenRevoke, AuditEntityTypes.User, row.OwnerId,
            new AuditContext { EntityName = row.OwnerLogin, Detail = AuditDetail.Of(nameof(Messages.AuditText_Token_RevokedByAdmin), row.Name, row.Hint, row.OwnerLogin) });
        Raise(() => Messages.Notif_Engine_ApiTokenRevoked, row);
        await ForgetSignedScopesAsync(row.Id, ct);
        await RecheckMandatesAsync(row.Id);
    }

    /// <summary>"API token created or revoked" (Settings › Notifications), if its rule sends it. The subject ("object" of the webhook) is the token name, not its row number.</summary>
    private void Raise(Func<string> format, ApiTokenRow row) =>
        events.Post(new NotificationOccurrence(NotificationCatalog.ApiToken, "", row.Name, null,
            LocalText.Format(format, row.Name, row.OwnerLogin), "/audit"));

    /// <summary>Maximum lifetime of a token of this account (shorter for an Entra ID account, frozen rights).</summary>
    private long MaxDays(string principalId) =>
        ApiTokenRules.MaxDays(principalId, settings.GetInteger(ApiTokenSettings.MaxDays), settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights));

    /// <summary>
    ///     Checks a presented token ("Authorization: Bearer wlc_…"): active, not revoked, tokens allowed, not from a break-glass account. Refusal audited, with the owner
    ///     when the token is known; the use is noted (to the minute).
    /// </summary>
    internal async Task<ApiTokenAuthentication> AuthenticateAsync(string token, string scheme, HttpContext? context, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var hash = ApiTokenRules.Hash(token);
        var row = ApiTokenRules.IsWellFormed(token) ? await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Hash == hash, ct) : null;
        var now = time.GetUtcNow();
        string? failure = null;
        if (!settings.GetBoolean(ApiTokenSettings.Enabled))
            failure = "clés API/MCP désactivées";
        else if (row is null || !ApiTokenRules.Matches(token, row.Hash))
            failure = "clé API/MCP inconnue";
        else if (ApiTokenRules.Status(ExpiresAt(row), row.RevokedAt, now) is var status and not ApiTokenStatus.Active)
            failure = status == ApiTokenStatus.Expired ? $"clé API/MCP « {row.Name} » expirée" : $"clé API/MCP « {row.Name} » révoquée";
        else if (await BreakGlassService.IsBreakGlassAsync(db, row.OwnerId, ct))
            failure = $"clé API/MCP « {row.Name} » d'un compte de secours";
        // Real address of the call: the one the forwarded headers middleware resolved, only behind a trusted proxy.
        else if (!ApiTokenIps.Allows(row.AllowedIps, context?.Connection.RemoteIpAddress))
            failure = $"clé API/MCP « {row.Name} » refusée depuis l'adresse {context?.Connection.RemoteIpAddress?.ToString() ?? "inconnue"}";

        if (failure is not null)
        {
            await AuditRefusalAsync(context, row, failure);
            return new ApiTokenAuthentication(null, failure);
        }

        var calls = _Calls.AddOrUpdate(row!.Id, _ => ApiTokenCalls.Add(row.Calls, now), (_, stored) => ApiTokenCalls.Add(stored, now));
        if (ApiTokenRules.ShouldTouch(row.LastUsedAt, now, _TouchInterval))
            await db.ApiTokens.Where(t => t.Id == row.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.LastUsedAt, now).SetProperty(t => t.Calls, calls), ct);
        return new ApiTokenAuthentication(Principal(row, scheme), null);
    }

    private static ClaimsPrincipal Principal(ApiTokenRow row, string scheme)
    {
        var claims = new List<Claim>
        {
            new("oid", row.OwnerId),
            // A MCP session belongs to the key that opened it. The person is read from "oid", always first (AppUser.ResolveId).
            new(ClaimTypes.NameIdentifier, AppUser.ArmingIdOf(row.OwnerId, row.Id)),
            new("preferred_username", row.OwnerLogin),
            new(ClaimTypes.Name, row.OwnerLogin),
            new(TokenIdClaim, row.Id.ToString(CultureInfo.InvariantCulture))
        };
        if (row.OwnerName is { Length: > 0 } name)
            claims.Add(new Claim("name", name));
        if (row.Scope is { Length: > 0 } scope)
            claims.Add(new Claim(ScopeClaim, scope));
        if (AccessRules.PerimeterText(AccessRules.PerimeterOf(row.Perimeter)) is { } perimeter)
            claims.Add(new Claim(PerimeterClaim, perimeter));
        claims.AddRange(Split(row.Roles).Select(role => new Claim(ClaimTypes.Role, role)));
        claims.AddRange(Split(row.Groups).Select(group => new Claim("groups", group)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    private static string[] Split(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private async Task AuditRefusalAsync(HttpContext? context, ApiTokenRow? row, string failure)
    {
        var caller = context is null ? AppUser.System : AppUser.FromHttpContext(context);
        var user = row is null ? caller : caller with { Id = row.OwnerId, Email = row.OwnerLogin };
        var target = context is null ? "jeton" : $"{context.Request.Method} {context.Request.Path}";
        // Repeated refusals (loop, fake "wlc_…"): one audit and one log per address and per window, the following ones counted.
        if (throttle.Admit(context, row is null ? RefusalAuditThrottle.UnknownToken : $"jeton-{row.Id}") is not { } grouped)
        {
            SecurityAuditMiddleware.MarkAudited(context);
            logger.LogDebug("Jeton d'API refusé ({Failure}) pour {Target} : regroupé", failure, target);
            return;
        }

        logger.LogWarning("Jeton d'API refusé ({Failure}) pour {Target}", failure, target);
        await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, target,
            new AuditContext { Success = false, Detail = $"HTTP 401 — {failure}" + RefusalAuditThrottle.GroupedDetail(grouped) });
    }

    private ApiTokenDto ToDto(ApiTokenRow row, DateTimeOffset now, IReadOnlySet<string>? functions = null)
    {
        var expiresAt = ExpiresAt(row);
        return new ApiTokenDto
        {
            Id = row.Id,
            Name = row.Name,
            Hint = row.Hint,
            CreatedAt = row.CreatedAt,
            ExpiresAt = expiresAt,
            LastUsedAt = row.LastUsedAt,
            Expired = ApiTokenRules.Status(expiresAt, row.RevokedAt, now) == ApiTokenStatus.Expired,
            ExpiresInDays = ApiTokenRules.ExpiresInDays(expiresAt, now, (int)settings.GetInteger(ApiTokenSettings.ExpiryWarnDays)),
            Scope = row.Scope,
            AllowedIps = row.AllowedIps,
            Calls24h = ApiTokenCalls.Count(_Calls.TryGetValue(row.Id, out var calls) ? calls : row.Calls, now),
            Lost = functions is null ? [] : ApiTokenScopes.Beyond(ApiTokenScopes.Parse(row.Scope), functions, ApiTokenScopeMap.Table),
            Perimeter = AccessRules.PerimeterOf(row.Perimeter)
        };
    }

    /// <summary>End of life on use (frozen rights: brought down to the Entra ID maximum duration, tokens already created included).</summary>
    private DateTimeOffset ExpiresAt(ApiTokenRow row) =>
        ApiTokenRules.EffectiveExpiry(row.OwnerId, row.CreatedAt, row.ExpiresAt, settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights));
}
