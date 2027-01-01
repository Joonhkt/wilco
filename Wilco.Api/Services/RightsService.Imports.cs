using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Accounts and permissions written by an imported file: what they take away is revoked as from the Permissions page.</summary>
internal sealed partial class RightsService
{
    public async Task<HeldRights> HeldAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await HeldAsync(db, await SnapshotAsync(db, ct), ct);
    }

    public async Task<string?> ImportRefusalAsync(HeldRights before, WilcoDbContext db, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(db);
        if (user.Id == AppUser.System.Id)
            return null;
        // Functions of the roles as the file leaves them: the ones in memory are those from before.
        var functions = new Dictionary<string, IReadOnlyList<string>>(await roles.FunctionsAsync(ct), StringComparer.Ordinal);
        foreach (var role in await db.Roles.AsNoTracking().Where(r => r.Id != Profiles.AdminInfra).ToListAsync(ct))
            functions[role.Id] = [.. role.Functions.Where(FunctionCatalog.IsKnown)];
        var after = await HeldAsync(db, await AdminGrantNotifier.ReadAsync(db, functions, ct), ct);
        var caller = AccountRules.LocalId(user.Id) ?? user.Id;
        // Break-glass account brought by the file: admin on everything, without any permission to read.
        var here = await contexts.CreateDbContextAsync(ct);
        await using (here)
        {
            var known = (await here.Users.AsNoTracking().Where(u => u.BreakGlass).Select(u => u.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            var rescue = await db.Users.AsNoTracking().Where(u => u.BreakGlass && !known.Contains(u.Id)).Select(u => new { u.Id, u.DisplayName, u.Enabled }).ToListAsync(ct);
            IReadOnlyList<AdminSnapshotPerson> gainers =
                [.. AdminGainRules.Gainers(before.State, after.State), .. rescue.Select(u => new AdminSnapshotPerson(u.Id, u.DisplayName, u.Enabled, [], []))];
            var losers = AdminLossRules.Losers(before.State, after.State).Where(p => p.Id != caller).ToList();
            var confirm = AdminGainRules.MustConfirm(before.State, gainers, caller, await BreakGlassService.IsBreakGlassAsync(here, user.Id, ct));
            return confirm ? F(Messages.Configuration_Error_AdminGiven, ObjectList.Block(gainers.Select(p => p.Name)))
                : losers.Count > 0 ? F(Messages.Configuration_Error_AdminTaken, ObjectList.Block(losers.Select(p => p.Name)))
                : await CanAdministerAsync(before.State, here, ct) && !await CanAdministerAsync(after.State, db, ct) ? Messages.Configuration_Error_NoAdminLeft
                : null;
        }
    }

    /// <summary>Someone can still sign in and administer: a local account needs its password, a person of OpenID or the directory does not.</summary>
    private static async Task<bool> CanAdministerAsync(AdminSnapshot state, WilcoDbContext db, CancellationToken ct)
    {
        var accounts = await db.Users.AsNoTracking().Select(u => new { u.Id, u.Enabled, u.BreakGlass, Password = u.PasswordHash != null && u.PasswordHash != "" }).ToListAsync(ct);
        return accounts.Any(a => a is { BreakGlass: true, Enabled: true, Password: true })
               || AdminLossRules.Admins(state).Any(p => accounts.FirstOrDefault(a => a.Id == p.Id) is not { Password: false });
    }

    private static async Task<HeldRights> HeldAsync(WilcoDbContext db, AdminSnapshot state, CancellationToken ct)
    {
        // Break-glass accounts too: outside the Permissions page, but in the file like the others.
        var rescue = await db.Users.AsNoTracking().Where(u => u.BreakGlass).Select(u => new { u.Id, u.DisplayName, u.Enabled }).ToListAsync(ct);
        return new HeldRights(state with { People = [.. state.People, .. rescue.Select(u => new AdminSnapshotPerson(u.Id, u.DisplayName, u.Enabled, [], []))] },
            (await db.Users.AsNoTracking().Select(u => u.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal));
    }

    public async Task RevokeLostAsync(HeldRights before, AppUser user, CancellationToken ct)
    {
        var after = (await HeldAsync(ct)).State;
        var people = after.People.ToDictionary(p => p.Id, StringComparer.Ordinal);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var gone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var person in before.State.People)
        {
            var now = people.GetValueOrDefault(person.Id);
            // Someone from OpenID or the directory is known again at their next sign-in: only their scopes drop.
            if (now is null && !before.Accounts.Contains(person.Id))
                DropPasskeyScopes(person.Id);
            else if (now is null)
            {
                gone.Add(person.Id);
                DropPasskeyScopes(person.Id);
                await CloseRevocationsOfAsync(db, PrincipalType.User, person.Id, user, ct);
                var revoked = await RevokeTokensAsync(db, person.Id, ct);
                await ForgetNotificationsAsync(db, UserPrincipalPrefix + person.Id);
                await AuditAdminGestureAsync(user, AuditActions.UserDelete, AuditEntityTypes.User, person.Id, person.Name,
                    AuditDetail.Of(nameof(Messages.Rights_Audit_TokensRevoked), revoked), ct);
            }
            else if (person.Enabled && !now.Enabled)
            {
                DropPasskeyScopes(person.Id);
                var revoked = await RevokeTokensAsync(db, person.Id, ct);
                var login = await db.Users.AsNoTracking().Where(u => u.Id == person.Id).Select(u => u.Login).FirstOrDefaultAsync(ct);
                await AuditAdminGestureAsync(user, AuditActions.UserUpdate, AuditEntityTypes.User, person.Id, person.Name,
                    AuditDetail.Of(nameof(Messages.Rights_Audit_UserState), login, false) + "; " + AuditDetail.Of(nameof(Messages.Rights_Audit_TokensRevoked), revoked), ct);
            }
            else if (HeldRightsRules.Loses(before.State, person, after, now))
                DropPasskeyScopes(person.Id);
        }

        // Permissions removed from someone who is still there, each traced; those of a removed account went with it.
        foreach (var lost in HeldRightsRules.Lost(before.State, after).Where(a => a.PrincipalType != PrincipalType.User || !gone.Contains(a.PrincipalId)))
        {
            var row = new RoleAssignmentRow
            {
                PrincipalType = lost.PrincipalType, PrincipalId = lost.PrincipalId, Profile = lost.Profile, ScopeType = lost.ScopeType, ScopeId = lost.ScopeId,
                ScopeLabel = lost.ScopeLabel
            };
            await AuditRevokedAsync(row, await PrincipalNameAsync(db, lost.PrincipalType, lost.PrincipalId, ct), user, null, ct);
        }

        foreach (var group in before.State.GroupLinks.Keys.Where(g => !after.GroupLinks.ContainsKey(g)))
            await CloseRevocationsOfAsync(db, PrincipalType.Group, group, user, ct);
    }
}
