using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Local accounts: creation, editing, temporary password, deletion and revoked tokens.</summary>
internal sealed partial class RightsService
{
    public async Task<IReadOnlyList<UserDto>> GetUsersAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Break-glass accounts: set in Settings › Security, not in Permissions.
        var users = await db.Users.AsNoTracking().Where(u => !u.BreakGlass).OrderBy(u => u.DisplayName).ToListAsync(ct);
        var memberships = await db.GroupMembers.AsNoTracking().ToListAsync(ct);
        return users.Select(u => ToDto(u, memberships)).ToList();
    }

    public Task<TemporaryPasswordDto> CreateUserAsync(UserUpsertRequest request, AppUser user, CancellationToken ct) => CreateUserAsync(request, user, null, ct);

    /// <summary>Confirmed by another admin (account that would be born admin): the temporary password is returned to the one confirming.</summary>
    private async Task<TemporaryPasswordDto> CreateUserAsync(UserUpsertRequest request, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        // The temporary password is never stored in clear text or written to the audit: only its hash is kept.
        var password = PasswordGenerator.Temporary(request.Login);
        var row = await AddUserAsync(request, password, mustChangePassword: true, user, AuditDetail.Of(nameof(Messages.Rights_Audit_UserCreatedTemp), request.Login), ct, approval);
        return new TemporaryPasswordDto { User = ToDto(row, []), Password = password };
    }

    public async Task<UserDto> CreateDemoUserAsync(UserUpsertRequest request, string? password, CancellationToken ct) =>
        ToDto(await AddUserAsync(request, password, mustChangePassword: false, AppUser.System, AuditDetail.Of(nameof(Messages.Rights_Audit_UserCreatedDemo), request.Login), ct), []);

    public Task<UserDto> UpdateUserAsync(string id, UserUpsertRequest request, AppUser user, CancellationToken ct) =>
        UpdateUserAsync(id, request, user, null, ct);

    private async Task<UserDto> UpdateUserAsync(string id, UserUpsertRequest request, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        if (RightsValidator.User(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindUserAsync(db, id, ct);
        await EnsureNotBreakGlassAsync(user, row, AuditActions.UserUpdate);
        await EnsureCoversPrincipalAsync(db, user, PrincipalType.User, row.Id, AuditActions.UserUpdate, AuditEntityTypes.User, row.DisplayName, ct);
        if (!request.Enabled && IsSelf(user, row))
            throw await RefusedAsync(user, AuditActions.UserUpdate, AuditEntityTypes.User, row.Id, row.DisplayName, Messages.Error_User_Self);
        // An account from before the reservation can keep its identifier; only a new identifier is checked.
        if (!string.Equals(row.Login, request.Login, StringComparison.OrdinalIgnoreCase))
            EnsureNotReserved(request.Login);
        if (await db.Users.AnyAsync(u => u.Login == request.Login && u.Id != id, ct))
            throw ApiException.Conflict(F(Messages.Error_User_LoginExists, request.Login));

        var email = TextRules.NullIfBlank(request.Email);
        var disabled = row.Enabled && !request.Enabled;
        if (disabled)
            await GateAsync(db, user, approval, state => state.WithUserEnabled(row.Id, false),
                Pending(AdminGesture.UserDisable, PrincipalType.User, row.Id, row.DisplayName, request), ct);
        // Admin account reactivated: it receives the admin, another admin confirms.
        var gained = !row.Enabled && request.Enabled
            ? (await GateAsync(db, user, approval, state => state.WithUserEnabled(row.Id, true),
                Pending(AdminGesture.UserEnable, PrincipalType.User, row.Id, row.DisplayName, request), ct)).Note
            : null;
        // New address: to be verified by a code (My account); set after the guards, which save a pending request with this context.
        if (!string.Equals(email, row.Email, StringComparison.OrdinalIgnoreCase))
            row.EmailVerifiedAt = null;
        var previous = row.Email;
        row.Login = request.Login;
        row.DisplayName = request.DisplayName;
        row.Email = email;
        row.Enabled = request.Enabled;
        // Account disabled: its API tokens are revoked in the same transaction (reactivating it does not make them valid again).
        var revoked = 0;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            if (disabled)
                revoked = await RevokeTokensAsync(db, row.Id, ct);
            await transaction.CommitAsync(ct);
        }

        if (disabled)
            DropPasskeyScopes(row.Id);
        var details = AuditDetail.Of(nameof(Messages.Rights_Audit_UserState), row.Login, row.Enabled)
                      + (disabled ? "; " + AuditDetail.Of(nameof(Messages.Rights_Audit_TokensRevoked), revoked) : null) + gained + approval?.Note;
        if (disabled || gained is not null)
            await AuditAdminGestureAsync(user, AuditActions.UserUpdate, AuditEntityTypes.User, row.Id, row.DisplayName, details, CancellationToken.None);
        else
            await AuditAsync(user, AuditActions.UserUpdate, AuditEntityTypes.User, row.Id, row.DisplayName, details);
        await alerts.TellPreviousAddressAsync(row, previous, user);
        return ToDto(row, await db.GroupMembers.AsNoTracking().Where(m => m.UserId == id).ToListAsync(ct));
    }

    public Task<TemporaryPasswordDto> ResetPasswordAsync(string id, AppUser user, CancellationToken ct) => ResetPasswordAsync(id, user, null, ct);

    /// <summary>
    ///     Account that is not admin: the temporary password is returned to the one resetting. Admin: never to them;
    ///     it goes to the verified address of the account, or, without messaging or a verified address, the request waits for another admin, who alone
    ///     receives it (<see cref="AdminPasswordResetRules" />).
    /// </summary>
    private async Task<TemporaryPasswordDto> ResetPasswordAsync(string id, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindUserAsync(db, id, ct);
        await EnsureNotBreakGlassAsync(user, row, AuditActions.PasswordReset);
        await EnsureCoversPrincipalAsync(db, user, PrincipalType.User, row.Id, AuditActions.PasswordReset, AuditEntityTypes.User, row.DisplayName, ct);
        // One's own account: "My account" (otherwise the admin would end up without permissions until the change).
        if (IsSelf(user, row))
            throw await RefusedAsync(user, AuditActions.PasswordReset, AuditEntityTypes.User, row.Id, row.DisplayName, Messages.Account_Error_SelfReset);

        // Admin if it were active: disabled, reset then reactivated, it would not slip past.
        var admin = AdminLossRules.IsAdmin((await SnapshotAsync(db, ct)).WithUserEnabled(row.Id, true), row.Id);
        var verified = row.EmailVerifiedAt is not null && !string.IsNullOrWhiteSpace(row.Email);
        var route = AdminPasswordResetRules.Route(admin, admin && verified && await alerts.MailReadyAsync(ct), verified, approval is not null);
        if (route == PasswordResetRoute.SecondAdmin)
        {
            var pending = Pending(AdminGesture.PasswordReset, PrincipalType.User, row.Id, row.DisplayName, null);
            var (request, existing) = await RequestAdminRevocationAsync(db, pending, [new AdminSnapshotPerson(row.Id, row.DisplayName, row.Enabled, [], [])], [], user, ct);
            throw ApiException.AdminConfirmationPending(existing
                ? F(Messages.Rights_Gesture_AlreadyPending, request.PrincipalName)
                : F(Messages.Rights_PasswordReset_Pending, row.DisplayName), request.Id);
        }

        var password = PasswordGenerator.Temporary(row.Login);
        var byMail = route == PasswordResetRoute.ByMail;
        // Email first: if it does not go, nothing changes (the person is not deprived of their password without having another).
        if (byMail && await alerts.MailAsync([new AdminContact(UserPrincipalPrefix + row.Id, row.DisplayName, row.Email)],
                _ => new NotificationText(Messages.Account_PasswordReset_Mail_Subject,
                    F(Messages.Account_PasswordReset_Mail_Body, user.Email, row.Login, password)),
                _ => new NotificationLink(AuditEntityTypes.User, row.Id, LocalLoginRules.LoginPath, Messages.Account_PasswordReset_Link), user, ct, _ => password) == 0)
            throw await RefusedAsync(user, AuditActions.PasswordReset, AuditEntityTypes.User, row.Id, row.DisplayName,
                F(Messages.Rights_PasswordReset_MailFailed, row.DisplayName));

        row.PasswordHash = LocalPasswordHasher.Hash(password);
        row.MustChangePassword = true;
        await db.SaveChangesAsync(ct);
        // The person's permissions are held back from now on (cache emptied): an open session can no longer do anything.
        var where = byMail ? "; " + AuditDetail.Of(nameof(Messages.Rights_Audit_PasswordByMail))
            : approval is not null ? "; " + AuditDetail.Of(nameof(Messages.Rights_Audit_PasswordToApprover)) : null;
        await AuditAsync(user, AuditActions.PasswordReset, AuditEntityTypes.User, row.Id, row.DisplayName,
            AuditDetail.Of(nameof(Messages.Rights_Audit_PasswordReset)) + where + approval?.Note);
        return new TemporaryPasswordDto
        {
            User = ToDto(row, await db.GroupMembers.AsNoTracking().Where(m => m.UserId == id).ToListAsync(ct)),
            Password = byMail ? "" : password,
            SentByMail = byMail
        };
    }

    public Task DeleteUserAsync(string id, AppUser user, CancellationToken ct) => DeleteUserAsync(id, user, null, ct);

    private async Task DeleteUserAsync(string id, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindUserAsync(db, id, ct);
        await EnsureNotBreakGlassAsync(user, row, AuditActions.UserDelete);
        await EnsureCoversPrincipalAsync(db, user, PrincipalType.User, row.Id, AuditActions.UserDelete, AuditEntityTypes.User, row.DisplayName, ct);
        if (IsSelf(user, row))
            throw await RefusedAsync(user, AuditActions.UserDelete, AuditEntityTypes.User, row.Id, row.DisplayName, Messages.Error_User_Self);
        await GateAsync(db, user, approval, state => state.WithoutUser(row.Id), Pending(AdminGesture.UserDelete, PrincipalType.User, row.Id, row.DisplayName, null), ct);

        int revoked;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.RoleAssignments.Where(a => a.PrincipalType == PrincipalType.User && a.PrincipalId == id).ExecuteDeleteAsync(ct);
            db.Users.Remove(row);
            await db.SaveChangesAsync(ct);
            revoked = await RevokeTokensAsync(db, row.Id, ct);
            await transaction.CommitAsync(ct);
        }

        // Account deleted: the rest (passkey scopes, audit) goes to completion, even if the request is cut.
        DropPasskeyScopes(row.Id);
        await CloseRevocationsOfAsync(db, PrincipalType.User, row.Id, user, CancellationToken.None);
        await ForgetNotificationsAsync(db, UserPrincipalPrefix + row.Id);
        await AuditAdminGestureAsync(user, AuditActions.UserDelete, AuditEntityTypes.User, row.Id, row.DisplayName, AuditDetail.Of(nameof(Messages.Rights_Audit_UserDeleted), row.Login, revoked) + approval?.Note,
            CancellationToken.None);
    }

    /// <summary>Account deleted: its webhook (vault), its choices and its bell reads do not remain. Never throws.</summary>
    private async Task ForgetNotificationsAsync(WilcoDbContext db, string ownerId)
    {
        try
        {
            await NotificationDestinations.ForgetAsync(db, secrets, ownerId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Compte {Owner} supprimé : notifications personnelles non effacées", ownerId);
        }
    }

    /// <summary>Still valid API tokens of the account revoked (disabled, deleted), in the transaction of the change; their number.</summary>
    private Task<int> RevokeTokensAsync(WilcoDbContext db, string userId, CancellationToken ct)
    {
        var owner = UserPrincipalPrefix + userId;
        var now = time.GetUtcNow();
        return db.ApiTokens.Where(t => t.OwnerId == owner && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>Common creation: identifier valid, free and not reserved for a configuration account; password kept as a hash.</summary>
    private async Task<UserRow> AddUserAsync(UserUpsertRequest request, string? password, bool mustChangePassword, AppUser user, AuditDetail details,
        CancellationToken ct, AdminApproval? approval = null)
    {
        if (RightsValidator.User(request) is { } error)
            throw ApiException.Validation(error);
        EnsureNotReserved(request.Login);

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Users.AnyAsync(u => u.Login == request.Login, ct))
            throw ApiException.Conflict(F(Messages.Error_User_LoginExists, request.Login));

        var row = new UserRow
        {
            Id = Guid.NewGuid().ToString("N"),
            Login = request.Login,
            DisplayName = request.DisplayName,
            Email = TextRules.NullIfBlank(request.Email),
            PasswordHash = password is null ? null : LocalPasswordHasher.Hash(password),
            MustChangePassword = mustChangePassword,
            Enabled = request.Enabled,
            CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        // An account that would be born admin waits for another admin, like any action that gives the admin (target: the identifier, the account does
        // not exist).
        var gained = (await GateAsync(db, user, approval, state => state.WithUser(new AdminSnapshotPerson(row.Id, row.DisplayName, row.Enabled, [], [])),
            Pending(AdminGesture.UserCreate, PrincipalType.User, row.Login, row.DisplayName, request), ct)).Note;
        db.Users.Add(row);
        await db.SaveChangesAsync(ct);
        await AuditAdminGestureAsync(user, AuditActions.UserCreate, AuditEntityTypes.User, row.Id, row.DisplayName, details + gained + approval?.Note, CancellationToken.None);
        return row;
    }
}
