using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Local accounts, groups and assignments (Permissions page). Each change is audited and empties the permission cache.</summary>
public interface IRightsService
{
    /// <summary>
    ///     Ceiling of "Permissions and accounts" for another service that gives, changes or removes permissions (portal of a client): refused (403,
    ///     audited) if the caller does not hold all these permissions; outside a request, nothing is checked.
    /// </summary>
    Task EnsureCallerHoldsAsync(AppUser user, IEnumerable<AccessGrant> wanted, string action, string entityType, string entityId, string? name);

    Task<IReadOnlyList<UserDto>> GetUsersAsync(CancellationToken ct);

    /// <summary>Creates an account with a temporary password, returned here only once; the person will have to change it.</summary>
    Task<TemporaryPasswordDto> CreateUserAsync(UserUpsertRequest request, AppUser user, CancellationToken ct);

    Task<UserDto> UpdateUserAsync(string id, UserUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>New temporary password, returned here only once; the person will have to change it at their next sign-in.</summary>
    Task<TemporaryPasswordDto> ResetPasswordAsync(string id, AppUser user, CancellationToken ct);

    Task DeleteUserAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Demo only: fictitious person with the common password (Wilco:DemoPassword) or without a password, without a forced
    ///     change (several evaluators sign in under the same name).
    /// </summary>
    Task<UserDto> CreateDemoUserAsync(UserUpsertRequest request, string? password, CancellationToken ct);

    Task<IReadOnlyList<GroupDto>> GetGroupsAsync(CancellationToken ct);
    Task<GroupDto> CreateGroupAsync(GroupUpsertRequest request, AppUser user, CancellationToken ct);
    Task<GroupDto> UpdateGroupAsync(string id, GroupUpsertRequest request, AppUser user, CancellationToken ct);
    Task<GroupDto> SetMembersAsync(string id, GroupMembersRequest request, AppUser user, CancellationToken ct);
    Task DeleteGroupAsync(string id, AppUser user, CancellationToken ct);

    Task<IReadOnlyList<AssignmentDto>> GetAssignmentsAsync(CancellationToken ct);
    Task<AssignmentDto> GrantAsync(AssignmentRequest request, AppUser user, CancellationToken ct);
    /// <summary>
    ///     Removes an assignment; an admin role (which gives "Permissions and accounts" on everything) is not removed in one go: a request goes to the
    ///     other admins (email with a personal link), and only another admin confirms it.
    /// </summary>
    Task<RevokeResultDto> RevokeAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     The VMs of these numbers ended: what was given on them before <paramref name="before" />, by a role or in an object group, is suspended. It
    ///     gives nothing any more, the next VM of the number included, and stays visible until somebody removes it.
    /// </summary>
    Task SuspendGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct);

    /// <summary>The pool of this name was deleted, or a new one takes its name: same as <see cref="SuspendGuestsAsync" />.</summary>
    Task SuspendPoolAsync(string datacenterId, string pool, CancellationToken ct);

    /// <summary>Numbers of the VMs of a datacenter on which a right is given, by a role or in an object group.</summary>
    Task<IReadOnlyCollection<int>> GuestsWithRightsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Accounts, memberships and permissions as they are, before a file replaces them all at once (<see cref="RevokeLostAsync" />).</summary>
    Task<HeldRights> HeldAsync(CancellationToken ct);

    /// <summary>
    ///     File written but not committed yet (<paramref name="db" />): why it is refused, null if it may go. It would give the admin to someone, or take
    ///     it from someone, which another admin must confirm on the Permissions page. A lone admin (new installation) imports freely.
    /// </summary>
    Task<string?> ImportRefusalAsync(HeldRights before, WilcoDbContext db, AppUser user, CancellationToken ct);

    /// <summary>
    ///     After a file has been written: what this page would have revoked, each time traced. Account removed or disabled since
    ///     <paramref name="before" />: its API tokens and its passkey scopes; permission lost: the passkey scopes.
    /// </summary>
    Task RevokeLostAsync(HeldRights before, AppUser user, CancellationToken ct);

