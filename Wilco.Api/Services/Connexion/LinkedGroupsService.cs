using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     Linked groups: a group from a provider or the directory, searched by name, becomes a wilco
///     group that carries a role on a scope; with several groups, the rights add up. "Test an account" (⑯): what a
///     person would get at sign-in, read from the directory or from Entra ID (Graph) before their first visit.
/// </summary>
public interface ILinkedGroupsService
{
    Task<IReadOnlyList<LinkedGroupDto>> ListAsync(CancellationToken ct);

    /// <summary>Groups whose name starts with <paramref name="text" />: Entra ID (Graph), directory, and those already seen at a sign-in.</summary>
    Task<IReadOnlyList<ExternalGroupDto>> SearchAsync(string text, CancellationToken ct);

    Task<LinkedGroupDto> LinkAsync(LinkGroupRequest request, AppUser user, CancellationToken ct);

    /// <summary>Changes the role and scope of a linked group (its other assignments are replaced).</summary>
    Task<LinkedGroupDto> UpdateAsync(string groupId, LinkGroupRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "What it changes" before <see cref="UpdateAsync" />: each person who already came through the
    ///     group (and each local member account), their effective rights before and after, summarized by <see cref="LinkedGroupChangeRules" />.
    ///     Read-only: nothing is changed or traced.
    /// </summary>
    Task<LinkedGroupChangeDto> PreviewChangeAsync(string groupId, LinkGroupRequest request, CancellationToken ct);

    /// <summary>
    ///     "What it changes" before <see cref="LinkAsync" />: each person who already came with this group, their effective rights before (direct
    ///     rights, other groups, Blocked which takes precedence) and after the role is added. Read-only.
    /// </summary>
    Task<LinkedGroupChangeDto> PreviewLinkAsync(LinkGroupRequest request, CancellationToken ct);

    Task<AccountPreviewDto> PreviewAsync(AccountPreviewRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Members of each linked Entra ID group, counted in Microsoft Graph (nested groups included, as at sign-in); read-only,
    ///     kept for a short time. Other sources: <see cref="DirectoryMembersState.NotReadable" />.
    /// </summary>
    Task<IReadOnlyList<LinkedGroupDirectoryCountDto>> DirectoryCountsAsync(CancellationToken ct);

    /// <summary>"See members": each member (name, mail), whether they already came, and the roles they get. Read-only.</summary>
    Task<LinkedGroupMembersDto> DirectoryMembersAsync(string groupId, CancellationToken ct);

    /// <summary>"Refresh" a linked Entra ID group: its members re-read right away (re-read of linked groups, a single group).</summary>
    Task<LinkedGroupRefreshDto> RefreshAsync(string groupId, AppUser user, CancellationToken ct);
}

internal sealed class LinkedGroupsService(
    IDbContextFactory<WilcoDbContext> contexts,
    IRightsService rights,
    IAccessResolver access,
    IRoleCatalog roles,
    ISignInSecrets secrets,
    IDirectoryClient directory,
    GraphClient graph,
    IAuditService audit,
    TimeProvider time,
    ILogger<LinkedGroupsService> logger,
    IProxmoxIdentityTrigger? identities = null,
    ILinkedGroupSync? sync = null,
    IEntraGroupMembers? groupPeople = null) : ILinkedGroupsService
{
    public Task<LinkedGroupRefreshDto> RefreshAsync(string groupId, AppUser user, CancellationToken ct) =>
        sync is null ? throw ApiException.InvalidState(Messages.Rights_LinkedRefresh_Error_NotEntra) : sync.RefreshAsync(groupId, user, ct);

    public async Task<IReadOnlyList<LinkedGroupDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).OrderBy(g => g.Name).ToListAsync(ct);
        var ids = groups.Select(g => g.Id).ToList();
        var assignments = await db.RoleAssignments.AsNoTracking().Where(a => a.PrincipalType == PrincipalType.Group && ids.Contains(a.PrincipalId))
            .OrderBy(a => a.Id).ToListAsync(ct);
        var labels = await ExternalPeopleService.SourceLabelsAsync(db, ct);
        var counts = await ExternalPeopleService.PeopleByKeyAsync(db, ct);
        var members = await db.GroupMembers.AsNoTracking().Where(m => ids.Contains(m.GroupId)).GroupBy(m => m.GroupId)
            .Select(m => new { m.Key, Count = m.Count() }).ToDictionaryAsync(m => m.Key, m => m.Count, StringComparer.Ordinal, ct);
        return groups.Select(g => new LinkedGroupDto
        {
            GroupId = g.Id,
            Name = g.Name,
            Key = g.EntraGroupId!,
            Source = g.Source ?? SignInRules.SourceOfKey(g.EntraGroupId!) ?? SignInRules.ConfigurationProviderId,
            SourceLabel = ExternalPeopleService.GroupSourceLabel(g, labels),
            Assignments = assignments.Where(a => a.PrincipalId == g.Id).Select(RightsService.ToDto).ToList(),
            PeopleCount = counts.GetValueOrDefault(g.EntraGroupId!),
            MemberCount = members.GetValueOrDefault(g.Id)
        }).ToList();
    }

