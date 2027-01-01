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
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Groups: creation, editing, members and deletion.</summary>
internal sealed partial class RightsService
{
    public async Task<IReadOnlyList<GroupDto>> GetGroupsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
        var memberships = await db.GroupMembers.AsNoTracking().ToListAsync(ct);
        var labels = await ExternalPeopleService.SourceLabelsAsync(db, ct);
        var people = await ExternalPeopleService.PeopleByKeyAsync(db, ct);
        return groups.Select(g => ToDto(g, memberships) with
        {
            SourceLabel = ExternalPeopleService.GroupSourceLabel(g, labels),
            PeopleCount = g.EntraGroupId is { } key ? people.GetValueOrDefault(key) : 0
        }).ToList();
    }

    public async Task<GroupDto> CreateGroupAsync(GroupUpsertRequest request, AppUser user, CancellationToken ct)
    {
        if (RightsValidator.Group(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Groups.AnyAsync(g => g.Name == request.Name, ct))
            throw ApiException.Conflict(F(Messages.Error_Group_NameExists, request.Name));

        var row = new GroupRow
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = request.Name,
            Description = request.Description.Trim(),
            EntraGroupId = TextRules.NullIfBlank(request.EntraGroupId),
            CreatedAt = time.GetUtcNow()
        };
        db.Groups.Add(row);
        await db.SaveChangesAsync(ct);
        await AuditAsync(user, AuditActions.GroupCreate, AuditEntityTypes.Group, row.Id, row.Name, null);
        return ToDto(row, []);
    }

    public Task<GroupDto> UpdateGroupAsync(string id, GroupUpsertRequest request, AppUser user, CancellationToken ct) =>
        UpdateGroupAsync(id, request, user, null, ct);

    private async Task<GroupDto> UpdateGroupAsync(string id, GroupUpsertRequest request, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        if (RightsValidator.Group(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindGroupAsync(db, id, ct);
        if (await db.Groups.AnyAsync(g => g.Name == request.Name && g.Id != id, ct))
            throw ApiException.Conflict(F(Messages.Error_Group_NameExists, request.Name));

        // Group linked to another directory group (or no longer linked): those who held the admin from the old one lose it, those of the new one receive it.
        var key = TextRules.NullIfBlank(request.EntraGroupId);
        // Linking the group to another directory group is giving its permissions to other people.
        if (!string.Equals(key, row.EntraGroupId, StringComparison.OrdinalIgnoreCase))
            await EnsureCoversPrincipalAsync(db, user, PrincipalType.Group, row.Id, AuditActions.GroupUpdate, AuditEntityTypes.Group, row.Name, ct, linkTo: key);
        var gate = await GateAsync(db, user, approval, state => state.WithGroupLink(row.Id, key),
            Pending(AdminGesture.GroupLink, PrincipalType.Group, row.Id, row.Name, request), ct);
        var gained = gate.Note;
        row.Name = request.Name;
        row.Description = request.Description.Trim();
        row.EntraGroupId = key;
        await db.SaveChangesAsync(ct);
        await AuditGestureAsync(user, gained is not null, AuditActions.GroupUpdate, AuditEntityTypes.Group, row.Id, row.Name,
            AuditDetail.Verbatim($"entra={row.EntraGroupId ?? "-"}") + gained + approval?.Note, CancellationToken.None);
        await NotifyGainsAsync(gate, user, approval);
        return ToDto(row, await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id).ToListAsync(ct));
    }

    public Task<GroupDto> SetMembersAsync(string id, GroupMembersRequest request, AppUser user, CancellationToken ct) =>
        SetMembersAsync(id, request, user, null, ct);

    private async Task<GroupDto> SetMembersAsync(string id, GroupMembersRequest request, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindGroupAsync(db, id, ct);
        var members = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(ct);
        var wanted = GroupMembersRules.Wanted(members, request).ToList();
        var known = await db.Users.Where(u => wanted.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        if (wanted.Except(known).FirstOrDefault() is { } unknown)
            throw ApiException.NotFound(F(Messages.Error_User_NotFound, unknown));
        // Bringing someone in or out is giving them or removing from them the permissions of the group: only those one has (blocked group:
        // the permissions Blocked takes from or gives back to the person).
        var moved = wanted.Except(members).Concat(members.Except(wanted)).ToList();
        if (moved.Count > 0)
        {
            // Blocked group: only the people coming in or out count (their permissions apart from Blocked), not the other members.
            await EnsureCoversPrincipalAsync(db, user, PrincipalType.Group, id, AuditActions.GroupMembers, AuditEntityTypes.Group, row.Name, ct,
                withBlockedPeople: false);
            if (await db.RoleAssignments.AnyAsync(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id && a.Profile == Profiles.Bloque, ct))
                foreach (var person in moved)
                    await EnsureCoversPrincipalAsync(db, user, PrincipalType.User, person, AuditActions.GroupMembers, AuditEntityTypes.Group, row.Name, ct);
        }

        // Removing oneself from a group that gives Admin infra is removing one's own administration permission.
        if (AccountRules.LocalId(user.Id) is { } self && !wanted.Contains(self))
            await EnsureKeepsOwnAdminAsync(db, user, _ => false, id, AuditActions.GroupMembers, AuditEntityTypes.Group, row.Id, row.Name, ct);
        // Entering a blocked group is being blocked: same safeguards as for giving the Blocked role.
        if (await db.RoleAssignments.AnyAsync(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id && a.Profile == Profiles.Bloque, ct))
        {
            var before = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(ct);
            var added = wanted.Except(before).Select(u => UserPrincipalPrefix + u).ToHashSet(StringComparer.Ordinal);
            if (added.Count > 0)
                await EnsureBlockAllowedAsync(db, user, a => added.Contains(a.PrincipalId), AuditActions.GroupMembers, AuditEntityTypes.Group, row.Id, row.Name, ct);
        }

        // Taking someone out of a group that gives them the admin (or bringing them into a blocked group), or bringing them into it: request to
        // another admin.
        var gate = await GateAsync(db, user, approval, state => state.WithMembers(id, wanted),
            Pending(AdminGesture.GroupMembers, PrincipalType.Group, row.Id, row.Name, request with { UserIds = wanted, SeenUserIds = members }), ct);
        var gained = gate.Note;
        // Removal and addition in a single transaction: a request cut between the two never leaves the group empty. Once committed,
        // the audit goes to completion (request token ignored).
        bool gave;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            gave = await db.RoleAssignments.AnyAsync(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id, ct);
            await db.GroupMembers.Where(m => m.GroupId == id).ExecuteDeleteAsync(ct);
            db.GroupMembers.AddRange(wanted.Select(u => new GroupMemberRow { GroupId = id, UserId = u }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Out of a group that gave permissions: they are removed from the person.
        if (gave)
            foreach (var person in members.Except(wanted))
                DropPasskeyScopes(person);
        await AuditGestureAsync(user, gained is not null, AuditActions.GroupMembers, AuditEntityTypes.Group, row.Id, row.Name, AuditDetail.Of(nameof(Messages.Rights_Audit_Members), wanted.Count) + gained + approval?.Note,
            CancellationToken.None);
        await NotifyGainsAsync(gate, user, approval);
        return ToDto(row, wanted.Select(u => new GroupMemberRow { GroupId = id, UserId = u }).ToList());
    }

    public Task DeleteGroupAsync(string id, AppUser user, CancellationToken ct) => DeleteGroupAsync(id, user, null, ct);

    private async Task DeleteGroupAsync(string id, AppUser user, AdminApproval? approval, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindGroupAsync(db, id, ct);
        await EnsureCoversPrincipalAsync(db, user, PrincipalType.Group, id, AuditActions.GroupDelete, AuditEntityTypes.Group, row.Name, ct);
        await EnsureKeepsOwnAdminAsync(db, user, a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id, id, AuditActions.GroupDelete,
            AuditEntityTypes.Group, row.Id, row.Name, ct);
        // Group linked to the directory: "Unlink" (Linked groups) deletes it too.
        var gained = (await GateAsync(db, user, approval, state => state.WithoutGroup(id),
            Pending(row.EntraGroupId is null ? AdminGesture.GroupDelete : AdminGesture.GroupUnlink, PrincipalType.Group, row.Id, row.Name, null), ct)).Note;

        // Read before the deletion takes them away.
        List<string> members;
        bool gave;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            members = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(ct);
            gave = await db.RoleAssignments.Where(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == id).ExecuteDeleteAsync(ct) > 0;
            db.Groups.Remove(row);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        if (gave)
            foreach (var person in members)
                DropPasskeyScopes(person);
        await CloseRevocationsOfAsync(db, PrincipalType.Group, row.Id, user, CancellationToken.None);
        await AuditGestureAsync(user, gained is not null, AuditActions.GroupDelete, AuditEntityTypes.Group, row.Id, row.Name,
            (gained + approval?.Note).TrimStart(';', ' '), CancellationToken.None);
    }
}
