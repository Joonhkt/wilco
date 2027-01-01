using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     Emergency accounts (break-glass, Settings › Security): local Infra admin accounts on all, never Blocked, with a strong
///     password generated here and shown only once. They sign in through the sign-in page form even if OpenID or the directory
///     are down; each sign-in is traced and notifies the admins. The last one cannot be deleted.
/// </summary>
public interface IBreakGlassService
{
    Task<BreakGlassPasswordDto> CreateAsync(BreakGlassRequest request, AppUser user, CancellationToken ct);

    /// <summary>New strong password, shown only once; the old one is no longer valid.</summary>
    Task<BreakGlassPasswordDto> RenewPasswordAsync(string id, AppUser user, CancellationToken ct);

    Task DeleteAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Successful sign-in with an emergency account (seen by the sign-in page): true if <paramref name="login" /> is one; the admins
    ///     are then notified ("Break-glass account sign-in" notification).
    /// </summary>
    Task<bool> SignedInAsync(string login, string? ip, CancellationToken ct);
}

internal sealed class BreakGlassService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    IAccessResolver access,
    INotificationEvents events,
    IOptions<AuthenticationModeOptions> authOptions,
    TimeProvider time,
    ILogger<BreakGlassService> logger) : IBreakGlassService, IDisposable
{
    private readonly IReadOnlySet<string> _ReservedLogins = AccountRules.ParseReservedLogins(authOptions.Value.ReservedLogins);

    // Count and deletion one at a time: two deletions sent together never remove the last two accounts.
    private readonly SemaphoreSlim _DeleteGate = new(1, 1);

    public void Dispose() => _DeleteGate.Dispose();

    public async Task<BreakGlassPasswordDto> CreateAsync(BreakGlassRequest request, AppUser user, CancellationToken ct)
    {
        await EnsureAdminInfraAsync(user, AuditActions.UserCreate, request.Login);
        await EnsureNotFromBreakGlassAsync(user, AuditActions.UserCreate, request.Login, ct);
        if (RightsValidator.BreakGlass(request) is { } error)
            throw ApiException.Validation(error);
        if (_ReservedLogins.Contains(request.Login))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Account_Error_ReservedLogin, request.Login));

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Users.AnyAsync(u => u.Login == request.Login, ct))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_User_LoginExists, request.Login));

        // The password is never stored in clear text nor written to the audit: only its hash is kept.
        var password = BreakGlassRules.NewPassword(request.Login);
        var now = time.GetUtcNow();
        var row = new UserRow
        {
            Id = Guid.NewGuid().ToString("N"),
            Login = request.Login,
            DisplayName = request.DisplayName,
            PasswordHash = LocalPasswordHasher.Hash(password),
            PasswordChangedAt = now,
            BreakGlass = true,
            CreatedAt = now,
            CreatedBy = user.Email
        };
        db.Users.Add(row);
        await db.SaveChangesAsync(ct);
        await AuditAsync(user, AuditActions.UserCreate, row, AuditDetail.Of(nameof(Messages.AuditText_BreakGlass_Created), row.Login));
        return new BreakGlassPasswordDto { Account = ToDto(row), Password = password };
    }

    public async Task<BreakGlassPasswordDto> RenewPasswordAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, id, ct);
        await EnsureAdminInfraAsync(user, AuditActions.PasswordReset, row.DisplayName);
        await EnsureNotFromBreakGlassAsync(user, AuditActions.PasswordReset, row.DisplayName, ct);
        var password = BreakGlassRules.NewPassword(row.Login);
        var now = time.GetUtcNow();
        row.PasswordHash = LocalPasswordHasher.Hash(password);
        row.PasswordChangedAt = now;
        // Sessions opened with the old one are closed when re-read (PasswordStamp), API tokens revoked in the same transaction.
        int revoked;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            revoked = await db.ApiTokens.Where(t => t.OwnerId == AccountRules.LocalPrefix + row.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            await transaction.CommitAsync(ct);
        }

        await AuditAsync(user, AuditActions.PasswordReset, row, AuditDetail.Of(nameof(Messages.AuditText_BreakGlass_NewPassword), revoked));
        return new BreakGlassPasswordDto { Account = ToDto(row), Password = password };
    }

    public async Task DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        await _DeleteGate.WaitAsync(ct);
        try
        {
            await DeleteCoreAsync(id, user, ct);
        }
        finally
        {
            _DeleteGate.Release();
        }
    }

    private async Task DeleteCoreAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, id, ct);
        await EnsureAdminInfraAsync(user, AuditActions.UserDelete, row.DisplayName);
        if (BreakGlassRules.DeleteRefusal(await db.Users.CountAsync(u => u.BreakGlass, ct)) is { } refusal)
        {
            await audit.LogAsync(user, AuditActions.UserDelete, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Success = false, Detail = refusal });
            throw ApiException.InvalidState(refusal);
        }

        // Refusal traced, like the other account safeguards.
        if (string.Equals(user.Id, AccountRules.LocalPrefix + row.Id, StringComparison.Ordinal))
        {
            await audit.LogAsync(user, AuditActions.UserDelete, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Success = false, Detail = AuditDetail.Of(nameof(Messages.Error_User_Self)) });
            throw ApiException.InvalidState(Messages.Error_User_Self);
        }

        await db.RoleAssignments.Where(a => a.PrincipalType == PrincipalType.User && a.PrincipalId == id).ExecuteDeleteAsync(ct);
        db.Users.Remove(row);
        await db.SaveChangesAsync(ct);
        await AuditAsync(user, AuditActions.UserDelete, row, AuditDetail.Of(nameof(Messages.AuditText_BreakGlass_Deleted), row.Login));
    }

    public async Task<bool> SignedInAsync(string login, string? ip, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Login == login && u.BreakGlass, ct);
        if (row is null)
            return false;

        var occurrence = new NotificationOccurrence(NotificationCatalog.BreakGlassLogin, "", row.Id, null,
            LocalText.Format(() => Messages.Notif_Engine_BreakGlassLogin, row.DisplayName, ip ?? "?"), "/audit",
            LinkLabel: new LocalText(() => Messages.Notif_Link_SeeAudit));
        // Every sign-in, without grouping: an emergency account being used is always worth knowing. RaiseAsync never throws.
        logger.LogWarning("Connexion par le compte de secours {Login} depuis {Ip}", login, ip);
        _ = Task.Run(() => events.RaiseAsync(occurrence), CancellationToken.None);
        return true;
    }

    /// <summary>Is the account ("user:&lt;id&gt;") an emergency account?</summary>
    internal static async Task<bool> IsBreakGlassAsync(WilcoDbContext db, string principalId, CancellationToken ct) =>
        AccountRules.LocalId(principalId) is { } id && await db.Users.AnyAsync(u => u.Id == id && u.BreakGlass, ct);

    /// <summary>
    ///     Emergency session: no new emergency account and no password renewal (it would yield lasting access, outside the vault).
    ///     Refusal audited.
    /// </summary>
    /// <summary>
    ///     Emergency account = Infra admin on all, password returned: creating, renewing or deleting it is reserved to the Infra admin,
    ///     never to the "Settings" permission alone that opens the controller (it would grant itself full admin). Refusal audited.
    /// </summary>
    private async Task EnsureAdminInfraAsync(AppUser user, string action, string target)
    {
        if (user.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal) || user.Roles.Contains(UserRoles.IT, StringComparer.Ordinal))
            return;

        await audit.LogAsync(user, action, AuditEntityTypes.User, target,
            new AuditContext { EntityName = target, Success = false, Detail = AuditDetail.Of(nameof(Messages.BreakGlass_Error_AdminOnly)) });
        throw ApiException.Forbidden(Messages.BreakGlass_Error_AdminOnly);
    }

    private async Task EnsureNotFromBreakGlassAsync(AppUser user, string action, string target, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (!await IsBreakGlassAsync(db, user.Id, ct))
            return;

        await audit.LogAsync(user, action, AuditEntityTypes.User, target,
            new AuditContext { EntityName = target, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_BreakGlass_FromSession)) });
        throw ApiException.Forbidden(Messages.BreakGlass_Error_FromBreakGlass);
    }

    internal static BreakGlassAccountDto ToDto(UserRow row) => new()
    {
        Id = row.Id,
        Login = row.Login,
        DisplayName = row.DisplayName,
        CreatedAt = row.CreatedAt,
        PasswordChangedAt = row.PasswordChangedAt,
        LastLoginAt = row.LastLoginAt
    };

    private static async Task<UserRow> FindAsync(WilcoDbContext db, string id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.BreakGlass, ct)
        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.BreakGlass_Error_NotFound, id));

    private async Task AuditAsync(AppUser user, string action, UserRow row, AuditDetail details)
    {
        access.Invalidate();
        await audit.LogAsync(user, action, AuditEntityTypes.User, row.Id, new AuditContext { EntityName = row.DisplayName, Detail = details });
    }
}