    public async Task<IReadOnlyList<ExternalGroupDto>> SearchAsync(string text, CancellationToken ct)
    {
        var query = (text ?? "").Trim();
        if (query.Length is 0 or > 100)
            return [];
        var found = new List<ExternalGroupDto>();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var labels = await ExternalPeopleService.SourceLabelsAsync(db, ct);
        var counts = await ExternalPeopleService.PeopleByKeyAsync(db, ct);
        var linked = await ExternalPeopleService.LinkedKeysAsync(db, ct);

        foreach (var provider in (await secrets.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra))
        {
            try
            {
                found.AddRange((await graph.SearchGroupsAsync(provider, query, ct)).Select(g => Group(SignInRules.GroupKey(provider.Kind, provider.Id, g.Id), g.Name, provider.Id,
                    provider.SourceLabel, counts, linked)));
            }
            catch (Exception ex) when (ex is GraphPermissionException or OidcTokenException or OidcUnavailableException or HttpRequestException)
            {
                logger.LogInformation("Groupes Entra ID non cherchés dans Graph ({Provider}) : {Error}", provider.Id, ex.Message);
            }
        }

        if (await secrets.DirectoryAsync(ct) is { } config)
        {
            try
            {
                found.AddRange((await directory.SearchGroupsAsync(config, query, ct)).Select(g => Group(g.Key, g.Name, SignInRules.DirectorySource,
                    labels[SignInRules.DirectorySource], counts, linked)));
            }
            catch (DirectoryUnavailableException ex)
            {
                logger.LogInformation("Groupes de l'annuaire non cherchés : {Error}", ex.Message);
            }
        }

        // Groups already seen at a sign-in (Keycloak, Authentik…: the name as it arrives in the token).
        var people = await db.ExternalPeople.AsNoTracking().Select(p => new { p.Source, p.GroupKeys, p.GroupNames }).ToListAsync(ct);
        foreach (var person in people)
        {
            for (var i = 0; i < person.GroupKeys.Count && i < person.GroupNames.Count; i++)
            {
                if (person.GroupNames[i].StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
                    found.Add(Group(person.GroupKeys[i], person.GroupNames[i], person.Source, labels.GetValueOrDefault(person.Source) ?? person.Source, counts, linked));
            }
        }

        return found.DistinctBy(g => g.Key, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Take(30).ToList();
    }

    public async Task<LinkedGroupDto> LinkAsync(LinkGroupRequest request, AppUser user, CancellationToken ct)
    {
        var key = Validate(request);
        string groupId;
        GroupRow? created = null;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var existing = (await db.Groups.Where(g => g.EntraGroupId != null).ToListAsync(ct))
                .FirstOrDefault(g => string.Equals(g.EntraGroupId, key, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                var name = await FreeNameAsync(db, request.Name.Trim(), request.Source, ct);
                existing = created = new GroupRow
                {
                    Id = Guid.NewGuid().ToString("N"), Name = name, Description = "", EntraGroupId = key, Source = TextRules.NullIfBlank(request.Source),
                    CreatedAt = time.GetUtcNow()
                };
                db.Groups.Add(existing);
                await db.SaveChangesAsync(ct);
                // Cached rights re-read: without this, the Blocked safeguards did not see the new group (blocking oneself got through).
                access.Invalidate();
            }

            groupId = existing.Id;
        }

        // All at once or nothing: the group must exist for the role safeguards (Blocked seen through effective rights); if the role is refused,
        // the group created for it is removed, nothing remains.
        try
        {
            await rights.GrantAsync(Assignment(groupId, request), user, ct);
        }
        // Blocked that would take admin away from someone: the request waits for another admin, the group stays for it.
        catch (Exception ex) when (created is not null && ex is not ApiException { Code: ApiErrorCodes.AdminConfirmationPending })
        {
            await using (var db = await contexts.CreateDbContextAsync(CancellationToken.None))
                await db.Groups.Where(g => g.Id == created.Id).ExecuteDeleteAsync(CancellationToken.None);
            access.Invalidate();
            throw;
        }

        if (created is not null)
            await audit.LogAsync(user, AuditActions.GroupCreate, AuditEntityTypes.Group, created.Id,
                new AuditContext { EntityName = created.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Linked_Group), key) });
        // The rights are granted: the people of the group receive their Proxmox identity (background, one pass at a time); its members who
        // already came are re-read in Entra ID without waiting for them to sign in again.
        identities?.Trigger(user.Email);
        sync?.Trigger();
        return (await ListAsync(ct)).First(g => g.GroupId == groupId);
    }