    /// <summary>Pending admin removal requests (overdue ones moved to "expired", traced).</summary>
    Task<IReadOnlyList<AdminRevocationDto>> GetAdminRevocationsAsync(AppUser user, CancellationToken ct);

    /// <summary>Moves overdue requests to "expired", traced and notified once each (called by the notification engine).</summary>
    Task ExpireDueAsync(CancellationToken ct);

    /// <summary>Confirms (the role is removed) or refuses a request, from the Permissions page: never by the one who made it.</summary>
    Task<AdminRevocationDto> DecideAdminRevocationAsync(string id, bool confirm, AppUser user, ArmRequest? code, CancellationToken ct);

    /// <summary>Code to copy to accept an access request (give the admin): only for an admin other than the person, request pending.</summary>
    Task<ArmingChallengeDto> AccessRequestCodeAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Cancels a pending request: only by the one who made it; nothing changes, it is traced.</summary>
    Task<AdminRevocationDto> CancelAdminRevocationAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Request of a personal link received by email (the caller's link only).</summary>
    Task<AdminRevocationDto> GetAdminRevocationLinkAsync(string token, AppUser user, CancellationToken ct);

    /// <summary>Same decision through the link received by email: single-use, valid for the admin it was sent to.</summary>
    Task<AdminRevocationDto> DecideAdminRevocationLinkAsync(string token, bool confirm, AppUser user, ArmRequest? code, CancellationToken ct);

    /// <summary>Built-in roles (in the order of <see cref="Profiles.All" />) then custom ones (by name), with their number of assignments.</summary>
    Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct);

