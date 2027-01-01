using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "My account": the signed-in person reads their account and rights, corrects their name and e-mail, changes their password. Only the
///     local accounts of the database are changed here: an Entra ID account or one from the server configuration is managed elsewhere.
/// </summary>
public interface IAccountService
{
    /// <summary>
    ///     Account of <paramref name="access" />: the caller, or the person viewed in "view as". For an account outside the database, the displayed name
    ///     (<paramref name="tokenName" />) and the Entra ID groups (<paramref name="entraGroups" />) come from the token.
    /// </summary>
    Task<MyAccountDto> GetAsync(EffectiveAccessDto access, AppUser user, string? tokenName, IReadOnlyCollection<string> entraGroups,
        CancellationToken ct);

    Task<MyAccountDto> UpdateAsync(EffectiveAccessDto access, MyAccountUpdateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Checks the current (or temporary) password, applies the policy, lifts the obligation to change: the rights come back
    ///     immediately. A wrong current password counts as a sign-in failure (lockout after 5).
    /// </summary>
    Task ChangePasswordAsync(EffectiveAccessDto access, PasswordChangeRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Sends a code to the address to check (mandatory), by the chosen means (e-mail for now); a new code replaces the
    ///     previous one, but only once sent (failed sending: the old one remains valid). A code already sent to the same address less than
    ///     "Delay before sending a code again" ago is not sent again: the response says <c>AlreadySent</c> and the one received
    ///     remains the right one. The code is only kept as a hash, never returned or written to a log.
    /// </summary>
    Task<EmailCodeSentDto> SendEmailCodeAsync(EffectiveAccessDto access, EmailCodeRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Address usable for notifications: local account, the one in the database once verified (otherwise none: the sign-in identifier is not
    ///     an address); other account, that of the token (<paramref name="user" />).
    /// </summary>
    Task<string?> VerifiedMailAsync(EffectiveAccessDto? access, AppUser user, CancellationToken ct);

    /// <summary>Copied code: right, the address becomes that of the account, verified; wrong, one attempt less; expired or out of attempts, to be requested again.</summary>
    Task<MyAccountDto> VerifyEmailAsync(EffectiveAccessDto access, EmailVerifyRequest request, AppUser user, CancellationToken ct);
}

internal sealed class AccountService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    IAuditRepository auditRepository,
    IAccessResolver resolver,
    IOptions<AuthenticationModeOptions> authOptions,
    IEnumerable<IVerificationCodeSender> senders,
    ISettingsService settings,
    IApiTokenService tokens,
    AdminAlertService alerts,
    TimeProvider time) : IAccountService
{
    /// <summary>
    ///     Wrong current password: same anti brute force as sign-in ("Failures before lockout" and "Lockout duration" settings), counted per account only:
    ///     the caller is already authenticated, and a same address (NAT) may gather several people.
    /// </summary>
    private readonly LoginThrottle _Throttle = new(time);

    /// <summary>One code request at a time per local account (the service is a single one for the whole API).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _CodeGates = new(StringComparer.Ordinal);

    /// <summary>One password change at a time per local account: attempts sent together would all be judged before the first failure is counted.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _PasswordGates = new(StringComparer.Ordinal);

    public async Task<string?> VerifiedMailAsync(EffectiveAccessDto? access, AppUser user, CancellationToken ct)
    {
        if (access is null || AccountRules.KindOf(access.PrincipalId, authOptions.Value.IsDev) != AccountKind.Local)
            return user.Email;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var id = AccountRules.LocalId(access.PrincipalId) ?? "";
        return await db.Users.AsNoTracking().Where(u => u.Id == id && u.EmailVerifiedAt != null).Select(u => u.Email).FirstOrDefaultAsync(ct);
    }

    public async Task<MyAccountDto> GetAsync(EffectiveAccessDto access, AppUser user, string? tokenName, IReadOnlyCollection<string> entraGroups,
        CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var kind = AccountRules.KindOf(access.PrincipalId, authOptions.Value.IsDev);
        if (kind == AccountKind.Local)
        {
            var row = await FindAsync(db, access, ct);
            return ToDto(row, access, await GroupNamesAsync(db, row.Id, ct));
        }

        // Account outside the database: identity of the token (in "view as", the one given by the rights computation), attached Entra ID groups.
        IReadOnlyList<string> groups = entraGroups.Count == 0 || access.ViewAs
            ? []
            : await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null && entraGroups.Contains(g.EntraGroupId)).OrderBy(g => g.Name)
                .Select(g => g.Name).ToListAsync(ct);
        return new MyAccountDto
        {
            Kind = kind,
            Login = access.ViewAs ? access.PrincipalId : user.Email,
            DisplayName = access.ViewAs || string.IsNullOrWhiteSpace(tokenName) ? access.DisplayName : tokenName,
            Profiles = access.Profiles,
            RoleNames = access.RoleNames,
            Spaces = access.Spaces,
            Grants = access.Grants,
            Groups = groups,
            ViewAs = access.ViewAs,
            LastLoginAt = kind == AccountKind.Configuration && !access.ViewAs ? await auditRepository.GetLastLoginAsync(access.PrincipalId, ct) : null
        };
    }

    public async Task<MyAccountDto> UpdateAsync(EffectiveAccessDto access, MyAccountUpdateRequest request, AppUser user, CancellationToken ct)
    {
        EnsureManagedHere(access);
        if (RightsValidator.Account(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, access, ct);
        if (row.MustChangePassword)
            throw ApiException.InvalidState(Messages.Account_Error_ChangePasswordFirst);

        var previous = row.Email;
        row.DisplayName = request.DisplayName;
        // Mandatory address: empty, it stays; a new one is to be verified by a code.
        if (!string.IsNullOrWhiteSpace(request.Email) && !string.Equals(request.Email.Trim(), row.Email, StringComparison.OrdinalIgnoreCase))
        {
            row.Email = request.Email.Trim();
            row.EmailVerifiedAt = null;
        }

        await db.SaveChangesAsync(ct);
        // The displayed name is part of the computed rights (menus, "view as"): cache cleared.
        resolver.Invalidate();
        await audit.LogAsync(user, AuditActions.AccountUpdate, AuditEntityTypes.User, row.Id,
            new AuditContext { EntityName = row.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_Updated), row.DisplayName, row.Email ?? "-") });
        await alerts.TellPreviousAddressAsync(row, previous, user);
        return ToDto(row, access, await GroupNamesAsync(db, row.Id, ct));
    }

    public async Task ChangePasswordAsync(EffectiveAccessDto access, PasswordChangeRequest request, AppUser user, CancellationToken ct)
    {
        EnsureManagedHere(access);
        var gate = _PasswordGates.GetOrAdd(access.PrincipalId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await ChangePasswordCoreAsync(access, request, user, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ChangePasswordCoreAsync(EffectiveAccessDto access, PasswordChangeRequest request, AppUser user, CancellationToken ct)
    {
        var key = access.PrincipalId;
        _Throttle.Configure((int)settings.GetInteger(SecuritySettings.LoginMaxFailures), TimeSpan.FromMinutes(settings.GetInteger(SecuritySettings.LoginLockMinutes)));
        // Counter of the account only: no address here (the threshold of an address only applies to the sign-in page).
        if (_Throttle.LockedUntil(key, null) is not null)
        {
            throw new ApiException(ApiErrorCodes.RateLimited,
                string.Format(CultureInfo.CurrentCulture, Messages.Account_Error_Locked, (int)_Throttle.LockDuration.TotalMinutes),
                StatusCodes.Status429TooManyRequests);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, access, ct);
        // Break-glass account: its password lives in the vault; changing it here would create an access nobody else knows.
        if (row.BreakGlass)
        {
            await audit.LogAsync(user, AuditActions.PasswordChange, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_BreakGlassPassword)) });
            throw ApiException.Forbidden(Messages.BreakGlass_Error_OwnPassword);
        }

        if (!await PasswordHashGate.VerifyAsync(request.CurrentPassword, row.PasswordHash, ct))
        {
            _Throttle.RegisterFailure(key, null);
            await audit.LogAsync(user, AuditActions.PasswordChange, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_WrongPassword)) });
            throw ApiException.Validation(Messages.Account_Error_CurrentPassword);
        }

        if (PasswordPolicy.Validate(request.NewPassword, row.Login, request.CurrentPassword) is { } error)
            throw ApiException.Validation(error);

        var wasTemporary = row.MustChangePassword;
        var now = time.GetUtcNow();
        // New password: its API tokens are revoked by the token service (one audit each), before it is saved: a failure in between never leaves
        // the new password with the old tokens. Its other sessions close when they are read again (PasswordStamp).
        var revoked = await tokens.RevokeAllAsync(access.PrincipalId, user, ct);
        row.PasswordHash = LocalPasswordHasher.Hash(request.NewPassword);
        row.MustChangePassword = false;
        row.PasswordChangedAt = now;
        await db.SaveChangesAsync(ct);
        _Throttle.RegisterSuccess(key, null);
        // Rights given back right away (cache cleared): the interface reads its session again without asking for a new sign-in.
        resolver.Invalidate();
        await audit.LogAsync(user, AuditActions.PasswordChange, AuditEntityTypes.User, row.Id,
            new AuditContext
            {
                EntityName = row.DisplayName,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_PasswordChanged),
                    AuditDetail.Of(wasTemporary ? nameof(Messages.AuditText_Account_TempReplaced) : nameof(Messages.AuditText_Account_Voluntary)), revoked)
            });
    }

    public async Task<EmailCodeSentDto> SendEmailCodeAsync(EffectiveAccessDto access, EmailCodeRequest request, AppUser user, CancellationToken ct)
    {
        EnsureManagedHere(access);
        var email = request.Email?.Trim() ?? "";
        if (email.Length == 0)
            throw ApiException.Validation(Messages.Email_Error_Required);
        if (RightsValidator.Email(email) is { } invalid)
            throw ApiException.Validation(invalid);
        var sender = senders.FirstOrDefault(s => s.Channel == request.Channel) ?? throw ApiException.Validation(Messages.Email_Error_Channel);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, access, ct);
        if (row.MustChangePassword)
            throw ApiException.InvalidState(Messages.Account_Error_ChangePasswordFirst);

        // One request at a time per account: the second one (double click, two tabs) sees the code the first one has just sent.
        var gate = _CodeGates.GetOrAdd(row.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var minutes = (int)Math.Max(1, settings.GetInteger(ConnexionSettings.EmailCodeMinutes));
            var attempts = (int)Math.Max(1, settings.GetInteger(ConnexionSettings.EmailCodeAttempts));
            var now = time.GetUtcNow();
            var masked = EmailVerificationRules.Mask(email);
            var pending = await db.EmailVerifications.FirstOrDefaultAsync(v => v.UserId == row.Id, ct);
            // A code has just been sent to this address: no second e-mail with another code, the one received remains the right one.
            var wait = EmailVerificationRules.ResendWaitSeconds(
                pending is null ? null : new PendingEmailCode(pending.Email, pending.Channel, pending.SentAt, pending.ExpiresAt), email, request.Channel, now,
                (int)Math.Max(0, settings.GetInteger(ConnexionSettings.EmailCodeResendSeconds)));
            if (wait > 0 && pending is not null)
                return new EmailCodeSentDto
                {
                    SentTo = masked, Channel = pending.Channel, ExpiresAt = pending.ExpiresAt, Attempts = attempts, AlreadySent = true, RetryAfterSeconds = wait
                };

            // The previous code remains the right one as long as the new one has not been sent: nothing is written before sending, a failed sending changes nothing.
            var code = EmailVerificationRules.NewCode();
            if (await sender.SendAsync(email, code, minutes, user, ct) is { } error)
            {
                await audit.LogAsync(user, AuditActions.EmailVerification, AuditEntityTypes.User, row.Id,
                    new AuditContext { EntityName = row.DisplayName, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_CodeNotSent), masked, request.Channel, error) });
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Email_Error_NotSent, error));
            }

            if (pending is null)
            {
                pending = new EmailVerificationRow { UserId = row.Id, Email = email, CodeHash = "" };
                db.EmailVerifications.Add(pending);
            }

            pending.Email = email;
            pending.CodeHash = EmailVerificationRules.Hash(row.Id, email, code);
            pending.Channel = request.Channel;
            pending.SentAt = now;
            pending.ExpiresAt = now.AddMinutes(minutes);
            pending.Attempts = 0;
            await db.SaveChangesAsync(ct);
            await audit.LogAsync(user, AuditActions.EmailVerification, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_CodeSent), masked, request.Channel, minutes) });
            return new EmailCodeSentDto { SentTo = masked, Channel = request.Channel, ExpiresAt = pending.ExpiresAt, Attempts = attempts };
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MyAccountDto> VerifyEmailAsync(EffectiveAccessDto access, EmailVerifyRequest request, AppUser user, CancellationToken ct)
    {
        EnsureManagedHere(access);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, access, ct);
        // One attempt at a time per account (same lock as sending): simultaneous attempts all read the same counter and only counted one.
        var gate = _CodeGates.GetOrAdd(row.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var pending = await db.EmailVerifications.FirstOrDefaultAsync(v => v.UserId == row.Id, ct);
            var max = (int)Math.Max(1, settings.GetInteger(ConnexionSettings.EmailCodeAttempts));
            var check = EmailVerificationRules.Check(pending?.CodeHash, pending?.ExpiresAt ?? DateTimeOffset.MinValue, pending?.Attempts ?? 0, max, row.Id,
                pending?.Email ?? "", request.Code, time.GetUtcNow());

            if (check != EmailCodeCheck.Accepted)
            {
                var left = 0;
                if (pending is not null && check == EmailCodeCheck.Wrong)
                {
                    pending.Attempts++;
                    left = EmailVerificationRules.AttemptsLeft(pending.Attempts, max);
                }

                // Code expired or out of attempts: erased, a new one must be requested.
                if (pending is not null && (check != EmailCodeCheck.Wrong || left == 0))
                    db.EmailVerifications.Remove(pending);
                await db.SaveChangesAsync(ct);
                var message = check switch
                {
                    EmailCodeCheck.Wrong when left > 0 => string.Format(CultureInfo.CurrentCulture, Messages.Email_Error_Wrong, left),
                    EmailCodeCheck.Wrong or EmailCodeCheck.NoAttemptsLeft => Messages.Email_Error_NoAttempts,
                    EmailCodeCheck.Expired => Messages.Email_Error_Expired,
                    _ => Messages.Email_Error_NoCode
                };
                await audit.LogAsync(user, AuditActions.EmailVerification, AuditEntityTypes.User, row.Id,
                    new AuditContext { EntityName = row.DisplayName, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_CodeRefused), check) });
                throw ApiException.Validation(message);
            }

            var previous = row.Email;
            row.Email = pending!.Email;
            row.EmailVerifiedAt = time.GetUtcNow();
            db.EmailVerifications.Remove(pending);
            await db.SaveChangesAsync(ct);
            // "address to check" banner: the computed rights carry it.
            resolver.Invalidate();
            await audit.LogAsync(user, AuditActions.EmailVerification, AuditEntityTypes.User, row.Id,
                new AuditContext { EntityName = row.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_Account_EmailVerified), row.Email, pending.Channel) });
            await alerts.TellPreviousAddressAsync(row, previous, user);
            return ToDto(row, access with { MailToVerify = false }, await GroupNamesAsync(db, row.Id, ct));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Only an active local account is changed here; the others are managed where they are declared.</summary>
    private void EnsureManagedHere(EffectiveAccessDto access)
    {
        var refusal = AccountRules.KindOf(access.PrincipalId, authOptions.Value.IsDev) switch
        {
            AccountKind.Entra => Messages.Account_Error_NotLocalEntra,
            AccountKind.OpenId or AccountKind.Directory => Messages.Account_Error_NotLocalExternal,
            AccountKind.Configuration => Messages.Account_Error_NotLocalConfiguration,
            AccountKind.Development => Messages.Account_Error_NotLocalDevelopment,
            _ => access.Active ? null : Messages.Account_Error_Inactive
        };
        if (refusal is not null)
            throw ApiException.Forbidden(refusal);
    }

    private static async Task<UserRow> FindAsync(WilcoDbContext db, EffectiveAccessDto access, CancellationToken ct)
    {
        var id = AccountRules.LocalId(access.PrincipalId) ?? "";
        return await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
               ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_User_NotFound, access.PrincipalId));
    }

    private static async Task<IReadOnlyList<string>> GroupNamesAsync(WilcoDbContext db, string userId, CancellationToken ct) =>
        await db.GroupMembers.AsNoTracking().Where(m => m.UserId == userId)
            .Join(db.Groups.AsNoTracking(), m => m.GroupId, g => g.Id, (_, g) => g.Name)
            .OrderBy(name => name)
            .ToListAsync(ct);

    private static MyAccountDto ToDto(UserRow row, EffectiveAccessDto access, IReadOnlyList<string> groups) => new()
    {
        Kind = AccountKind.Local,
        Login = row.Login,
        DisplayName = row.DisplayName,
        Email = row.Email,
        EmailVerifiedAt = row.EmailVerifiedAt,
        BreakGlass = row.BreakGlass,
        MustChangePassword = row.MustChangePassword,
        PasswordChangedAt = row.PasswordChangedAt,
        CreatedAt = row.CreatedAt,
        LastLoginAt = row.LastLoginAt,
        Profiles = access.Profiles,
        RoleNames = access.RoleNames,
        Spaces = access.Spaces,
        Grants = access.Grants,
        Groups = groups,
        ViewAs = access.ViewAs
    };
}