    public async Task<LinkedGroupDto> UpdateAsync(string groupId, LinkGroupRequest request, AppUser user, CancellationToken ct)
    {
        List<RoleAssignmentRow> current;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            _ = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.EntraGroupId != null, ct)
                ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Group_NotFound, groupId));
            current = await db.RoleAssignments.AsNoTracking().Where(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == groupId).ToListAsync(ct);
        }

        // The window only announced the roles it showed: another one given since then is not removed unseen.
        if (request.SeenAssignmentIds is { } seen && current.Any(a => !seen.Contains(a.Id)))
            throw ApiException.Conflict(Messages.Connexion_Error_GroupRolesChanged);
        var wanted = Assignment(groupId, request);
        var scopeId = wanted.ScopeType is ScopeType.All or ScopeType.Labo ? null : wanted.ScopeId?.Trim();
        var kept = current.FirstOrDefault(a => a.Profile == wanted.Profile && a.ScopeType == wanted.ScopeType && a.ScopeId == scopeId);
        // The new right first, then the old ones removed: never a moment without rights.
        if (kept is null)
            await rights.GrantAsync(wanted, user, ct);
        AdminRevocationDto? waiting = null;
        foreach (var old in current.Where(a => !ReferenceEquals(a, kept)))
            waiting = (await rights.RevokeAsync(old.Id, user, ct)).Request ?? waiting;
        identities?.Trigger(user.Email);
        // Role that takes the admin away: it stays until another admin confirms, and the change says so.
        if (waiting is not null)
            throw ApiException.AdminConfirmationPending(string.Format(CultureInfo.CurrentCulture, Messages.Rights_Gesture_Pending, waiting.LoserNames), waiting.Id);
        return (await ListAsync(ct)).First(g => g.GroupId == groupId);
    }

    public async Task<LinkedGroupChangeDto> PreviewChangeAsync(string groupId, LinkGroupRequest request, CancellationToken ct)
    {
        var wanted = await ValidAssignmentAsync(groupId, request, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.EntraGroupId != null, ct)
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Group_NotFound, groupId));
        return await PreviewAsync(db, groupId, group.EntraGroupId!, wanted, false, ct);
    }

    public async Task<LinkedGroupChangeDto> PreviewLinkAsync(LinkGroupRequest request, CancellationToken ct)
    {
        var key = Validate(request);
        // Group already known (linked then emptied, or linked to another role): the role is added to its assignments, as when saving.
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groupId = (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).Select(g => new { g.Id, g.EntraGroupId }).ToListAsync(ct))
            .FirstOrDefault(g => string.Equals(g.EntraGroupId, key, StringComparison.OrdinalIgnoreCase))?.Id ?? "a-relier";
        var wanted = await ValidAssignmentAsync(groupId, request, ct);
        return await PreviewAsync(db, groupId, key, wanted, true, ct);
    }

    /// <summary>Requested assignment, validated as when saving (known role, scope allowed by its permissions).</summary>
    private async Task<AssignmentRequest> ValidAssignmentAsync(string groupId, LinkGroupRequest request, CancellationToken ct)
    {
        var wanted = Assignment(groupId, request);
        if (RightsValidator.Assignment(wanted) is { } error)
            throw ApiException.Validation(error);
        var role = (await roles.GetAsync(ct)).GetValueOrDefault(wanted.Profile)
                   ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_NotFound, wanted.Profile));
        if (RightsValidator.Assignment(wanted, role.Functions, role.Name) is { } scopeError)
            throw ApiException.Validation(scopeError);
        return wanted;
    }

    /// <summary>
    ///     The people who already came with the group <paramref name="key" /> (and the local member accounts), before → after (same computation as
    ///     sign-in and "Test an account"). <paramref name="added" />: the role is added (group to link) instead of replacing its own.
    /// </summary>
    private async Task<LinkedGroupChangeDto> PreviewAsync(WilcoDbContext db, string groupId, string key, AssignmentRequest wanted, bool added, CancellationToken ct)
    {
        var labels = await ExternalPeopleService.SourceLabelsAsync(db, ct);
        var people = (await db.ExternalPeople.AsNoTracking().OrderBy(p => p.DisplayName).ToListAsync(ct))
            .Where(p => p.GroupKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            .Select(p => (Principal: p.Id, Name: p.DisplayName, p.Login, Source: labels.GetValueOrDefault(p.Source) ?? p.Source, Local: false))
            .ToList();
        var memberIds = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId).Select(m => m.UserId).ToListAsync(ct);
        people.AddRange((await db.Users.AsNoTracking().Where(u => memberIds.Contains(u.Id)).OrderBy(u => u.DisplayName).ToListAsync(ct))
            .Select(u => (Principal: RightsService.UserPrincipalPrefix + u.Id, Name: u.DisplayName, u.Login, Source: "", Local: true)));
        var datacenters = (await db.Endpoints.AsNoTracking().Where(e => e.Kind == EndpointKind.Pve).OrderBy(e => e.Name).Select(e => new { e.Id, e.Name }).ToListAsync(ct))
            .Select(d => new AccessPlace(ScopeType.Datacenter, d.Id, d.Name, d.Id)).ToList();
        var clients = await db.Clients.AsNoTracking().Select(c => new { c.Code, c.DatacenterId }).ToDictionaryAsync(c => c.Code, c => c.DatacenterId, StringComparer.Ordinal, ct);

        var change = new GroupAssignmentsChange(groupId, [new AssignmentDto
        {
            PrincipalType = PrincipalType.Group, PrincipalId = groupId, Profile = wanted.Profile, ScopeType = wanted.ScopeType,
            ScopeId = wanted.ScopeType is ScopeType.All or ScopeType.Labo ? null : wanted.ScopeId?.Trim(), ScopeLabel = wanted.ScopeLabel
        }], added);
        var result = new List<LinkedGroupChangePersonDto>();
        foreach (var person in people.DistinctBy(p => p.Principal, StringComparer.Ordinal))
        {
            var before = await access.PreviewAsync(person.Principal, ct);
            var after = await access.PreviewChangeAsync(person.Principal, change, ct);
            var (kind, changedRoles, places) = LinkedGroupChangeRules.Compare(before, after, datacenters, clients);
            result.Add(new LinkedGroupChangePersonDto
            {
                PrincipalId = person.Principal, DisplayName = person.Name, Login = person.Login, SourceLabel = person.Source, Local = person.Local, Kind = kind, Roles = changedRoles,
                Places = places
            });
        }

        return new LinkedGroupChangeDto { People = result };
    }

    public async Task<AccountPreviewDto> PreviewAsync(AccountPreviewRequest request, AppUser user, CancellationToken ct)
    {
        if (SignInValidator.PreviewLogin(request.Login) is { } error)
            throw ApiException.Validation(error);
        var login = request.Login.Trim();
        string? problem = null;
        var graphMissing = false;
        (string Principal, string Name, string Source, IReadOnlyList<(string Key, string Name)> Groups)? found = null;

        if (await secrets.DirectoryAsync(ct) is { } config)
        {
            try
            {
                if (await directory.FindAsync(config, login, ct) is { } person)
                    found = (person.PrincipalId, person.DisplayName, SignInRules.SourceLabel(null, null), person.Groups);
            }
            catch (DirectoryUnavailableException ex)
            {
                problem = ex.Message;
            }
        }

        if (found is null && login.Contains('@', StringComparison.Ordinal))
        {
            foreach (var provider in (await secrets.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra))
            {
                try
                {
                    if (await graph.FindUserAsync(provider, login, ct) is not { } entraUser)
                        continue;
                    var groups = await graph.UserGroupsAsync(provider, entraUser.Id, ct);
                    found = (SignInRules.OpenIdPrincipal(provider.Kind, provider.Id, entraUser.Id, entraUser.Id), entraUser.DisplayName, provider.SourceLabel,
                        groups.Select(g => (SignInRules.GroupKey(provider.Kind, provider.Id, g.Id), g.Name)).ToList());
                    break;
                }
                catch (GraphPermissionException)
                {
                    graphMissing = true;
                    problem = Messages.Connexion_Preview_GraphMissing;
                }
                catch (Exception ex) when (ex is OidcTokenException or OidcUnavailableException or HttpRequestException)
                {
                    problem = string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Error_Unavailable, provider.SourceLabel);
                }
            }
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var known = found is { } f
            ? await db.ExternalPeople.AsNoTracking().FirstOrDefaultAsync(p => p.Id == f.Principal, ct)
            : (await db.ExternalPeople.AsNoTracking().ToListAsync(ct)).FirstOrDefault(p =>
                string.Equals(p.Login, login, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Email, login, StringComparison.OrdinalIgnoreCase));
        if (found is null && known is not null)
        {
            var labels = await ExternalPeopleService.SourceLabelsAsync(db, ct);
            found = (known.Id, known.DisplayName, labels.GetValueOrDefault(known.Source) ?? known.Source,
                known.GroupKeys.Select((k, i) => (k, i < known.GroupNames.Count ? known.GroupNames[i] : k)).ToList());
        }

        // Local account of the Permissions page (identifier or address): its direct rights and those of its groups; never the emergency account.
        var local = found is null
            ? (await db.Users.AsNoTracking().Where(u => !u.BreakGlass).ToListAsync(ct)).FirstOrDefault(u =>
                string.Equals(u.Login, login, StringComparison.OrdinalIgnoreCase) || string.Equals(u.Email, login, StringComparison.OrdinalIgnoreCase))
            : null;
        await audit.LogAsync(user, AuditActions.AccountPreview, AuditEntityTypes.User, found?.Principal ?? (local is null ? login : RightsService.UserPrincipalPrefix + local.Id),
            new AuditContext
            {
                EntityName = found?.Name ?? local?.DisplayName ?? login, Success = found is not null || local is not null,
                Detail = AuditDetail.Of(found is null && local is null ? nameof(Messages.AuditText_Linked_TestNotFound)
                    : local is null ? nameof(Messages.AuditText_Linked_Test) : nameof(Messages.AuditText_Linked_TestLocal), login)
            });
        if (local is not null)
        {
            var groups = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == local.Id)
                .Join(db.Groups.AsNoTracking(), m => m.GroupId, g => g.Id, (_, g) => g).OrderBy(g => g.Name).ToListAsync(ct);
            var ids = groups.Select(g => g.Id).ToList();
            var own = await db.RoleAssignments.AsNoTracking()
                .Where(a => (a.PrincipalType == PrincipalType.Group && ids.Contains(a.PrincipalId)) || (a.PrincipalType == PrincipalType.User && a.PrincipalId == local.Id))
                .OrderBy(a => a.Id).ToListAsync(ct);
            return await PreviewOfAsync(local.DisplayName, Messages.Connexion_Preview_LocalSource, true, [.. groups.Select(g => g.Name)], own, groups, null, ct);
        }

        if (found is not { } result)
            return new AccountPreviewDto { Problem = problem ?? Messages.Connexion_Preview_NotFound, GraphMissing = graphMissing };

        var keys = result.Groups.Select(g => g.Key.ToLowerInvariant()).ToList();
        var linkedGroups = (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).ToListAsync(ct))
            .Where(g => keys.Contains(g.EntraGroupId!.ToLowerInvariant())).ToList();
        var groupIds = linkedGroups.Select(g => g.Id).ToList();
        var rows = await db.RoleAssignments.AsNoTracking()
            .Where(a => (a.PrincipalType == PrincipalType.Group && groupIds.Contains(a.PrincipalId)) || (a.PrincipalType == PrincipalType.User && a.PrincipalId == result.Principal))
            .OrderBy(a => a.Id).ToListAsync(ct);
        return await PreviewOfAsync(result.Name, result.Source, known is not null,
            result.Groups.Select(g => g.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList(), rows, linkedGroups, problem, ct);
    }

    /// <summary>Rights that these assignments would give (direct and from these groups), Blocked included: the result of "Test an account".</summary>
    private async Task<AccountPreviewDto> PreviewOfAsync(string name, string source, bool alreadyCame, IReadOnlyList<string> groupNames,
        IReadOnlyList<RoleAssignmentRow> rows, IReadOnlyList<GroupRow> linkedGroups, string? problem, CancellationToken ct)
    {
        var definitions = await roles.GetAsync(ct);
        var assignments = rows.Select(RightsService.ToDto).ToList();
        var grants = AccessRules.Grants(assignments, definitions.ToDictionary(r => r.Key, r => r.Value.Functions, StringComparer.Ordinal),
            await AccessResolver.ObjectGroupsOfAsync(contexts, assignments, ct));
        return new AccountPreviewDto
        {
            Found = true,
            DisplayName = name,
            SourceLabel = source,
            AlreadyCame = alreadyCame,
            Groups = groupNames,
            Grants = rows.Select(a => new AccountPreviewGrantDto(a.Profile, FunctionCatalog.RoleName(a.Profile, definitions.GetValueOrDefault(a.Profile)?.Name ?? a.Profile), a.ScopeType, a.ScopeId, a.ScopeLabel,
                a.PrincipalType == PrincipalType.Group ? linkedGroups.FirstOrDefault(g => g.Id == a.PrincipalId)?.Name ?? "" : "")).ToList(),
            Spaces = AccessRules.SpacesOf(grants),
            Blocked = AccessRules.IsBlocked(assignments),
            Problem = problem
        };
    }

    public async Task<IReadOnlyList<LinkedGroupDirectoryCountDto>> DirectoryCountsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).OrderBy(g => g.Name).ToListAsync(ct);
        var providers = (await secrets.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra).ToList();
        var result = new List<LinkedGroupDirectoryCountDto>();
        foreach (var group in groups)
        {
            var (state, count, consent) = await ReadEntraAsync(group, providers, (provider, id) => graph.GroupMemberCountAsync(provider, id, ct));
            result.Add(new LinkedGroupDirectoryCountDto { GroupId = group.Id, State = state, Count = count, ConsentUrl = consent });
        }

        return result;
    }

    public async Task<LinkedGroupMembersDto> DirectoryMembersAsync(string groupId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.EntraGroupId != null, ct)
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Group_NotFound, groupId));
        var key = group.EntraGroupId!;
        var providers = (await secrets.ProvidersAsync(ct)).Where(p => p.Kind == SignInProviderKind.Entra).ToList();
        var (state, directoryPeople, consent) = await ReadEntraAsync(group, providers, (provider, id) => (groupPeople ?? graph).GroupPeopleAsync(provider, id, ct));

        // All the people of the group: those of the directory, and those who already came with it (even if the directory is unreadable).
        var fromDirectory = (directoryPeople ?? []).Select(p => (Principal: p.Id.ToLowerInvariant(), Name: p.DisplayName, Email: p.Mail ?? p.UserPrincipalName)).ToList();
        var principals = fromDirectory.Select(p => p.Principal).ToHashSet(StringComparer.Ordinal);
        var known = (await db.ExternalPeople.AsNoTracking().ToListAsync(ct))
            .Where(p => principals.Contains(p.Id) || p.GroupKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(p => p.Id, StringComparer.Ordinal);
        var everyone = fromDirectory
            .Concat(known.Values.Where(p => !principals.Contains(p.Id)).Select(p => (Principal: p.Id, Name: p.DisplayName, Email: p.Email ?? p.Login)))
            .ToList();
        var ids = everyone.Select(p => p.Principal).ToHashSet(StringComparer.Ordinal);
        var linked = await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).Select(g => new { g.Id, Key = g.EntraGroupId! }).ToListAsync(ct);
        var rows = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.PrincipalType == PrincipalType.Group || (a.PrincipalType == PrincipalType.User && ids.Contains(a.PrincipalId)))
            .OrderBy(a => a.Id).ToListAsync(ct);
        var definitions = await roles.GetAsync(ct);
        string RoleName(string profile) => FunctionCatalog.RoleName(profile, definitions.GetValueOrDefault(profile)?.Name ?? profile);
        // Group that would make admin a person who is not: held back until their access request is accepted (sign-in as well as re-read).
        var before = await AdminGrantNotifier.ReadAsync(db, await roles.FunctionsAsync(ct), ct);
        var lowered = key.Trim().ToLowerInvariant();
        var groupRoles = rows.Where(a => a.PrincipalType == PrincipalType.Group && a.PrincipalId == groupId).Select(a => RoleName(a.Profile)).Distinct(StringComparer.Ordinal).ToList();
        var result = new List<LinkedGroupMemberDto>();
        foreach (var person in everyone.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            // What each one gets: this group (unless held back), their other linked groups seen at their sign-in, their direct rights (the
            // "Test an account" computation); their page says the same.
            var row = known.GetValueOrDefault(person.Principal);
            var keys = row?.GroupKeys ?? [];
            var held = !keys.Contains(lowered, StringComparer.OrdinalIgnoreCase)
                       && AccessRequestRules.HeldKeys(before, person.Principal, person.Name, keys, [.. keys, lowered]).Count > 0;
            var groupIds = linked.Where(l => l.Id == groupId && !held || keys.Contains(l.Key, StringComparer.OrdinalIgnoreCase)).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
            var own = rows.Where(a => a.PrincipalType == PrincipalType.Group ? groupIds.Contains(a.PrincipalId) : a.PrincipalId == person.Principal)
                .Select(RightsService.ToDto).ToList();
            result.Add(new LinkedGroupMemberDto
            {
                DisplayName = person.Name,
                Email = person.Email,
                SignedIn = row is not null,
                LastSignInAt = row?.LastLoginAt,
                InDirectory = principals.Contains(person.Principal),
                Roles = own.Select(a => RoleName(a.Profile)).Distinct(StringComparer.Ordinal).ToList(),
                AwaitingRoles = held ? groupRoles : [],
                Blocked = AccessRules.IsBlocked(own)
            });
        }

        return new LinkedGroupMembersDto { GroupId = groupId, State = state, Members = result, ConsentUrl = consent };
    }

    /// <summary>
    ///     Graph read of a linked Entra group: its provider first (the one that supplied it), then the others. Permission refused: the state
    ///     says so with the link to the application's permissions; no member data is written to the logs.
    /// </summary>
    private async Task<(DirectoryMembersState State, T? Value, string? ConsentUrl)> ReadEntraAsync<T>(GroupRow group, IReadOnlyList<OidcProvider> providers,
        Func<OidcProvider, string, Task<T>> read)
    {
        var key = group.EntraGroupId!;
        if (SignInRules.SourceOfKey(key) is not null || providers.Count == 0)
            return (DirectoryMembersState.NotReadable, default, null);
        var state = DirectoryMembersState.Unavailable;
        string? consent = null;
        foreach (var provider in providers.OrderBy(p => p.Id == group.Source ? 0 : 1))
        {
            try
            {
                return (DirectoryMembersState.Read, await read(provider, key), null);
            }
            catch (GraphPermissionException)
            {
                state = DirectoryMembersState.PermissionMissing;
                consent = SignInRules.GraphConsentUrl(provider.ClientId);
            }
            catch (Exception ex) when (ex is OidcTokenException or OidcUnavailableException or HttpRequestException or TaskCanceledException)
            {
                logger.LogInformation("Membres d'un groupe Entra ID non lus ({Provider}) : {Error}", provider.Id, ex.GetType().Name);
            }
        }

        return (state, default, consent);
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Length of a group's "source" column.</summary>
    private const int MaxSource = 40;

    private static string Validate(LinkGroupRequest request)
    {
        var key = (request.Key ?? "").Trim();
        if (key.Length is 0 or > 400)
            throw ApiException.Validation(Messages.Connexion_Validation_GroupKey);
        // Groups' "source" column: refuse here, before the database (otherwise 500).
        if (request.Source?.Length > MaxSource)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Validation_SourceTooLong, MaxSource));
        if (RightsValidator.GroupName(request.Name?.Trim()) is { } nameError)
            throw ApiException.Validation(nameError);
        // Team group: never a portal role (those are only linked to the client directory).
        if (ClientDirectoryGroupRules.Refusal(GroupDirectory.Staff, request.Profile) != GroupLinkRefusal.None)
            throw ApiException.Validation(Messages.Error_ClientGroup_PortalRoleOnStaff);
        return key;
    }

    private static AssignmentRequest Assignment(string groupId, LinkGroupRequest request) => new()
    {
        PrincipalType = PrincipalType.Group, PrincipalId = groupId, Profile = request.Profile, ScopeType = request.ScopeType, ScopeId = request.ScopeId,
        ScopeLabel = request.ScopeLabel
    };

    /// <summary>Free name (unique in the Permissions page): "Support", otherwise "Support (AD)", "Support (2)"…</summary>
    private static async Task<string> FreeNameAsync(WilcoDbContext db, string name, string? source, CancellationToken ct)
    {
        var taken = (await db.Groups.AsNoTracking().Select(g => g.Name).ToListAsync(ct)).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(name))
            return name;
        var tag = source == SignInRules.DirectorySource ? "AD" : "OpenID";
        var candidate = Fit(name, $" ({tag})");
        for (var i = 2; taken.Contains(candidate); i++)
            candidate = Fit(name, $" ({i})");
        return candidate;
    }

    private static string Fit(string name, string suffix) => (name.Length + suffix.Length <= 60 ? name : name[..(60 - suffix.Length)]) + suffix;

    private static ExternalGroupDto Group(string key, string name, string source, string label, IReadOnlyDictionary<string, int> counts,
        IReadOnlyDictionary<string, string> linked) => new()
    {
        Key = key, Name = name, Source = source, SourceLabel = label, PeopleCount = counts.GetValueOrDefault(key), LinkedGroupId = linked.GetValueOrDefault(key)
    };
}
