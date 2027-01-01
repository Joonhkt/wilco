using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Safeguards (break-glass, reserved accounts, admin kept, Blocked role) and audit of actions.</summary>
internal sealed partial class RightsService
{
    /// <summary>Break-glass account: it is managed in Settings › Security (never edited, blocked or deleted from Permissions); refusal audited.</summary>
    private async Task EnsureNotBreakGlassAsync(AppUser user, UserRow row, string action)
    {
        if (row.BreakGlass)
            throw await RefusedAsync(user, action, AuditEntityTypes.User, row.Id, row.DisplayName, Messages.BreakGlass_Error_Managed);
    }

    /// <summary>A local account with the name of a configuration account could never sign in: the configuration one takes precedence.</summary>
    private void EnsureNotReserved(string login)
    {
        if (_ReservedLogins.Contains(login))
            throw ApiException.Conflict(F(Messages.Account_Error_ReservedLogin, login));
    }

    /// <summary>
    ///     Safeguard: a local account does not remove from itself the permission to manage permissions (Admin infra, or any role that gives "Permissions
    ///     and accounts" on everything: direct assignment, group that gives it to them, leaving such a group, role edited) if it keeps no
    ///     other source of it. <paramref name="removed" />: assignments that disappear with the change; <paramref name="leftGroupId" />:
    ///     group the caller leaves (or that disappears); <paramref name="rolesAfter" />: functions of the roles after a role change.
    ///     Entra and configuration accounts hold this permission from their roles, which the Permissions page does not touch.
    /// </summary>
    private async Task EnsureKeepsOwnAdminAsync(WilcoDbContext db, AppUser user, Func<RoleAssignmentRow, bool> removed, string? leftGroupId,
        string action, string entityType, string entityId, string? entityName, CancellationToken ct,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? rolesAfter = null)
    {
        if (AccountRules.LocalId(user.Id) is not { } self)
            return;

        var now = await roles.FunctionsAsync(ct);
        var groups = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == self).Select(m => m.GroupId).ToListAsync(ct);
        var mine = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.ScopeType == ScopeType.All
                        && ((a.PrincipalType == PrincipalType.User && a.PrincipalId == self)
                            || (a.PrincipalType == PrincipalType.Group && groups.Contains(a.PrincipalId))))
            .ToListAsync(ct);
        var sources = mine.Where(a => ManagesRights(a.Profile, now)).ToList();
        var kept = mine.Where(a => !removed(a) && !(a.PrincipalType == PrincipalType.Group && a.PrincipalId == leftGroupId)
                                   && ManagesRights(a.Profile, rolesAfter ?? now));
        if (sources.Count > 0 && !kept.Any())
            throw await RefusedAsync(user, action, entityType, entityId, entityName, Messages.Account_Error_SelfAdmin);
    }

    /// <summary>
    ///     Safeguards of the Blocked role (<paramref name="blocks" />: would the person, seen through their effective permissions, be blocked by the
    ///     change?): the caller does not block themselves, and the last admin (who manages permissions on "all": active accounts of the
    ///     Permissions page, people who came through OpenID or the directory) is never blocked. Refusals traced in the audit.
    /// </summary>
    private async Task EnsureBlockAllowedAsync(WilcoDbContext db, AppUser user, Func<EffectiveAccessDto, bool> blocks, string action, string entityType,
        string entityId, string? entityName, CancellationToken ct)
    {
        if (blocks(await access.PreviewAsync(user.Id, ct)))
            throw await RefusedAsync(user, action, entityType, entityId, entityName, Messages.Account_Error_SelfBlock);

        var people = (await db.Users.AsNoTracking().Where(u => u.Enabled).Select(u => u.Id).ToListAsync(ct)).Select(u => UserPrincipalPrefix + u)
            .Concat(await ExternalPeopleService.OfActiveSources(db).Select(p => p.Id).ToListAsync(ct));
        var admins = new List<EffectiveAccessDto>();
        foreach (var person in people)
        {
            var seen = await access.PreviewAsync(person, ct);
            if (!seen.Blocked && AccessRules.Allows(seen.Grants, Capabilities.RightsManage, ScopeType.All, null))
                admins.Add(seen);
        }

        // The break-glass account does not count: there must always be an ordinary admin on top of it.
        var ordinary = admins.Where(a => !a.BreakGlass).ToList();
        if (ordinary.Count > 0 && ordinary.All(blocks))
            throw await RefusedAsync(user, action, entityType, entityId, entityName, Messages.Rights_Error_LastAdminBlocked);
    }

    /// <summary>Does the role give "Permissions and accounts" (Admin infra always)?</summary>
    private static bool ManagesRights(string role, IReadOnlyDictionary<string, IReadOnlyList<string>> functions) =>
        role == Profiles.AdminInfra || FunctionCatalog.Expand(functions.GetValueOrDefault(role) ?? []).Contains(Capabilities.RightsManage);

    /// <summary>Refusal of a safeguard: traced in the audit (failure), then returned to the caller as is.</summary>
    private async Task<ApiException> RefusedAsync(AppUser user, string action, string entityType, string entityId, string? name, string message)
    {
        await audit.LogAsync(user, action, entityType, entityId, new AuditContext { EntityName = name, Success = false, Details = message });
        return ApiException.InvalidState(message);
    }

    private async Task AuditAsync(AppUser user, string action, string entityType, string entityId, string? name, AuditDetail? details)
    {
        access.Invalidate();
        await audit.LogAsync(user, action, entityType, entityId, new AuditContext { EntityName = name, Detail = details });
    }

    /// <summary>
    ///     Admin action (role given or removed, account created, deleted or disabled) traced; when done from a break-glass session, the audit says so
    ///     and the other admins receive an email (messaging set up; otherwise the audit only).
    /// </summary>
    private async Task AuditAdminGestureAsync(AppUser user, string action, string entityType, string entityId, string? name, AuditDetail? details,
        CancellationToken ct)
    {
        bool rescue;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            rescue = await BreakGlassService.IsBreakGlassAsync(db, user.Id, ct);
        await AuditAsync(user, action, entityType, entityId, name, rescue ? details + "; " + AuditDetail.Of(nameof(Messages.Audit_BreakGlassMark)) : details);
        if (rescue)
            await MailBreakGlassGestureAsync(user, action, name ?? entityId, details, ct);
    }

    /// <summary>Action that gave the admin (at once: no other admin, or break-glass session): traced as an admin action; otherwise plain audit.</summary>
    private Task AuditGestureAsync(AppUser user, bool adminGesture, string action, string entityType, string entityId, string? name, AuditDetail? details,
        CancellationToken ct) =>
        adminGesture ? AuditAdminGestureAsync(user, action, entityType, entityId, name, details, ct) : AuditAsync(user, action, entityType, entityId, name, details);

    /// <summary>Email to the other admins: who, which action, on whom, from a break-glass session.</summary>
    private async Task MailBreakGlassGestureAsync(AppUser user, string action, string target, AuditDetail? details, CancellationToken ct)
    {
        var admins = (await alerts.AdminsAsync(ct)).Where(a => a.PrincipalId != user.Id).ToList();
        var sent = await alerts.MailAsync(admins, _ => new NotificationText(
                F(Messages.BreakGlass_Mail_Subject, AuditDisplay.ActionLabel(action)),
                F(Messages.BreakGlass_Mail_Body, user.Email, AuditDisplay.ActionLabel(action),
                    details is not { IsEmpty: false } ? target : $"{target} ({details.Render()})")),
            _ => new NotificationLink(null, null, "/audit", Messages.Notif_Link_SeeAudit), user, ct);
        logger.LogWarning("Geste d'admin {Action} en session de secours par {User} : {Sent} mail(s) aux admins", action, user.Email, sent);
    }
}
