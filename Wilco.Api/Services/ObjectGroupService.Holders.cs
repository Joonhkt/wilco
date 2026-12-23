using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Who holds an object group: roles given on this group (people, groups of people) and active API/MCP keys narrowed to it.</summary>
internal sealed partial class ObjectGroupService
{
    /// <summary>A held object group: by an assignment (role) or by a key (its owner).</summary>
    private sealed record Holding(ObjectHolderKind Kind, string Id, string Name, string? Role, string? Owner, string GroupId);

    /// <summary>
    ///     Assignments on an object group and active keys (neither revoked nor expired) narrowed to groups, with the names of the people,
    ///     groups of people and roles. A revoked or expired key does not hold a group.
    /// </summary>
    private async Task<IReadOnlyList<Holding>> LoadHoldingsAsync(WilcoDbContext db, CancellationToken ct)
    {
        var assignments = await db.RoleAssignments.AsNoTracking().Where(a => a.ScopeType == ScopeType.Group && a.ScopeId != null).ToListAsync(ct);
        var now = time.GetUtcNow();
        var keys = await db.ApiTokens.AsNoTracking().Where(t => t.Perimeter != null && t.RevokedAt == null && t.ExpiresAt > now)
            .Select(t => new { t.Id, t.Name, t.OwnerName, t.OwnerLogin, t.Perimeter }).ToListAsync(ct);
        var holdings = new List<Holding>();
        if (assignments.Count > 0)
        {
            var userIds = assignments.Where(a => a.PrincipalType == PrincipalType.User).Select(a => a.PrincipalId).Distinct().ToList();
            var groupIds = assignments.Where(a => a.PrincipalType == PrincipalType.Group).Select(a => a.PrincipalId).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
            foreach (var person in await db.ExternalPeople.AsNoTracking().Where(p => userIds.Contains(p.Id)).Select(p => new { p.Id, p.DisplayName }).ToListAsync(ct))
                names.TryAdd(person.Id, person.DisplayName);
            var groupNames = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
            var definitions = await roles.GetAsync(ct);
            holdings.AddRange(assignments.Select(a => new Holding(
                a.PrincipalType == PrincipalType.Group ? ObjectHolderKind.PeopleGroup : ObjectHolderKind.Person,
                a.PrincipalId,
                (a.PrincipalType == PrincipalType.Group ? groupNames.GetValueOrDefault(a.PrincipalId) : names.GetValueOrDefault(a.PrincipalId)) is { Length: > 0 } name
                    ? name
                    : a.PrincipalId,
                FunctionCatalog.RoleName(a.Profile, definitions.GetValueOrDefault(a.Profile)?.Name ?? a.Profile),
                null,
                a.ScopeId!)));
        }

        holdings.AddRange(keys.SelectMany(k => ObjectGroupRules.KeyGroups(k.Perimeter).Select(g =>
            new Holding(ObjectHolderKind.Key, k.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), k.Name, null, k.OwnerName ?? k.OwnerLogin, g))));
        return holdings;
    }

    /// <summary>Those who hold one of these groups, by name (people, groups of people, then keys), each once per group.</summary>
    private static IReadOnlyList<ObjectHolderDto> HoldersOf(IReadOnlyList<Holding> holdings, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        IReadOnlySet<string> groupIds) =>
    [
        .. holdings.Where(h => groupIds.Contains(h.GroupId))
            .DistinctBy(h => (h.Kind, h.Id, h.Role, h.GroupId))
            .OrderBy(h => h.Kind).ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(h => new ObjectHolderDto
            {
                Kind = h.Kind, Id = h.Id, Name = h.Name, Role = h.Role, Owner = h.Owner, ViaGroupId = h.GroupId,
                ViaGroupName = groups.GetValueOrDefault(h.GroupId)?.Name ?? h.GroupId
            })
    ];
}