    Task<RoleDto> CreateRoleAsync(RoleUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Functions and description of a role (name too for a custom role); Admin infra is locked.</summary>
    Task<RoleDto> UpdateRoleAsync(string id, RoleUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Built-in role: goes back to its original functions and description.</summary>
    Task<RoleDto> ResetRoleAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Custom role that is no longer given to anyone.</summary>
    Task DeleteRoleAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Pools and VMs of a datacenter, to choose a "pool" or "VM" scope.</summary>
    Task<ScopeOptionsDto> GetScopeOptionsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Active local account whose password matches, or null (same response time for an unknown account).</summary>
    Task<LocalLoginResult?> VerifyLocalLoginAsync(LocalLoginRequest request, CancellationToken ct);
}

/// <summary>Effective permissions of a caller (computed from the database, cached for a few seconds).</summary>
public interface IAccessResolver
{
    /// <summary>
    ///     <paramref name="principalId" />: "user:&lt;id&gt;" (local account), Entra identifier, or configuration account;
    ///     <paramref name="tokenRoles" />: base roles carried by the token (DevOps, IT = Admin infra);
    ///     <paramref name="entraGroups" />: Entra groups of the token, attached to application groups.
    ///     A local account with a temporary password has no permission until it has changed it.
    /// </summary>
    Task<EffectiveAccessDto> ResolveAsync(string principalId, string displayName, IReadOnlyCollection<string> tokenRoles,
        IReadOnlyCollection<string> entraGroups, CancellationToken ct);

    /// <summary>
    ///     Preview for an admin ("What they see" box, "view as"): the permissions of a person or a group as they will be,
    ///     even if their temporary password is not changed yet (<see cref="EffectiveAccessDto.MustChangePassword" /> flags it).
    /// </summary>
    Task<EffectiveAccessDto> PreviewAsync(string principalId, CancellationToken ct);

    /// <summary>
    ///     Like <see cref="PreviewAsync" />, but without their Blocked (their own and those of their groups), never kept in cache: what Blocked
    ///     takes away from them, or what removing it would give back to them (ceiling of "Permissions and accounts").
    /// </summary>
    Task<EffectiveAccessDto> PreviewUnblockedAsync(string principalId, CancellationToken ct);

    /// <summary>
    ///     "What it changes" preview ("Linked groups"): the person's permissions if the group <see cref="GroupAssignmentsChange.GroupId" />
    ///     carried these assignments instead of its own. Same computation as <see cref="PreviewAsync" />, never kept in cache.
    /// </summary>
    Task<EffectiveAccessDto> PreviewChangeAsync(string principalId, GroupAssignmentsChange change, CancellationToken ct);

    /// <summary>
    ///     Permissions of an API/MCP key: those of its person (<paramref name="access" />) limited to its rights then narrowed to its object
    ///     groups (<see cref="AccessRules.ForKey" />), never more. Only path: the request and each recomputation (<see cref="AccessInputsResolution" />).
    /// </summary>
    Task<EffectiveAccessDto> ForKeyAsync(EffectiveAccessDto access, KeyLimit key, CancellationToken ct);

    /// <summary>The API/MCP key <paramref name="keyId" /> as it is now (read again from the database, never cached); null if it no longer exists.</summary>
    Task<KeyNow?> KeyNowAsync(long keyId, CancellationToken ct);

    /// <summary>True if the source of the person (directory, OpenID) was cut, or no longer has them: no permission.</summary>
    Task<bool> GoneAsync(string principalId, CancellationToken ct) => Task.FromResult(false);

    /// <summary>Object groups (saved and built-in), cached like the permissions: those of a key, their names (describe_key tool).</summary>
    Task<IReadOnlyDictionary<string, ObjectGroupDto>> ObjectGroupsAsync(CancellationToken ct);

    void Invalidate();
}

/// <summary>
///     Assignments of a group replaced, for the duration of a preview; <paramref name="Added" />: added to those of the person, who is a
///     member of it (group not linked yet: "Link a group").
/// </summary>
public sealed record GroupAssignmentsChange(string GroupId, IReadOnlyList<AssignmentDto> Assignments, bool Added = false);

internal sealed partial class RightsService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    IAccessResolver access,
    IRoleCatalog roles,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IOptions<AuthenticationModeOptions> authOptions,
    AdminAlertService alerts,
    ISettingsService settings,
    TimeProvider time,
    ILogger<RightsService> logger,
    Wilco.Connecteur.Zone.Passkeys.RegistrePortees? portees = null,
    IAdminGrantNotifier? adminGrants = null,
    INotificationEvents? events = null,
    AccessRequestCodes? accessCodes = null,
    IHubNotifier? hub = null,
    SecretsIntegrations? secrets = null,
    IAccessContext? callers = null)
    : IRightsService
{
    /// <summary>Admin request created, decided or closed: each bell is read again (signal without content, to everyone).</summary>
    private Task BellChangedAsync() => hub?.NotificationsChangedAsync() ?? Task.CompletedTask;

    /// <summary>
    ///     Person disabled, deleted, or permission removed: their passkey scopes drop and are revoked at the remote connector. A
    ///     database person is seen under their prefixed identifier (like their tokens); a permission targets their identifier as is.
    /// </summary>
    private void DropPasskeyScopes(string principalId)
    {
        portees?.RevoquerPersonne(principalId);
        if (!principalId.StartsWith(UserPrincipalPrefix, StringComparison.Ordinal))
            portees?.RevoquerPersonne(UserPrincipalPrefix + principalId);
    }

    /// <summary>
    ///     Permission removed: from a person, their scopes; from a group, those of its members known to the database (member list of the
    ///     group). Limit: the members of an attached Entra group are only known through their token at sign-in (no Graph read),
    ///     their scopes remain until they end or are disarmed.
    /// </summary>
    private async Task DropPasskeyScopesAsync(WilcoDbContext db, PrincipalType type, string principalId, CancellationToken ct)
    {
        if (portees is null)
            return;
        if (type == PrincipalType.User)
        {
            DropPasskeyScopes(principalId);
            return;
        }

        foreach (var member in await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == principalId).Select(m => m.UserId).ToListAsync(ct))
            DropPasskeyScopes(member);
    }

    /// <summary>Prefix of the "sub" of the database local accounts (configuration accounts keep "local:").</summary>
    internal const string UserPrincipalPrefix = AccountRules.LocalPrefix;

