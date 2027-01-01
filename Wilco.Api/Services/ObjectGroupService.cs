using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Object groups (Permissions › Objects): list, creation, modification (loops refused in the transaction), deletion (refused
///     if given, otherwise removed from its parents in the same transaction), "What it changes", "Where is it used?" and search of objects
///     in the inventory. Each write recomputes the rights right away (<see cref="IAccessResolver.Invalidate" />).
/// </summary>
public interface IObjectGroupService
{
    /// <summary>Saved groups and default groups, by name (without "not found": see <see cref="GetAsync" />).</summary>
    Task<IReadOnlyList<ObjectGroupDto>> GetAllAsync(CancellationToken ct);

    /// <summary>A group, its objects marked "not found" when the inventory no longer knows them.</summary>
    Task<ObjectGroupDto> GetAsync(string id, CancellationToken ct);

    Task<ObjectGroupDto> CreateAsync(ObjectGroupUpsertRequest request, AppUser user, CancellationToken ct);

    Task<ObjectGroupDto> UpdateAsync(string id, ObjectGroupUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>"What it changes" before saving (<paramref name="id" /> null: creation).</summary>
    Task<ObjectGroupChangeDto> PreviewChangeAsync(string? id, ObjectGroupUpsertRequest request, CancellationToken ct);

    /// <summary>Before deleting: named refusal, or parents and losses.</summary>
    Task<ObjectGroupDeletePreviewDto> PreviewDeleteAsync(string id, CancellationToken ct);

    /// <summary>Deletes the group and removes it from its parents (same transaction); refused if it is given or a default one.</summary>
    Task<ObjectGroupDeletePreviewDto> DeleteAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>"Where is it used?": groups (with their chain), people, groups of people and keys that reach it.</summary>
    Task<ObjectUsageDto> UsageAsync(ObjectMemberType type, string id, CancellationToken ct);

    /// <summary>"Given to" column: for each group, those who hold it itself (not through a parent), in one read.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>> GivenAsync(CancellationToken ct);

    /// <summary>Inventory objects by name and by nature (ISO and networks: only if that nature is requested, they are read from Proxmox).</summary>
    Task<IReadOnlyList<ObjectSearchResultDto>> SearchAsync(string? query, ObjectMemberType? type, string? datacenterId, bool fresh, CancellationToken ct);
}

internal sealed partial class ObjectGroupService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAccessResolver access,
    IRoleCatalog roles,
    IAuditService audit,
    IObjectInventory objects,
    IPbsService pbs,
    ISettingsService settings,
    TimeProvider time,
    IAccessContext? callers = null) : IObjectGroupService
{
    public async Task<IReadOnlyList<ObjectGroupDto>> GetAllAsync(CancellationToken ct)
    {
        var groups = await ObjectGroupStore.LoadAsync(contexts, ct);
        // A member deleted in Proxmox is "not found" in the list and in "What can access", as in the editor.
        var missing = await objects.MissingAsync([.. groups.Values.SelectMany(g => g.Members)], groups, ct);
        return [.. groups.Values.OrderBy(g => g.BuiltIn ? 0 : 1).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => WithLabels(g, groups))
            .Select(g => g with { Members = [.. g.Members.Select(m => missing.Contains((m.Type, m.Id)) ? m with { NotFound = true } : m)] })];
    }

    public async Task<ObjectGroupDto> GetAsync(string id, CancellationToken ct)
    {
        var groups = await ObjectGroupStore.LoadAsync(contexts, ct);
        var group = groups.GetValueOrDefault(id) ?? throw ApiException.NotFound(F(Messages.ObjectGroups_Error_NotFound, id));
        group = WithLabels(group, groups);
        var missing = await objects.MissingAsync(group.Members, groups, ct);
        return group with { Members = [.. group.Members.Select(m => missing.Contains((m.Type, m.Id)) ? m with { NotFound = true } : m)] };
    }

    public Task<ObjectGroupDto> CreateAsync(ObjectGroupUpsertRequest request, AppUser user, CancellationToken ct) => SaveAsync(null, request, user, ct);

    public Task<ObjectGroupDto> UpdateAsync(string id, ObjectGroupUpsertRequest request, AppUser user, CancellationToken ct) => SaveAsync(id, request, user, ct);

    public async Task<ObjectGroupChangeDto> PreviewChangeAsync(string? id, ObjectGroupUpsertRequest request, CancellationToken ct)
    {
        if (RightsValidator.ObjectGroup(request) is { } error)
            throw ApiException.Validation(error);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var edited = Edited(id ?? "", request, groups);
        var (added, removed) = ObjectGroupRules.Changes(groups, edited);
        IReadOnlyList<ObjectHolderDto> holders = id is null ? [] : HoldersOf(await LoadHoldingsAsync(db, ct), groups, WithAncestors(groups, id));
        return new ObjectGroupChangeDto { Added = added, Removed = removed, Holders = holders };
    }

    /// <summary>
    ///     Creation or modification, under the group lock and in a transaction: free name, quoted groups and datacenters known, no
    ///     loop (read again in the transaction: two simultaneous modifications never close it together), assignment labels followed.
    /// </summary>
    private async Task<ObjectGroupDto> SaveAsync(string? id, ObjectGroupUpsertRequest request, AppUser user, CancellationToken ct)
    {
        var action = id is null ? AuditActions.ObjectGroupCreate : AuditActions.ObjectGroupUpdate;
        if (RightsValidator.ObjectGroup(request) is { } error)
            throw ApiException.Validation(error);
        if (id is not null && ObjectGroupRules.BuiltInDatacenter(id) is not null)
            throw await RefusedAsync(user, action, id, null, F(Messages.ObjectGroups_Error_BuiltIn, id));

        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var row = id is null ? null : await db.ObjectGroups.FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw ApiException.NotFound(F(Messages.ObjectGroups_Error_NotFound, id));
        var name = request.Name;
        if (groups.Values.Any(g => g.Id != id && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw ApiException.Conflict(F(Messages.ObjectGroups_Error_NameTaken, name));
        var edited = Edited(row?.Id ?? Guid.NewGuid().ToString("N"), request, groups);
        if (await UnknownReferenceAsync(db, edited, groups, ct) is { } unknown)
            throw ApiException.Validation(unknown);
        if (ObjectGroupRules.FindCycle(groups, edited) is { } cycle)
            throw await RefusedAsync(user, action, edited.Id, row?.Name ?? name, CycleMessage(cycle, groups, edited));
        await EnsureWithinCallerAsync(db, user, action, edited.Id, groups,
            groups.Where(g => g.Key != edited.Id).Append(new KeyValuePair<string, ObjectGroupDto>(edited.Id, edited)).ToDictionary(), row?.Name ?? name, ct);

        IReadOnlyList<ObjectHolderDto> holders = row is null ? [] : HoldersOf(await LoadHoldingsAsync(db, ct), groups, WithAncestors(groups, edited.Id));
        var (added, removed) = ObjectGroupRules.Changes(groups, edited);
        var now = time.GetUtcNow();
        var oldName = row?.Name;
        if (row is null)
        {
            row = new ObjectGroupRow { Id = edited.Id, Name = name, CreatedAt = now, CreatedBy = user.Email };
            db.ObjectGroups.Add(row);
        }
        else
            await db.ObjectGroupMembers.Where(m => m.GroupId == row.Id).ExecuteDeleteAsync(ct);

        row.Name = name;
        row.Description = request.Description;
        row.UpdatedAt = now;
        row.UpdatedBy = user.Email;
        db.ObjectGroupMembers.AddRange(edited.Members.Select(m => new ObjectGroupMemberRow { GroupId = row.Id, Type = m.Type, MemberId = m.Id, Label = m.Label }));
        // Renamed: the assignments and the other groups that quote it take its new name.
        if (oldName is not null && oldName != name)
        {
            await db.RoleAssignments.Where(a => a.ScopeType == ScopeType.Group && a.ScopeId == row.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ScopeLabel, name), ct);
            await db.ObjectGroupMembers.Where(m => m.Type == ObjectMemberType.Group && m.MemberId == row.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Label, name), ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        // Saved: rights recompute and audit go all the way, even if the request is cut.
        access.Invalidate();
        var details = oldName is null
            ? AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Objects), Labels(edited.Members))
            : ChangeDetail(oldName, name, added, removed, holders);
        await audit.LogAsync(user, action, AuditEntityTypes.ObjectGroup, row.Id, new AuditContext { EntityName = name, Detail = details });
        return WithLabels(edited with { Name = name }, groups);
    }

    public async Task<ObjectGroupDeletePreviewDto> PreviewDeleteAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var group = groups.GetValueOrDefault(id) ?? throw ApiException.NotFound(F(Messages.ObjectGroups_Error_NotFound, id));
        return DeletePreview(group, groups, await LoadHoldingsAsync(db, ct));
    }

    public async Task<ObjectGroupDeletePreviewDto> DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        if (ObjectGroupRules.BuiltInDatacenter(id) is not null)
            throw await RefusedAsync(user, AuditActions.ObjectGroupDelete, id, null, F(Messages.ObjectGroups_Error_BuiltIn, id));
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var group = groups.GetValueOrDefault(id) ?? throw ApiException.NotFound(F(Messages.ObjectGroups_Error_NotFound, id));
        var preview = DeletePreview(group, groups, await LoadHoldingsAsync(db, ct));
        if (!preview.Allowed)
            throw await RefusedAsync(user, AuditActions.ObjectGroupDelete, id, group.Name, preview.Refusal!);
        // Removed from its parents: the roles held on them no longer cover its objects; only if the caller holds these rights.
        var without = groups.Where(g => g.Key != id).ToDictionary(g => g.Key,
            g => g.Value with { Members = [.. g.Value.Members.Where(m => !(m.Type == ObjectMemberType.Group && m.Id == id))] }, StringComparer.Ordinal);
        await EnsureWithinCallerAsync(db, user, AuditActions.ObjectGroupDelete, id, groups, without, group.Name, ct);

        // Removed from its parents then deleted (its own objects follow through the foreign key), in the same transaction.
        await db.ObjectGroupMembers.Where(m => m.Type == ObjectMemberType.Group && m.MemberId == id).ExecuteDeleteAsync(ct);
        await db.ObjectGroups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);

        access.Invalidate();
        var parents = preview.Parents.Select(p => p.Name).ToList();
        var number = await audit.LogAsync(user, AuditActions.ObjectGroupDelete, AuditEntityTypes.ObjectGroup, id, new AuditContext
        {
            EntityName = group.Name,
            Detail = parents.Count == 0 ? null : AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_RemovedFrom), ObjectList.Block(parents))
        });
        // One 82 entry per parent, under the same number: who loses what the deleted group brought them through this parent.
        foreach (var parent in preview.Parents)
        {
            var above = WithAncestors(groups, parent.Id);
            var losers = preview.Losers.Where(l => above.Contains(l.ViaGroupId)).ToList();
            var detail = AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_ChildDeleted), group.Name);
            if (losers.Count > 0)
                detail = detail + "; " + AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Touches), HolderNames(losers));
            await audit.LogAsync(user, AuditActions.ObjectGroupUpdate, AuditEntityTypes.ObjectGroup, parent.Id,
                new AuditContext { EntityName = parent.Name, Detail = detail, OperationNumber = number });
        }

        return preview;
    }

    public async Task<ObjectUsageDto> UsageAsync(ObjectMemberType type, string id, CancellationToken ct)
    {
        if (!Enum.IsDefined(type) || string.IsNullOrWhiteSpace(id))
            throw ApiException.Validation(Messages.ObjectGroups_Validation_Member);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var uses = ObjectGroupRules.UsedBy(groups, type, id);
        var reached = uses.Select(u => u.GroupId).ToHashSet(StringComparer.Ordinal);
        // A group: those who hold it itself too.
        if (type == ObjectMemberType.Group && groups.ContainsKey(id))
            reached.Add(id);
        return new ObjectUsageDto
        {
            Groups = [.. uses.Select(u => UsageGroup(u.GroupId, u.Chain, groups))],
            Holders = HoldersOf(await LoadHoldingsAsync(db, ct), groups, reached)
        };
    }

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>> GivenAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var groups = await ObjectGroupStore.LoadAsync(db, ct);
        var holdings = await LoadHoldingsAsync(db, ct);
        return groups.Keys.ToDictionary(id => id, id => HoldersOf(holdings, groups, new HashSet<string>([id], StringComparer.Ordinal)), StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<ObjectSearchResultDto>> SearchAsync(string? query, ObjectMemberType? type, string? datacenterId, bool fresh, CancellationToken ct)
    {
        if (type is { } wanted && !ObjectGroupRules.Searchable.Contains(wanted))
            return [];
        var limit = (int)Math.Clamp(settings.GetInteger(RightsSettings.ObjectSearchLimit), 1, int.MaxValue);
        var text = query?.Trim() ?? "";
        var found = new List<ObjectSearchResultDto>();
        if (type is null or ObjectMemberType.Group)
            found.AddRange((await ObjectGroupStore.LoadAsync(contexts, ct)).Values.Where(g => datacenterId is null || g.DatacenterId is null || g.DatacenterId == datacenterId)
                .Select(g => new ObjectSearchResultDto(ObjectMemberType.Group, g.Id, g.Name, null)));
        if (type is not ObjectMemberType.Group)
            found.AddRange(await objects.SearchAsync(type, datacenterId, fresh, ct));
        found.AddRange(await SearchGlobalAsync(type, datacenterId, ct));
        return [.. found.Where(o => text.Length == 0 || o.Label.Contains(text, StringComparison.CurrentCultureIgnoreCase) || o.Id.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(o => ObjectGroupRules.Searchable.ToList().IndexOf(o.Type)).ThenBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase).Take(limit)];
    }

    /// <summary>
    ///     Objects that the datacenter inventory does not list: PBS servers, their datastores (last kept reading), firewall profiles,
    ///     lab environments, clients (read from the database) and Docker hosts (database; named after their VM). Only when their nature is
    ///     requested,
    ///     or all. The requested datacenter filters those that have one; the detail names the datacenter or the server, never its identifier.
    /// </summary>
    private async Task<IReadOnlyList<ObjectSearchResultDto>> SearchGlobalAsync(ObjectMemberType? type, string? datacenterId, CancellationToken ct)
    {
        var found = new List<ObjectSearchResultDto>();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var names = type is null or ObjectMemberType.LaboEnvironment or ObjectMemberType.Client or ObjectMemberType.DockerHost
            ? await db.Endpoints.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.Name, StringComparer.Ordinal, ct)
            : [];
        string? NameOf(string? id) => id is null ? null : names.GetValueOrDefault(id, id);
        if (type is null or ObjectMemberType.PbsServer && datacenterId is null)
            found.AddRange((await db.Endpoints.AsNoTracking().Where(e => e.Kind == EndpointKind.Pbs).Select(e => new { e.Id, e.Name }).ToListAsync(ct))
                .Select(e => new ObjectSearchResultDto(ObjectMemberType.PbsServer, e.Id, e.Name, null)));
        if (type is null or ObjectMemberType.Datastore && datacenterId is null)
            found.AddRange((await pbs.GetDatastoreNamesAsync(ct))
                .Select(d => new ObjectSearchResultDto(ObjectMemberType.Datastore, AccessRules.DatastoreScopeId(d.Server.Id, d.Datastore), d.Datastore, d.Server.Name)));
        if (type is null or ObjectMemberType.FirewallProfile && datacenterId is null)
            found.AddRange((await db.FirewallProfiles.AsNoTracking().Select(p => new { p.Key, p.Name }).ToListAsync(ct))
                .Select(p => new ObjectSearchResultDto(ObjectMemberType.FirewallProfile, p.Key, p.Name, null)));
        if (type is null or ObjectMemberType.LaboEnvironment)
            found.AddRange((await db.LaboEnvironments.AsNoTracking().Where(l => datacenterId == null || l.DatacenterId == datacenterId)
                    .Select(l => new { l.Id, l.Name, l.DatacenterId }).ToListAsync(ct))
                .Select(l => new ObjectSearchResultDto(ObjectMemberType.LaboEnvironment, l.Id, l.Name, NameOf(l.DatacenterId))));
        if (type is null or ObjectMemberType.Client)
            found.AddRange((await db.Clients.AsNoTracking().Where(c => datacenterId == null || c.DatacenterId == datacenterId)
                    .Select(c => new { c.Code, c.Name, c.DatacenterId }).ToListAsync(ct))
                .Select(c => new ObjectSearchResultDto(ObjectMemberType.Client, c.Code, c.Name, NameOf(c.DatacenterId))));
        if (type is null or ObjectMemberType.DockerHost)
        {
            var hosts = await db.DockerHosts.AsNoTracking().Where(h => datacenterId == null || h.DatacenterId == datacenterId)
                .Select(h => new { h.DatacenterId, h.VmId }).ToListAsync(ct);
            // The name of a host is that of its VM (inventory already cached); VM gone from the inventory: its number.
            var vms = hosts.Count == 0
                ? []
                : (await objects.SearchAsync(ObjectMemberType.Vm, datacenterId, false, ct)).ToDictionary(v => v.Id, v => v.Label, StringComparer.Ordinal);
            found.AddRange(hosts.Select(h =>
            {
                var id = AccessRules.VmScopeId(h.DatacenterId, h.VmId);
                return new ObjectSearchResultDto(ObjectMemberType.DockerHost, id, vms.GetValueOrDefault(id, h.VmId.ToString(CultureInfo.InvariantCulture)), NameOf(h.DatacenterId));
            }));
        }

        return found;
    }

    /// <summary>The group as it will be saved: members without duplicates, labels of the quoted groups and datacenters read again.</summary>
    private static ObjectGroupDto Edited(string id, ObjectGroupUpsertRequest request, IReadOnlyDictionary<string, ObjectGroupDto> groups) =>
        WithLabels(new ObjectGroupDto
        {
            Id = id, Name = request.Name, Description = request.Description,
            Members = [.. request.Members.DistinctBy(m => (m.Type, m.Id)).Select(m => m with { NotFound = false })]
        }, groups);

    /// <summary>Current label of a member group or datacenter (renamed since it was added); the others keep the one from when added.</summary>
    private static ObjectGroupDto WithLabels(ObjectGroupDto group, IReadOnlyDictionary<string, ObjectGroupDto> groups) => group with
    {
        Members = [.. group.Members.Select(m => m.Type switch
        {
            ObjectMemberType.Group when groups.TryGetValue(m.Id, out var g) => m with { Label = g.Name },
            ObjectMemberType.Datacenter when groups.TryGetValue(ObjectGroupRules.BuiltInId(m.Id), out var dc) => m with { Label = DatacenterName(dc) },
            _ => m
        })]
    };

    private static string DatacenterName(ObjectGroupDto builtIn) => (builtIn.Members.Count > 0 ? builtIn.Members[0].Label : null) ?? builtIn.Name;

    /// <summary>Unknown member group, or object of an unknown datacenter: the message, otherwise null.</summary>
    private static async Task<string?> UnknownReferenceAsync(WilcoDbContext db, ObjectGroupDto edited, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        CancellationToken ct)
    {
        if (edited.Members.FirstOrDefault(m => m.Type == ObjectMemberType.Group && !groups.ContainsKey(m.Id)) is { } group)
            return F(Messages.ObjectGroups_Error_UnknownGroup, group.Label ?? group.Id);
        // A suspended member names nothing any more: it stays until somebody removes it, and nobody adds one.
        var kept = groups.GetValueOrDefault(edited.Id)?.Members.Where(m => AccessRules.IsSuspended(m.Id)).Select(m => (m.Type, m.Id)).ToHashSet() ?? [];
        var datacenters = edited.Members.Where(m => !kept.Contains((m.Type, m.Id))).Select(ObjectGroupRules.DatacenterOf).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (datacenters.Count == 0)
            return null;
        var known = await db.Endpoints.AsNoTracking().Where(e => e.Kind == EndpointKind.Pve && datacenters.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct);
        return datacenters.FirstOrDefault(d => !known.Contains(d)) is { } unknown ? F(Messages.ObjectGroups_Error_UnknownDatacenter, unknown) : null;
    }

    /// <summary>The group and all those that contain it, step by step: those who hold them are affected by it.</summary>
    private static HashSet<string> WithAncestors(IReadOnlyDictionary<string, ObjectGroupDto> groups, string id)
    {
        var set = ObjectGroupRules.UsedBy(groups, ObjectMemberType.Group, id).Select(u => u.GroupId).ToHashSet(StringComparer.Ordinal);
        set.Add(id);
        return set;
    }

    private static ObjectGroupDeletePreviewDto DeletePreview(ObjectGroupDto group, IReadOnlyDictionary<string, ObjectGroupDto> groups,
        IReadOnlyList<Holding> holdings)
    {
        if (group.BuiltIn)
            return new ObjectGroupDeletePreviewDto { Refusal = F(Messages.ObjectGroups_Error_BuiltIn, group.Name) };
        var given = HoldersOf(holdings, groups, new HashSet<string>([group.Id], StringComparer.Ordinal));
        if (given.Count > 0)
            return new ObjectGroupDeletePreviewDto { Given = given, Refusal = F(Messages.ObjectGroups_Error_Given, group.Name, HolderNames(given)) };
        var ancestors = ObjectGroupRules.UsedBy(groups, ObjectMemberType.Group, group.Id);
        return new ObjectGroupDeletePreviewDto
        {
            Allowed = true,
            Parents = [.. ancestors.Where(a => a.Chain.Count == 1).Select(a => UsageGroup(a.GroupId, a.Chain, groups))],
            Losers = HoldersOf(holdings, groups, ancestors.Select(a => a.GroupId).ToHashSet(StringComparer.Ordinal)),
            Objects = ObjectGroupRules.Expand(groups, group.Id)
        };
    }

    private static ObjectUsageGroupDto UsageGroup(string id, IReadOnlyList<string> chain, IReadOnlyDictionary<string, ObjectGroupDto> groups) => new()
    {
        Id = id, Name = groups.GetValueOrDefault(id)?.Name ?? id, BuiltIn = groups.GetValueOrDefault(id)?.BuiltIn ?? false,
        Chain = [.. chain.Select(c => groups.GetValueOrDefault(c)?.Name ?? c)]
    };

    /// <summary>"Boucle refusée : « dev » contient déjà « tests »" (path [modified group, added member, …, modified group]).</summary>
    private static string CycleMessage(IReadOnlyList<string> path, IReadOnlyDictionary<string, ObjectGroupDto> groups, ObjectGroupDto edited)
    {
        string Name(string id) => id == edited.Id ? edited.Name : groups.GetValueOrDefault(id)?.Name ?? id;
        return ObjectGroupRules.CycleMessage(path, Name);
    }

    private static AuditDetail ChangeDetail(string oldName, string name, IReadOnlyList<ObjectGroupMemberDto> added, IReadOnlyList<ObjectGroupMemberDto> removed,
        IReadOnlyList<ObjectHolderDto> holders)
    {
        var parts = new List<AuditDetail>();
        if (oldName != name)
            parts.Add(AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Renamed), oldName, name));
        if (added.Count > 0)
            parts.Add(AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Added), Labels(added)));
        if (removed.Count > 0)
            parts.Add(AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Removed), Labels(removed)));
        if (holders.Count > 0)
            parts.Add(AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Touches), HolderNames(holders)));
        return AuditDetail.Join("; ", parts);
    }

    /// <summary>"pool dev, stockage ceph-vm, VM web1": nature and name of each object.</summary>
    private static string Labels(IEnumerable<ObjectGroupMemberDto> members) =>
        string.Join(", ", members.Select(m => $"{ObjectGroupRules.TypeLabel(m.Type)} {m.Label ?? m.Id}"));

    /// <summary>"Zoé Imbert (Opérateur infra), groupe Équipe Lyon (Lecture infra), clé ci-runner (Zoé Imbert)", each once.</summary>
    private static string HolderNames(IEnumerable<ObjectHolderDto> holders) =>
        string.Join(", ", holders.Select(h => h.Kind switch
        {
            ObjectHolderKind.Key => F(Messages.ObjectGroups_Holder_Key, h.Name, h.Owner ?? ""),
            ObjectHolderKind.PeopleGroup => F(Messages.ObjectGroups_Holder_Group, h.Name, h.Role ?? ""),
            _ => F(Messages.ObjectGroups_Holder_Person, h.Name, h.Role ?? "")
        }).Distinct(StringComparer.Ordinal));

    /// <summary>
    ///     Ceiling of "Manage rights" (like <c>RightsService</c>): adding or removing an object of a group held by a role is giving or
    ///     taking away the functions of that role on this object (deleting a subgroup too); refused (403, audited) if the caller does not hold
    ///     them themselves. Outside a request: no ceiling.
    /// </summary>
    private async Task EnsureWithinCallerAsync(WilcoDbContext db, AppUser user, string action, string id,
        IReadOnlyDictionary<string, ObjectGroupDto> groups, IReadOnlyDictionary<string, ObjectGroupDto> after, string? name, CancellationToken ct)
    {
        if (callers?.Current is not { } caller || GrantCeilingRules.IsFullAdmin(caller.Grants))
            return;
        var held = await db.RoleAssignments.AsNoTracking()
            .Where(a => a.ScopeType == ScopeType.Group && a.ScopeId != null && a.Profile != Entities.Constants.Profiles.Bloque).ToListAsync(ct);
        if (held.Count == 0)
            return;
        var assignments = held.Select(RightsService.ToDto).ToList();
        var functions = await roles.FunctionsAsync(ct);
        var changed = AccessRules.Grants(assignments, functions, after).ToHashSet();
        changed.SymmetricExceptWith(AccessRules.Grants(assignments, functions, groups));
        var missing = GrantCeilingRules.Missing(caller.Grants, changed);
        if (missing.Count == 0)
            return;
        var message = GrantCeilingRules.Refusal(missing)!;
        await audit.LogAsync(user, action, AuditEntityTypes.ObjectGroup, id, new AuditContext { EntityName = name, Success = false, Details = message });
        throw ApiException.Forbidden(message);
    }

    private async Task<ApiException> RefusedAsync(AppUser user, string action, string id, string? name, string message)
    {
        await audit.LogAsync(user, action, AuditEntityTypes.ObjectGroup, id, new AuditContext { EntityName = name, Success = false, Details = message });
        return ApiException.InvalidState(message);
    }

    private static Task LockAsync(WilcoDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({WilcoDbContext.ObjectGroupsLock})", ct);
}
