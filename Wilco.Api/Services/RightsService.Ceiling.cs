using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Ceiling of "Permissions and accounts" (<see cref="GrantCeilingRules" />): one only gives, removes or changes what one has. Checked here
///     for every path that gives permissions (assignment to a person, a group, a linked directory group, on an object group;
///     members of a group; role created, edited, restored, deleted; account edited, password, deletion; portal of a client), MCP
///     included. A blocked person counts with their permissions apart from Blocked: unblocking them or touching their access (password) is
///     giving them back. A process of the application (without a request: demo, background sync) has no ceiling.
/// </summary>
internal sealed partial class RightsService
{
    /// <summary>Permissions of the caller (current request, key included); null outside a request.</summary>
    private IReadOnlyCollection<AccessGrant>? CallerGrants => callers?.Current is { } current ? current.Grants : null;

    /// <summary>Refused (403, audited) if the caller does not hold all these permissions on their scope or a scope that contains it.</summary>
    private async Task EnsureWithinAsync(AppUser user, IEnumerable<AccessGrant> wanted, bool change, string action, string entityType, string entityId,
        string? name)
    {
        if (CallerGrants is not { } caller)
            return;
        var missing = GrantCeilingRules.Missing(caller, wanted);
        if (missing.Count > 0)
            throw await CeilingRefusedAsync(user, change ? GrantCeilingRules.ChangeRefusal(missing)! : GrantCeilingRules.Refusal(missing)!, action, entityType,
                entityId, name);
    }

    /// <summary>Check shared with the other services that give permissions (portal of a client): the same ceiling, audited the same way.</summary>
    public Task EnsureCallerHoldsAsync(AppUser user, IEnumerable<AccessGrant> wanted, string action, string entityType, string entityId, string? name) =>
        EnsureWithinAsync(user, wanted, true, action, entityType, entityId, name);

    /// <summary>Role created or edited: refused (403, audited) if it contains a function the caller does not have.</summary>
    private async Task EnsureFunctionsHeldAsync(AppUser user, IEnumerable<string> functions, string action, string entityId, string? name)
    {
        if (CallerGrants is not { } caller)
            return;
        var missing = GrantCeilingRules.MissingFunctions(caller, functions);
        if (missing.Count > 0)
            throw await CeilingRefusedAsync(user, GrantCeilingRules.Refusal(missing)!, action, AuditEntityTypes.Role, entityId, name);
    }

    /// <summary>
    ///     Permissions touched by an assignment: those of its role on its scope (object group expanded); for Blocked, those it takes away (or that
    ///     removing it gives back) from each person affected (blocking an admin is stripping them).
    /// </summary>
    private async Task<IReadOnlyList<AccessGrant>> ReachAsync(WilcoDbContext db, AssignmentDto assignment, CancellationToken ct,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? functions = null)
    {
        if (assignment.Profile == Profiles.Bloque)
            return await BlockReachAsync(db, assignment.PrincipalType, assignment.PrincipalId, ct);
        return AccessRules.Grants([assignment], functions ?? await roles.FunctionsAsync(ct), await ObjectGroupStore.LoadAsync(db, ct));
    }

    /// <summary>
    ///     Blocked given or removed: the permissions of each person affected, their Blocked set aside (a blocked person has no permission, so
    ///     unblocking them gives back all of theirs); for a group, those of each of its members (local accounts and people of the linked directory),
    ///     even if the group gives no role, plus those of the group.
    /// </summary>
    private async Task<IReadOnlyList<AccessGrant>> BlockReachAsync(WilcoDbContext db, PrincipalType type, string id, CancellationToken ct,
        string? alsoLinkedTo = null)
    {
        var people = new List<string>();
        var reach = new List<AccessGrant>();
        if (type == PrincipalType.User)
            people.Add(await db.Users.AsNoTracking().AnyAsync(u => u.Id == id, ct) ? UserPrincipalPrefix + id : id);
        else
        {
            people.AddRange((await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(ct))
                .Select(u => UserPrincipalPrefix + u));
            if (await db.Groups.AsNoTracking().Where(g => g.Id == id).Select(g => g.EntraGroupId).FirstOrDefaultAsync(ct) is { Length: > 0 } key)
                people.AddRange(await LinkedPeopleAsync(db, key, ct));
            if (alsoLinkedTo is { Length: > 0 } other)
                people.AddRange(await LinkedPeopleAsync(db, other, ct));
            reach.AddRange(await PrincipalReachAsync(db, type, id, ct));
        }

        foreach (var person in people.Distinct(StringComparer.Ordinal))
            reach.AddRange((await access.PreviewUnblockedAsync(person, ct)).Grants);
        return reach;
    }

    /// <summary>Directory people seen in this directory group.</summary>
    private static async Task<IEnumerable<string>> LinkedPeopleAsync(WilcoDbContext db, string key, CancellationToken ct) =>
        (await db.ExternalPeople.AsNoTracking().Select(p => new { p.Id, p.GroupKeys }).ToListAsync(ct))
        .Where(p => p.GroupKeys.Contains(key, StringComparer.OrdinalIgnoreCase)).Select(p => p.Id);

    /// <summary>
    ///     Permissions a person holds (all their paths, Blocked set aside: acting on a blocked person is acting on all the permissions
    ///     that unblocking them gives back) or that a group gives (its roles, Blocked set aside).
    /// </summary>
    private async Task<IReadOnlyList<AccessGrant>> PrincipalReachAsync(WilcoDbContext db, PrincipalType type, string id, CancellationToken ct)
    {
        if (type == PrincipalType.User)
        {
            var local = await db.Users.AsNoTracking().AnyAsync(u => u.Id == id, ct);
            return (await access.PreviewUnblockedAsync(local ? UserPrincipalPrefix + id : id, ct)).Grants;
        }

        var rows = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id && a.Profile != Profiles.Bloque).ToListAsync(ct);
        return AccessRules.Grants(rows.Select(ToDto), await roles.FunctionsAsync(ct), await ObjectGroupStore.LoadAsync(db, ct));
    }

    /// <summary>
    ///     Action on a person or a group (account edited, password, deletion, members, directory link): only if the caller could have
    ///     given them their permissions. Blocked group deleted or linked elsewhere (<paramref name="withBlockedPeople" />): its people are
    ///     unblocked (or, for <paramref name="linkTo" />, blocked), so their permissions apart from Blocked count too.
    /// </summary>
    private async Task EnsureCoversPrincipalAsync(WilcoDbContext db, AppUser user, PrincipalType type, string id, string action, string entityType,
        string? name, CancellationToken ct, bool withBlockedPeople = true, string? linkTo = null)
    {
        if (CallerGrants is null)
            return;
        var blockedGroup = type == PrincipalType.Group && withBlockedPeople
                           && await db.RoleAssignments.AsNoTracking().AnyAsync(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id && a.Profile == Profiles.Bloque, ct);
        var reach = blockedGroup ? await BlockReachAsync(db, type, id, ct, linkTo) : await PrincipalReachAsync(db, type, id, ct);
        await EnsureWithinAsync(user, reach, true, action, entityType, id, name);
    }

    private async Task<ApiException> CeilingRefusedAsync(AppUser user, string message, string action, string entityType, string entityId, string? name)
    {
        await audit.LogAsync(user, action, entityType, entityId, new AuditContext { EntityName = name, Success = false, Details = message });
        return ApiException.Forbidden(message);
    }
}