    /// <summary>Prefix of a group seen from the Permissions page ("what its members see").</summary>
    internal const string GroupPrincipalPrefix = "group:";

    private static readonly string _DummyHash = LocalPasswordHasher.Hash(Guid.NewGuid().ToString("N"));

    /// <summary>Identifiers of the configuration accounts: they take precedence over a local account of the same name at sign-in.</summary>
    private readonly IReadOnlySet<string> _ReservedLogins = AccountRules.ParseReservedLogins(authOptions.Value.ReservedLogins);

    // ------------------------------------------------------------------------------------------- Connexion

    public async Task<LocalLoginResult?> VerifyLocalLoginAsync(LocalLoginRequest request, CancellationToken ct)
    {
        // Same identifier as the anti-bruteforce counter (invisible characters removed); the database collation also ignores other characters:
        // a row found whose identifier is not exactly this one (case aside) counts as an unknown account.
        var login = LoginThrottle.NormalizeUser(request.Login);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var found = await db.Users.FirstOrDefaultAsync(u => u.Login == login, ct);
        var row = found is not null && string.Equals(found.Login, login, StringComparison.OrdinalIgnoreCase) ? found : null;
        // Hash checked even without an account: the account cannot be guessed from the response time.
        var valid = await PasswordHashGate.VerifyAsync(request.Password, row?.PasswordHash ?? _DummyHash, ct) && row is { Enabled: true, PasswordHash: not null };
        if (!valid)
            return null;

        row!.LastLoginAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return new LocalLoginResult { UserId = row.Id, Login = row.Login, DisplayName = row.DisplayName, BreakGlass = row.BreakGlass };
    }

    // ------------------------------------------------------------------------------------------- Outils

    private static bool IsSelf(AppUser user, UserRow row) => string.Equals(user.Id, UserPrincipalPrefix + row.Id, StringComparison.Ordinal);

    private static async Task<UserRow> FindUserAsync(WilcoDbContext db, string id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_User_NotFound, id));

    private static async Task<GroupRow> FindGroupAsync(WilcoDbContext db, string id, CancellationToken ct) =>
        await db.Groups.FirstOrDefaultAsync(g => g.Id == id, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Group_NotFound, id));

    private UserDto ToDto(UserRow row, IReadOnlyCollection<GroupMemberRow> memberships) => new()
    {
        Id = row.Id,
        Login = row.Login,
        DisplayName = row.DisplayName,
        Email = row.Email,
        Enabled = row.Enabled,
        HasPassword = row.PasswordHash is not null,
        MustChangePassword = row.MustChangePassword,
        PasswordChangedAt = row.PasswordChangedAt,
        LoginReserved = _ReservedLogins.Contains(row.Login),
        CreatedAt = row.CreatedAt,
        LastLoginAt = row.LastLoginAt,
        GroupIds = memberships.Where(m => m.UserId == row.Id).Select(m => m.GroupId).ToList()
    };

    private static GroupDto ToDto(GroupRow row, IReadOnlyCollection<GroupMemberRow> memberships) => new()
    {
        Id = row.Id,
        Name = row.Name,
        Description = row.Description,
        EntraGroupId = row.EntraGroupId,
        MemberIds = memberships.Where(m => m.GroupId == row.Id).Select(m => m.UserId).ToList()
    };

    internal static AssignmentDto ToDto(RoleAssignmentRow row) => new()
    {
        Id = row.Id,
        PrincipalType = row.PrincipalType,
        PrincipalId = row.PrincipalId,
        Profile = row.Profile,
        ScopeType = row.ScopeType,
        ScopeId = row.ScopeId,
        ScopeLabel = row.ScopeLabel,
        CreatedAt = row.CreatedAt,
        CreatedBy = row.CreatedBy
    };
}

