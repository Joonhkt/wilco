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
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Built-in and custom roles: list, creation, editing, restoring, deletion and scopes.</summary>
internal sealed partial class RightsService
{
    public async Task<IReadOnlyList<RoleDto>> GetRolesAsync(CancellationToken ct)
    {
        await roles.GetAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Roles.AsNoTracking().ToListAsync(ct);
        var counts = await db.RoleAssignments.AsNoTracking().GroupBy(a => a.Profile).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, StringComparer.Ordinal, ct);
        return rows
            .OrderBy(r => r.BuiltIn ? 0 : 1)
            .ThenBy(r => Profiles.All.ToList().IndexOf(r.Id))
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => ToDto(r, counts.GetValueOrDefault(r.Id)))
            .ToList();
    }

    public async Task<RoleDto> CreateRoleAsync(RoleUpsertRequest request, AppUser user, CancellationToken ct)
    {
        if (RightsValidator.Role(request) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var name = request.Name.Trim();
        await EnsureFunctionsHeldAsync(user, request.Functions, AuditActions.RoleCreate, name, name);
        if (await db.Roles.AnyAsync(r => r.Name == name, ct))
            throw ApiException.Conflict(F(Messages.Roles_Error_NameExists, name));

        var row = new RoleRow
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            Description = request.Description.Trim(),
            Functions = Normalize(request.Functions),
            CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        db.Roles.Add(row);
        await db.SaveChangesAsync(ct);
        await RolesChangedAsync(user, AuditActions.RoleCreate, row, AuditDetail.Of(nameof(Messages.Rights_Audit_Functions), FunctionsText(row.Functions)), ct: CancellationToken.None);
        return ToDto(row, 0);
    }

    public async Task<RoleDto> UpdateRoleAsync(string id, RoleUpsertRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRoleAsync(db, id, ct);
        if (Profiles.IsLocked(row.Id))
            throw await RefusedAsync(user, AuditActions.RoleUpdate, AuditEntityTypes.Role, row.Id, row.Name, LockedMessage(row.Id));
        if (RightsValidator.Role(request) is { } error)
            throw ApiException.Validation(error);
        // Built-in role read in another language ("Blocked"): its original name and description remain those of the database, in French.
        var name = request.Name.Trim();
        var description = request.Description.Trim();
        if (row.BuiltIn && name == FunctionCatalog.RoleName(row.Id, row.Name))
            name = row.Name;
        if (row.BuiltIn && FunctionCatalog.BuiltIn(row.Id) is { } shown && description == shown.Description)
            description = FunctionCatalog.BuiltInOrigin(row.Id)?.Description ?? description;
        if (row.BuiltIn && !string.Equals(name, row.Name, StringComparison.Ordinal))
            throw ApiException.Validation(Messages.Roles_Error_BuiltInRename);
        if (await db.Roles.AnyAsync(r => r.Name == name && r.Id != id, ct))
            throw ApiException.Conflict(F(Messages.Roles_Error_NameExists, name));

        return await SaveRoleAsync(db, row, name, description, Normalize(request.Functions), user, ct);
    }

    public async Task<RoleDto> ResetRoleAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRoleAsync(db, id, ct);
        if (Profiles.IsLocked(row.Id))
            throw await RefusedAsync(user, AuditActions.RoleUpdate, AuditEntityTypes.Role, row.Id, row.Name, LockedMessage(row.Id));
        if (FunctionCatalog.BuiltInOrigin(row.Id) is not { } origin)
            throw ApiException.Validation(Messages.Roles_Error_NotBuiltIn);

        return await SaveRoleAsync(db, row, row.Name, origin.Description, Normalize(origin.Functions), user, ct);
    }

    public async Task DeleteRoleAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRoleAsync(db, id, ct);
        if (Profiles.IsLocked(row.Id))
            throw await RefusedAsync(user, AuditActions.RoleDelete, AuditEntityTypes.Role, row.Id, row.Name, LockedMessage(row.Id));
        if (row.BuiltIn)
            throw await RefusedAsync(user, AuditActions.RoleDelete, AuditEntityTypes.Role, row.Id, row.Name, Messages.Roles_Error_BuiltInDelete);
        await EnsureFunctionsHeldAsync(user, row.Functions, AuditActions.RoleDelete, row.Id, row.Name);

        var assignments = await db.RoleAssignments.AsNoTracking().Where(a => a.Profile == id).OrderBy(a => a.Id).ToListAsync(ct);
        if (assignments.Count > 0)
        {
            var holders = await HoldersAsync(db, assignments, ct);
            throw await RefusedAsync(user, AuditActions.RoleDelete, AuditEntityTypes.Role, row.Id, row.Name,
                F(Messages.Roles_Error_InUse, row.Name, holders));
        }

        // Its Lab quota (if it had one) disappears with it, in the same save.
        db.LaboQuotas.RemoveRange(await db.LaboQuotas.Where(q => q.Profile == id).ToListAsync(ct));
        // Its default notification settings too, in the same transaction (orphans exported in droits.json).
        db.NotificationChoices.RemoveRange(await db.NotificationChoices.Where(c => c.IsProfile && c.OwnerId == id).ToListAsync(ct));
        db.Roles.Remove(row);
        await db.SaveChangesAsync(ct);
        await RolesChangedAsync(user, AuditActions.RoleDelete, row, AuditDetail.Of(nameof(Messages.Rights_Audit_Functions), FunctionsText(row.Functions)), ct: CancellationToken.None);
    }

    public async Task<ScopeOptionsDto> GetScopeOptionsAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        IReadOnlyList<GuestSummary> guests = [];
        IReadOnlyList<PvePoolListItem> pools = [];
        string? problem = null;
        try
        {
            guests = await inventory.GetGuestsAsync(datacenter, ct);
            pools = await clients.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct);
        }
        catch (ApiException ex)
        {
            // Datacenter unreachable or token without the permission to read pools: the selector says so, the VMs already read are still offered.
            logger.LogInformation("Pools de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            problem = F(Messages.Roles_Error_PoolsUnavailable, datacenter.Name, ex.Message);
        }

        var real = guests.Where(g => !g.IsTemplate).OrderBy(g => g.VmId).ToList();
        // Without Pool.Audit, Proxmox returns no error: GET /pools comes back empty and /cluster/resources removes the pool of each VM.
        // No pool read while VMs are: the selector warns that the token permissions are probably incomplete.
        if (problem is null && pools.Count == 0 && real.Count > 0)
            problem = F(Messages.Roles_Warning_NoPoolVisible, datacenter.Name);

        // Pools of /pools, plus those the inventory shows (read separately and cached: it may know some when the read of /pools
        // failed). It is not a fallback for a token without Pool.Audit: Proxmox then also removes the pool of the inventory's VMs.
        var names = pools.Select(p => p.PoolId).Concat(real.Select(g => g.Pool).OfType<string>()).Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new ScopeOptionsDto
        {
            Datacenter = datacenter.ToRef(),
            Error = problem,
            Guests = real.Select(g => new PoolMemberDto(g.VmId, g.Name)).ToList(),
            Pools = names.Select(pool => new PoolDto
            {
                Id = pool,
                Comment = pools.FirstOrDefault(p => p.PoolId == pool)?.Comment,
                ScopeId = AccessRules.PoolScopeId(datacenter.Id, pool),
                ScopeLabel = F(Messages.Roles_PoolScopeLabel, pool, datacenter.Name),
                Members = real.Where(g => g.Pool == pool).Select(g => new PoolMemberDto(g.VmId, g.Name)).ToList()
            }).ToList()
        };
    }

    /// <summary>
    ///     Saves an edited (or restored) role: refused if it removes from the caller their own permission to manage permissions; audited with the
    ///     functions before → after.
    /// </summary>
    private async Task<RoleDto> SaveRoleAsync(WilcoDbContext db, RoleRow row, string name, string description, List<string> functions, AppUser user,
        CancellationToken ct, AdminApproval? approval = null)
    {
        var after = (await roles.FunctionsAsync(ct)).ToDictionary(r => r.Key, r => r.Value, StringComparer.Ordinal);
        after[row.Id] = functions;
        await EnsureKeepsOwnAdminAsync(db, user, _ => false, null, AuditActions.RoleUpdate, AuditEntityTypes.Role, row.Id, row.Name, ct, after);
        // Role that contains (or would contain) a function the caller does not have: they do not change it; functions changed: the permissions of
        // those who hold it, before as after, must be among those they could have given.
        await EnsureFunctionsHeldAsync(user, [.. row.Functions, .. functions], AuditActions.RoleUpdate, row.Id, row.Name);
        if (CallerGrants is not null && !row.Functions.SequenceEqual(functions, StringComparer.Ordinal))
        {
            var held = (await db.RoleAssignments.AsNoTracking().Where(a => a.Profile == row.Id).ToListAsync(ct)).Select(ToDto).ToList();
            var objects = await ObjectGroupStore.LoadAsync(db, ct);
            await EnsureWithinAsync(user, [.. AccessRules.Grants(held, await roles.FunctionsAsync(ct), objects), .. AccessRules.Grants(held, after, objects)],
                true, AuditActions.RoleUpdate, AuditEntityTypes.Role, row.Id, row.Name);
        }
        // Role that no longer gives "Permissions and accounts": those who held the admin from it lose it; extended role: those who hold it receive it.
        var gate = await GateAsync(db, user, approval, state => state.WithRole(row.Id, functions),
            Pending(AdminGesture.RoleUpdate, PrincipalType.User, row.Id, row.Name,
                new RoleUpsertRequest { Name = name, Description = description, Functions = functions }) with { Profile = row.Id }, ct);

        var before = row.Functions;
        var changes = new List<string>();
        if (!before.SequenceEqual(functions, StringComparer.Ordinal))
            changes.Add($"fonctions : {FunctionsText(before)} → {FunctionsText(functions)}");
        if (!string.Equals(row.Name, name, StringComparison.Ordinal))
            changes.Add($"nom : {row.Name} → {name}");
        if (!string.Equals(row.Description, description, StringComparison.Ordinal))
            changes.Add("description modifiée");

        row.Name = name;
        row.Description = description;
        row.Functions = functions;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await db.SaveChangesAsync(ct);
        await RolesChangedAsync(user, AuditActions.RoleUpdate, row, (changes.Count == 0 ? AuditDetail.Of(nameof(Messages.Rights_Audit_NoChange)) : string.Join("; ", changes)) + gate.Note + approval?.Note,
            gate.Note is not null, CancellationToken.None);
        await NotifyGainsAsync(gate, user, approval);
        return ToDto(row, await db.RoleAssignments.CountAsync(a => a.Profile == row.Id, ct));
    }

    /// <summary>Name of a person (local account, or who came through OpenID or the directory) or of a group; null if it does not exist (anymore).</summary>
    private static async Task<string?> PrincipalNameAsync(WilcoDbContext db, PrincipalType type, string id, CancellationToken ct) =>
        type == PrincipalType.User
            ? await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
              ?? await db.ExternalPeople.AsNoTracking().Where(p => p.Id == id).Select(p => p.DisplayName).FirstOrDefaultAsync(ct)
            : await db.Groups.AsNoTracking().Where(g => g.Id == id).Select(g => g.Name).FirstOrDefaultAsync(ct);

    /// <summary>"Karim Benali (all), group Support (Transports Lefort)"…: who the role is still given to.</summary>
    private static async Task<string> HoldersAsync(WilcoDbContext db, IReadOnlyList<RoleAssignmentRow> assignments, CancellationToken ct)
    {
        var userIds = assignments.Where(a => a.PrincipalType == PrincipalType.User).Select(a => a.PrincipalId).ToList();
        var groupIds = assignments.Where(a => a.PrincipalType == PrincipalType.Group).Select(a => a.PrincipalId).ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        // Person who came through OpenID or the directory: their name, like PrincipalNameAsync, never the raw identifier.
        var external = userIds.Where(id => !users.ContainsKey(id)).ToList();
        foreach (var person in await db.ExternalPeople.AsNoTracking().Where(p => external.Contains(p.Id)).Select(p => new { p.Id, p.DisplayName }).ToListAsync(ct))
            users.TryAdd(person.Id, person.DisplayName);
        var groups = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        return string.Join(", ", assignments.Select(a =>
        {
            var who = a.PrincipalType == PrincipalType.User
                ? users.GetValueOrDefault(a.PrincipalId) ?? a.PrincipalId
                : F(Messages.Roles_Holder_Group, groups.GetValueOrDefault(a.PrincipalId) ?? a.PrincipalId);
            var scope = a.ScopeType switch
            {
                ScopeType.All => Messages.Roles_Scope_Everything,
                ScopeType.Labo => Messages.Roles_ScopeType_Labo,
                _ => a.ScopeLabel ?? a.ScopeId ?? ""
            };
            return $"{who} ({scope})";
        }));
    }

    /// <summary>Role changed: roles and permissions read again at once, then audit (admin action if it gave the admin to someone).</summary>
    private async Task RolesChangedAsync(AppUser user, string action, RoleRow row, AuditDetail details, bool adminGesture = false, CancellationToken ct = default)
    {
        roles.Invalidate();
        await AuditGestureAsync(user, adminGesture, action, AuditEntityTypes.Role, row.Id, row.Name, details, ct);
    }

    private static async Task<RoleRow> FindRoleAsync(WilcoDbContext db, string id, CancellationToken ct) =>
        await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct)
        ?? throw ApiException.NotFound(F(Messages.Roles_Error_NotFound, id));

    /// <summary>Known functions, without duplicates, in the order of the catalogue.</summary>
    private static List<string> Normalize(IEnumerable<string> functions) =>
        [.. functions.Where(FunctionCatalog.IsKnown).Distinct(StringComparer.Ordinal).OrderBy(FunctionCatalog.Rank)];

    /// <summary>Why a locked role cannot be edited: Admin infra keeps everything, Blocked removes everything.</summary>
    private static string LockedMessage(string role) => role == Profiles.Bloque ? Messages.Roles_Error_BlockedLocked : Messages.Roles_Error_Locked;

    private static string FunctionsText(IReadOnlyCollection<string> functions) => FunctionCatalog.FrenchLabels(functions);

    private static RoleDto ToDto(RoleRow row, int assignments)
    {
        // Compared with the original in French, the language of the database, never with the translation of the person reading.
        var origin = FunctionCatalog.BuiltInOrigin(row.Id);
        IReadOnlyList<string> functions = row.Id == Profiles.AdminInfra ? Capabilities.All : row.Functions;
        return new RoleDto
        {
            Id = row.Id,
            Name = row.BuiltIn ? FunctionCatalog.RoleName(row.Id, row.Name) : row.Name,
            Description = row.BuiltIn ? FunctionCatalog.RoleDescription(row.Id, row.Description) : row.Description,
            Functions = functions,
            BuiltIn = row.BuiltIn,
            Locked = Profiles.IsLocked(row.Id),
            Modified = row.BuiltIn && origin is not null && !origin.Locked
                       && (!origin.Functions.Order(StringComparer.Ordinal).SequenceEqual(functions.Order(StringComparer.Ordinal), StringComparer.Ordinal)
                           || !string.Equals(origin.Description, row.Description, StringComparison.Ordinal)),
            AssignmentCount = assignments,
            CreatedAt = row.CreatedAt,
            CreatedBy = row.CreatedBy,
            UpdatedAt = row.UpdatedAt,
            UpdatedBy = row.UpdatedBy
        };
    }
}
