using System.Globalization;
using Entities.Constants;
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

/// <summary>Assignments: role given, removed and traced removal.</summary>
internal sealed partial class RightsService
{
    public async Task<IReadOnlyList<AssignmentDto>> GetAssignmentsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.RoleAssignments.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public Task<AssignmentDto> GrantAsync(AssignmentRequest request, AppUser user, CancellationToken ct) => GrantAsync(request, user, null, ct);

    private async Task<AssignmentDto> GrantAsync(AssignmentRequest request, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        if (RightsValidator.Assignment(request) is { } error)
            throw ApiException.Validation(error);
        // Existing role (built-in or custom), which gives at least one function on this scope.
        var role = (await roles.GetAsync(ct)).GetValueOrDefault(request.Profile)
                   ?? throw ApiException.Validation(F(Messages.Roles_Error_NotFound, request.Profile));
        if (RightsValidator.Assignment(request, role.Functions, role.Name) is { } scopeError)
            throw ApiException.Validation(scopeError);

        await using var db = await contexts.CreateDbContextAsync(ct);
        // Person: local account, or person who came through OpenID or the directory ("Grant a role" from their page).
        if (request.PrincipalType == PrincipalType.User
            && await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.PrincipalId && u.BreakGlass, ct) is { } breakGlass)
            await EnsureNotBreakGlassAsync(user, breakGlass, AuditActions.RightGrant);
        var principalName = await PrincipalNameAsync(db, request.PrincipalType, request.PrincipalId, ct)
                            ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture,
                                request.PrincipalType == PrincipalType.User ? Messages.Error_User_NotFound : Messages.Error_Group_NotFound, request.PrincipalId));

        var scopeId = request.ScopeType is ScopeType.All or ScopeType.Labo ? null : request.ScopeId?.Trim();
        var scopeLabel = TextRules.NullIfBlank(request.ScopeLabel);
        if (request.ScopeType == ScopeType.Client && scopeId is not null && await db.Clients.AnyAsync(ct))
        {
            // Registry filled: only a client it knows (free input while it is empty, before the import of the pools).
            var client = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Code == scopeId, ct)
                         ?? throw ApiException.Validation(F(Messages.Clients_Error_ScopeUnknown, scopeId));
            scopeLabel ??= client.Name;
        }

        if (request.ScopeType == ScopeType.Group && scopeId is not null)
        {
            // Object group: saved or built-in; its name serves as label (followed if renamed).
            var group = (await ObjectGroupStore.LoadAsync(db, ct)).GetValueOrDefault(scopeId)
                        ?? throw ApiException.Validation(F(Messages.ObjectGroups_Error_NotFound, scopeId));
            scopeLabel = group.Name;
        }

        // One only gives what one has: each function of the role on this scope (Blocked: the permissions it would take away).
        await EnsureWithinAsync(user, await ReachAsync(db, new AssignmentDto
            {
                PrincipalType = request.PrincipalType, PrincipalId = request.PrincipalId, Profile = request.Profile, ScopeType = request.ScopeType, ScopeId = scopeId
            }, ct), false, AuditActions.RightGrant, request.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group,
            request.PrincipalId, principalName);
        if (await db.RoleAssignments.AnyAsync(a => a.PrincipalType == request.PrincipalType && a.PrincipalId == request.PrincipalId
                                                   && a.Profile == request.Profile && a.ScopeType == request.ScopeType && a.ScopeId == scopeId, ct))
            throw ApiException.Conflict(Messages.Error_Assignment_Exists);
        if (request.Profile == Profiles.Bloque)
        {
            var target = request.PrincipalId;
            await EnsureBlockAllowedAsync(db, user,
                request.PrincipalType == PrincipalType.User
                    ? a => a.PrincipalId == target || a.PrincipalId == UserPrincipalPrefix + target
                    : a => a.GroupIds.Contains(target, StringComparer.Ordinal),
                AuditActions.RightGrant, request.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group, target, principalName, ct);
        }

        var row = new RoleAssignmentRow
        {
            PrincipalType = request.PrincipalType,
            PrincipalId = request.PrincipalId,
            Profile = request.Profile,
            ScopeType = request.ScopeType,
            ScopeId = scopeId,
            ScopeLabel = scopeId is null ? null : scopeLabel,
            CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        // Blocked given to an admin: they lose the admin, as with a removal; an admin role given: another admin confirms.
        var gate = await GateAsync(db, user, approval, state => state.WithAssignment(ToDto(row)),
            Pending(AdminGesture.RoleGrant, request.PrincipalType, request.PrincipalId, principalName, request) with
            {
                Profile = row.Profile, ScopeType = row.ScopeType, ScopeId = row.ScopeId, ScopeLabel = row.ScopeLabel
            }, ct);
        db.RoleAssignments.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Same permission sent twice at once (double click): the read above does not see the other, the unique index refuses it.
            throw ApiException.Conflict(Messages.Error_Assignment_Exists);
        }

        await AuditAdminGestureAsync(user, AuditActions.RightGrant, request.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group,
            request.PrincipalId, principalName,
            AuditDisplay.RightDetails(role.Name, row.Profile, role.BuiltIn, row.ScopeType, row.ScopeLabel ?? row.ScopeId) + gate.Note + approval?.Note,
            CancellationToken.None);
        await NotifyGainsAsync(gate, user, approval);
        return ToDto(row);
    }

    public async Task<RevokeResultDto> RevokeAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.RoleAssignments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiException.NotFound(Messages.Error_Assignment_NotFound);
        var entityType = row.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group;
        // Name of the person or group in the audit, as at assignment: the search by name also finds the removal.
        var principalName = await PrincipalNameAsync(db, row.PrincipalType, row.PrincipalId, ct);
        await EnsureKeepsOwnAdminAsync(db, user, a => a.Id == id, null, AuditActions.RightRevoke, entityType, row.PrincipalId, principalName, ct);
        // Removing a permission one could not have given: refused (otherwise a permission manager would strip an admin).
        await EnsureWithinAsync(user, await ReachAsync(db, ToDto(row), ct), true, AuditActions.RightRevoke, entityType, row.PrincipalId, principalName);

        // Admin removed from someone, or given back by a removed Blocked: request to be confirmed by another admin (removal
        // of admin in a normal session as in a break-glass one). A process of the application (demo, system account) removes at once, like a
        // role that leaves the admin to all.
        var check = await AdminCheckAsync(db, user, null, state => state.WithoutAssignment(id), ct);
        if (check.Wait)
        {
            var pending = Pending(AdminGesture.RoleRevoke, row.PrincipalType, row.PrincipalId, principalName ?? row.PrincipalId, null) with
            {
                AssignmentId = row.Id, Profile = row.Profile, ScopeType = row.ScopeType, ScopeId = row.ScopeId, ScopeLabel = row.ScopeLabel
            };
            return new RevokeResultDto { Pending = true, Request = (await RequestAdminRevocationAsync(db, pending, check.Losers, check.Gainers, user, ct)).Request };
        }

        // Removing a Blocked gives rights back: not a revocation, refused if the audit cannot be written.
        if (AccessRules.IsBlocked([ToDto(row)]))
            await audit.EnsureWritableAsync(ct);
        db.RoleAssignments.Remove(row);
        await db.SaveChangesAsync(ct);
        // Committed: the rest (access key scopes, audit, permission cache) goes to completion, even if the request is cut.
        await DropPasskeyScopesAsync(db, row.PrincipalType, row.PrincipalId, CancellationToken.None);
        await AuditRevokedAsync(row, principalName, user, check.GainDetail, CancellationToken.None);
        return new RevokeResultDto();
    }

    /// <summary>Traced removal: role name as at assignment (identifier in addition for a custom role, whose name may change).</summary>
    private async Task AuditRevokedAsync(RoleAssignmentRow row, string? principalName, AppUser user, AuditDetail? extra, CancellationToken ct)
    {
        var role = (await roles.GetAsync(ct)).GetValueOrDefault(row.Profile);
        var details = AuditDisplay.RightDetails(role?.Name, row.Profile, role?.BuiltIn ?? false, row.ScopeType, row.ScopeLabel ?? row.ScopeId);
        await AuditAdminGestureAsync(user, AuditActions.RightRevoke, row.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group,
            row.PrincipalId, principalName, extra is null ? details : details + "; " + extra, ct);
    }
}