/// <summary>
///     Effective permissions: direct assignments, those of the groups (local members or Entra groups of the token), and base roles
///     (DevOps, IT = Admin infra; Proxmox = all infrastructure functions; Support = Infra read), with the functions of each role (database).
///     Cache per caller ("Effective permissions cache" parameter), emptied on each permission or role change. A local account with a temporary
///     password has no permission until it has changed it, except in a preview for an admin.
/// </summary>
internal sealed class AccessResolver(IDbContextFactory<WilcoDbContext> contexts, IMemoryCache cache, IRoleCatalog roles, ISettingsService settings,
    IHubNotifier notifier, TimeProvider? clock = null, IServiceProvider? services = null)
    : IAccessResolver
{
    /// <summary>Between the names of a cache key: a character no role or group name holds (a comma would make two lists read the same).</summary>
    private const char CacheSeparator = '\u001f';

    private int _Version;

    private TimeSpan CacheDuration => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(RightsSettings.AccessCacheSeconds)));

    /// <summary>Permissions changed: the cache is forgotten and the open frontends read theirs again (the broadcast never throws, is not awaited).</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref _Version);
        roles.Invalidate();
        _ = notifier.RightsChangedAsync();
    }

    public async Task<EffectiveAccessDto> ResolveAsync(string principalId, string displayName, IReadOnlyCollection<string> tokenRoles,
        IReadOnlyCollection<string> entraGroups, CancellationToken ct) =>
        AccountRules.WithheldUntilPasswordChange(await ComputeAsync(principalId, displayName, tokenRoles, entraGroups, null, ct));

    public Task<EffectiveAccessDto> PreviewAsync(string principalId, CancellationToken ct) => ComputeAsync(principalId, principalId, [], [], null, ct);

    public Task<EffectiveAccessDto> PreviewUnblockedAsync(string principalId, CancellationToken ct) =>
        ComputeAsync(principalId, principalId, [], [], null, ct, unblocked: true);

    /// <summary>
    ///     Object groups to expand in the computation (<see cref="AccessRules.Grants(IEnumerable{AssignmentDto}, IReadOnlyDictionary{string, IReadOnlyList{string}}, IReadOnlyDictionary{string, ObjectGroupDto})" />)
    ///     : read only if an assignment is on a group; otherwise null (nothing to expand). Only path of the computation: session, API/MCP key,
    ///     MCP, hubs, "view as", "Test an account".
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, ObjectGroupDto>?> ObjectGroupsOfAsync(IDbContextFactory<WilcoDbContext> contexts,
        IEnumerable<AssignmentDto> assignments, CancellationToken ct) =>
        assignments.Any(a => a.ScopeType == ScopeType.Group) ? await ObjectGroupStore.LoadAsync(contexts, ct) : null;

    public Task<EffectiveAccessDto> PreviewChangeAsync(string principalId, GroupAssignmentsChange change, CancellationToken ct) =>
        ComputeAsync(principalId, principalId, [], [], change, ct);

    public async Task<EffectiveAccessDto> ForKeyAsync(EffectiveAccessDto access, KeyLimit key, CancellationToken ct)
    {
        var perimeter = key.Groups();
        // Groups read again only for a narrowed key, cached like the permissions (forgotten on each permission or group change).
        var groups = perimeter is null ? null : await ObjectGroupsAsync(ct);
        return AccessRules.ForKey(access, key.Functions(), perimeter, groups);
    }

    public async Task<KeyNow?> KeyNowAsync(long keyId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == keyId, ct);
        if (row is null)
            return null;
        var expiresAt = ApiTokenRules.EffectiveExpiry(row.OwnerId, row.CreatedAt, row.ExpiresAt, settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights));
        // Owner no longer found at their source, or source cut: the key is refused at a request, so it does not act at a set time either.
        var active = ApiTokenRules.Status(expiresAt, row.RevokedAt, (clock ?? TimeProvider.System).GetUtcNow()) == ApiTokenStatus.Active
                     && !await GoneAsync(row.OwnerId, ct);
        return new KeyNow(active, KeyLimit.Of(row.Scope, row.Perimeter), row.Name);
    }

    // Asked for on use: the presence service itself needs this one.
    public async Task<bool> GoneAsync(string principalId, CancellationToken ct) =>
        services?.GetService<IExternalPresence>() is { } presence && !await presence.StillPresentAsync(principalId, ct);

    public async Task<IReadOnlyDictionary<string, ObjectGroupDto>> ObjectGroupsAsync(CancellationToken ct) =>
        await cache.GetOrCreateAsync($"objectgroups:{Volatile.Read(ref _Version)}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheDuration;
            return (IReadOnlyDictionary<string, ObjectGroupDto>)await ObjectGroupStore.LoadAsync(contexts, ct);
        }) ?? new Dictionary<string, ObjectGroupDto>(StringComparer.Ordinal);

    /// <summary>
    ///     Permissions as the assignments give them (cached), temporary password flag included; <paramref name="change" />:
    ///     the assignments of a group replaced (preview, outside cache).
    /// </summary>
    private async Task<EffectiveAccessDto> ComputeAsync(string principalId, string displayName, IReadOnlyCollection<string> tokenRoles,
        IReadOnlyCollection<string> entraGroups, GroupAssignmentsChange? change, CancellationToken ct, bool unblocked = false)
    {
        var key = change is null && !unblocked
            ? $"access:{Volatile.Read(ref _Version)}:{principalId}:{string.Join(CacheSeparator, tokenRoles.Order())}:{string.Join(CacheSeparator, entraGroups.Order())}"
            : null;
        if (key is not null && cache.TryGetValue(key, out EffectiveAccessDto? cached) && cached is not null)
            return cached;

        var assignments = new List<AssignmentDto>(AccessRules.FromLegacyRoles(principalId, tokenRoles));
        var name = displayName;
        var mustChangePassword = false;
        long passwordStamp = 0;
        var breakGlass = false;
        var mailToVerify = false;
        IReadOnlyList<string> memberOf = [];
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var localId = principalId.StartsWith(RightsService.UserPrincipalPrefix, StringComparison.Ordinal)
                ? principalId[RightsService.UserPrincipalPrefix.Length..]
                : null;
            var groupId = principalId.StartsWith(RightsService.GroupPrincipalPrefix, StringComparison.Ordinal)
                ? principalId[RightsService.GroupPrincipalPrefix.Length..]
                : null;
            // A group has no "person" assignment: no account identifier is empty.
            var userId = groupId is not null || (localId is null && await db.Users.AnyAsync(u => u.Id == principalId, ct)) ? "" : localId ?? principalId;
            var groupIds = groupId is not null
                ? [groupId]
                : localId is null
                    ? new List<string>()
                    : await db.GroupMembers.AsNoTracking().Where(m => m.UserId == localId).Select(m => m.GroupId).ToListAsync(ct);
            // Person who came through OpenID or the directory: their groups of the last sign-in, in addition to those of the token (Entra mode).
            var keys = entraGroups.Select(g => g.ToLowerInvariant()).ToList();
            if (localId is null && groupId is null)
                keys.AddRange((await db.ExternalPeople.AsNoTracking().Where(p => p.Id == principalId).Select(p => p.GroupKeys).FirstOrDefaultAsync(ct) ?? [])
                    .Select(k => k.ToLowerInvariant()));
            // Keys compared case-insensitively (Entra identifier sometimes typed in upper case): there are few linked groups.
            if (keys.Count > 0)
                groupIds.AddRange((await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).Select(g => new { g.Id, g.EntraGroupId }).ToListAsync(ct))
                    .Where(g => keys.Contains(g.EntraGroupId!.ToLowerInvariant())).Select(g => g.Id));

            memberOf = groupIds.Distinct(StringComparer.Ordinal).ToList();
            var rows = await db.RoleAssignments.AsNoTracking()
                .Where(a => (a.PrincipalType == PrincipalType.User && a.PrincipalId == userId) || (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId)))
                .ToListAsync(ct);
            assignments.AddRange(rows.Where(r => change is null || change.Added || r.PrincipalType != PrincipalType.Group || r.PrincipalId != change.GroupId)
                .Select(RightsService.ToDto));
            if (change is not null && (change.Added || groupIds.Contains(change.GroupId, StringComparer.Ordinal)))
                assignments.AddRange(change.Assignments);
            if (localId is not null)
            {
                var account = await db.Users.AsNoTracking().Where(u => u.Id == localId)
                    .Select(u => new { u.DisplayName, u.Enabled, u.MustChangePassword, u.PasswordChangedAt, u.BreakGlass, u.Email, u.EmailVerifiedAt })
                    .FirstOrDefaultAsync(ct);
                if (account is not { Enabled: true })
                {
                    // Account disabled or deleted: no permission, and the interface closes the session.
                    var none = new EffectiveAccessDto { PrincipalId = principalId, DisplayName = account?.DisplayName ?? displayName, Active = false };
                    if (key is not null)
                        cache.Set(key, none, CacheDuration);
                    return none;
                }

                name = account.DisplayName;
                mustChangePassword = account.MustChangePassword;
                passwordStamp = account.PasswordChangedAt?.ToUnixTimeMilliseconds() ?? 0;
                breakGlass = account.BreakGlass;
                mailToVerify = EmailVerificationRules.MustVerify(AccountKind.Local, account.BreakGlass, account.Email, account.EmailVerifiedAt);
                // Break-glass account: Admin infra on everything, whatever it was given (Blocked included).
                if (breakGlass)
                {
                    assignments.Clear();
                    assignments.AddRange(BreakGlassRules.Assignments(principalId));
                }
            }
            else if (groupId is not null)
                name = await db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => g.Name).FirstOrDefaultAsync(ct) ?? displayName;
            else if (await db.ExternalPeople.AsNoTracking().Where(p => p.Id == principalId).Select(p => p.DisplayName).FirstOrDefaultAsync(ct) is { Length: > 0 } known)
                name = known;
        }

        if (unblocked)
            assignments.RemoveAll(a => a.Profile == Profiles.Bloque);
        var definitions = await roles.GetAsync(ct);
        // Blocked wins: no permission (token roles included), its roles stay listed for the Permissions page. Object groups:
        // read again only when a role is given on one of them, expanded into permissions on their objects.
        var objectGroups = await ObjectGroupsOfAsync(contexts, assignments, ct);
        var grants = AccessRules.Grants(assignments, definitions.ToDictionary(r => r.Key, r => r.Value.Functions, StringComparer.Ordinal), objectGroups);
        var profiles = assignments.Select(a => a.Profile).Distinct(StringComparer.Ordinal)
            .OrderBy(p => Profiles.All.Contains(p) ? Profiles.All.ToList().IndexOf(p) : int.MaxValue)
            .ThenBy(p => definitions.GetValueOrDefault(p)?.Name ?? p, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var access = new EffectiveAccessDto
        {
            PrincipalId = principalId,
            DisplayName = name,
            Profiles = profiles,
            LaboProfiles = AccessRules.LaboProfiles(assignments, objectGroups),
            RoleNames = profiles.Where(p => definitions.ContainsKey(p) || p == FunctionCatalog.LegacyProxmoxRole)
                .ToDictionary(p => p, p => definitions.GetValueOrDefault(p)?.Name ?? Messages.Roles_LegacyProxmox, StringComparer.Ordinal),
            Spaces = AccessRules.SpacesOf(grants),
            Roles = AccessRules.RolesOf(grants),
            Grants = grants,
            HeldFunctions = AccessRules.HeldFunctions(assignments, definitions.ToDictionary(r => r.Key, r => r.Value.Functions, StringComparer.Ordinal)),
            Blocked = AccessRules.IsBlocked(assignments),
            MustChangePassword = mustChangePassword,
            PasswordStamp = passwordStamp,
            GroupIds = memberOf,
            MailToVerify = mailToVerify,
            BreakGlass = breakGlass
        };
        if (key is not null)
            cache.Set(key, access, CacheDuration);
        return access;
    }
}
