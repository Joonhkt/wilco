using System.Globalization;
using System.Text.Json;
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

/// <summary>Lab: templates (retained, described) and template access ("template → who").</summary>
internal sealed partial class LaboService
{
    /// <summary>
    ///     Described template: what the interface shows of it, whether all its disks are on a shared storage (clone on another node), and whether it is
    ///     a former cloud-init template kept after a refresh (neither retained by default nor offered).
    /// </summary>
    private sealed record TemplateInfo(LaboTemplateDto Dto, bool SharedStorage, bool Superseded = false);

    /// <summary>
    ///     IDs of the cloud-init templates (ISOs and images › Templates) present as templates on the lab datacenter: retained by default, the lab does
    ///     not keep a list of its own.
    /// </summary>
    private HashSet<int> ModelVmIds(IReadOnlyDictionary<int, GuestSummary> live) =>
        models.Catalog().Select(e => e.VmId).Where(id => live.TryGetValue(id, out var g) && g is { IsTemplate: true, Type: GuestType.Qemu }).ToHashSet();

    /// <summary>Marks the cloud-init templates among described templates.</summary>
    private static List<TemplateInfo> WithModels(IEnumerable<TemplateInfo> templates, HashSet<int> modelIds) =>
        [.. templates.Select(t => modelIds.Contains(t.Dto.VmId) ? t with { Dto = t.Dto with { Model = true } } : t)];

    public async Task<LaboTemplateAccessPageDto> GetTemplateAccessAsync(CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LaboTemplateAccess.AsNoTracking().OrderBy(a => a.TemplateVmId).ThenBy(a => a.PrincipalType).ThenBy(a => a.Label).ToListAsync(ct);
        var people = await PeopleAsync(db, rows, ct);
        var groups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
        var groupOptions = groups.Select(g => new LaboPrincipalOption
        {
            Id = g.Id, Label = g.Name, Detail = g.EntraGroupId is null ? Messages.Labo_Principal_LocalGroup : Messages.Labo_Principal_EntraGroup
        }).ToList();
        if (settings.DatacenterId is null)
            return new LaboTemplateAccessPageDto { People = people, Groups = groupOptions, Lines = rows.Select(r => ToDto(r, null, people, groupOptions)).ToList() };

        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        Dictionary<int, GuestSummary> live;
        try
        {
            live = await LiveGuestsAsync(datacenter, ct, strict: true);
        }
        catch (ApiException ex)
        {
            // Unreadable inventory: without it, "missing from the datacenter" would be wrong for all templates. It is said, without marking anything as missing.
            logger.LogWarning("Inventaire du labo illisible pour la page des templates : {Message}", ex.Message);
            var downModels = (await db.LaboModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Select(m => ToDto(m, new Dictionary<int, long>())).ToList();
            return new LaboTemplateAccessPageDto
            {
                Configured = true, Reachable = false, Datacenter = datacenter.ToRef(), People = people, Groups = groupOptions, Models = downModels,
                Lines = rows.Select(r => ToDto(r, null, people, groupOptions)).ToList()
            };
        }

        var retained = await db.LaboTemplates.AsNoTracking().ToDictionaryAsync(t => t.VmId, t => t.Id, ct);
        // All the templates of the datacenter (except the former cloud-init templates kept), and the retained ones no longer there (flagged missing);
        // the cloud-init templates are retained by default.
        var wanted = live.Values.Where(g => g is { IsTemplate: true, Type: GuestType.Qemu }).Select(g => g.VmId)
            .Concat(retained.Keys).Distinct().Order().Select(id => (retained.GetValueOrDefault(id), id)).ToList();
        var templates = WithModels(await DescribeAsync(datacenter, wanted, live, ct), ModelVmIds(live))
            .Where(t => !t.Superseded || t.Dto.Id > 0).Select(t => t.Dto).ToList();
        var memory = templates.ToDictionary(t => t.VmId, t => t.MemoryMb);
        var models = (await db.LaboModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Select(m => ToDto(m, memory)).ToList();
        return new LaboTemplateAccessPageDto
        {
            Configured = true,
            Datacenter = datacenter.ToRef(),
            Templates = templates,
            Lines = rows.Select(r => ToDto(r, templates.FirstOrDefault(t => t.VmId == r.TemplateVmId), people, groupOptions)).ToList(),
            People = people,
            Groups = groupOptions,
            Models = models
        };
    }

    public async Task<LaboTemplateAccessDto> AddTemplateAccessAsync(LaboTemplateAccessRequest request, AppUser user, CancellationToken ct)
    {
        if (LaboValidator.TemplateAccess(request) is { } error)
            throw ApiException.Validation(error);
        var settings = await RequireSettingsAsync(ct);
        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId!, ct);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var label = await PrincipalLabelAsync(db, request.PrincipalType, request.PrincipalId, ct);
        // The template becomes retained for the lab (blueprints can use it): checked in Proxmox, like adding a template.
        var template = await RetainAsync(datacenter, request.TemplateVmId, user, ct);
        var row = new LaboTemplateAccessRow
        {
            TemplateVmId = request.TemplateVmId, PrincipalType = request.PrincipalType, PrincipalId = request.PrincipalId, Label = label,
            CreatedAt = time.GetUtcNow(), CreatedBy = user.Email
        };
        db.LaboTemplateAccess.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            throw ApiException.Conflict(Messages.Labo_Error_AccessLineExists);
        }

        await audit.LogAsync(user, AuditActions.LaboTemplateAccess, AuditEntityTypes.VirtualMachine, request.TemplateVmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = template.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_AccessOpened), Describe(row)) });
        return ToDto(row, null, [], []) with { TemplateName = template.Name };
    }

    public async Task RemoveTemplateAccessAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboTemplateAccess.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw ApiException.NotFound(Messages.Labo_Error_AccessLineNotFound);
        db.LaboTemplateAccess.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.LaboTemplateAccess, AuditEntityTypes.VirtualMachine, row.TemplateVmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_AccessRemoved), Describe(row)) });
    }

    /// <summary>Retained templates the person sees (rows targeting them, one of their groups or everyone; an admin sees all).</summary>
    private async Task<IReadOnlySet<int>> VisibleTemplatesAsync(IEnumerable<int> retained, EffectiveAccessDto access, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var lines = (await db.LaboTemplateAccess.AsNoTracking().ToListAsync(ct)).Select(r => ToDto(r, null, [], [])).ToList();
        return LaboTemplateAccess.Visible(retained, lines, LaboViewer.Of(access, IsAdmin(access)));
    }

    /// <summary>Retains a template for the lab (if it is not already): it must be a template of the lab datacenter.</summary>
    private async Task<GuestSummary> RetainAsync(DatacenterRecord datacenter, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        if (!context.Guest.IsTemplate)
            throw ApiException.Validation(F(Messages.Error_Labo_TemplateNotTemplate, vmId));

        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.LaboTemplates.AnyAsync(t => t.VmId == vmId, ct))
            return context.Guest;
        db.LaboTemplates.Add(new LaboTemplateRow { VmId = vmId, AddedAt = time.GetUtcNow(), AddedBy = user.Email });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Retained at the same moment by another request: done.
            return context.Guest;
        }

        await audit.LogAsync(user, AuditActions.LaboSettings, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = context.Guest.Name, Datacenter = context.Datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_TemplateAdded)) });
        return context.Guest;
    }

    /// <summary>Templates retained for the lab, described (missing if the lab is not set up or if the template no longer exists).</summary>
    private async Task<IReadOnlyList<TemplateInfo>> RetainedTemplatesAsync(LaboSettingsDto settings, CancellationToken ct,
        IReadOnlyDictionary<int, GuestSummary>? live = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.LaboTemplates.AsNoTracking().OrderBy(t => t.VmId).ToListAsync(ct);
        if (settings.DatacenterId is null)
            return rows.Select(r => new TemplateInfo(new LaboTemplateDto { Id = r.Id, VmId = r.VmId, Name = $"VM {r.VmId}", Present = false }, false)).ToList();

        var datacenter = await inventory.GetDatacenterAsync(settings.DatacenterId, ct);
        live ??= await LiveGuestsAsync(datacenter, ct);
        // Those retained by hand, then the cloud-init templates of the datacenter (same service as the Templates page and New VM).
        var modelIds = ModelVmIds(live);
        var wanted = rows.Select(r => (r.Id, r.VmId)).Concat(modelIds.Where(id => rows.All(r => r.VmId != id)).Order().Select(id => (0L, id))).ToList();
        return WithModels(await DescribeAsync(datacenter, wanted, live, ct), modelIds);
    }

    /// <summary>
    ///     Description of templates: name and node from the inventory, then their configuration (one call each, in parallel) for the OS, the
    ///     RAM, the cloud-init drive and the storages of their disks.
    /// </summary>
    private async Task<IReadOnlyList<TemplateInfo>> DescribeAsync(DatacenterRecord datacenter, IReadOnlyList<(long Id, int VmId)> wanted,
        IReadOnlyDictionary<int, GuestSummary> live, CancellationToken ct)
    {
        if (wanted.Count == 0)
            return [];
        var shared = (await StoragesAsync(datacenter, ct)).Where(s => s.Shared).Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
        var reader = clients.CreateReader(datacenter);
        return await Task.WhenAll(wanted.Select(async w =>
        {
            if (!live.TryGetValue(w.VmId, out var guest) || !guest.IsTemplate)
                return new TemplateInfo(new LaboTemplateDto { Id = w.Id, VmId = w.VmId, Name = guest?.Name ?? $"VM {w.VmId}", Node = guest?.Node, Present = false },
                    false);
            try
            {
                var context = new GuestContext(datacenter, guest);
                var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
                var config = GuestConfigParser.Parse(guest.Type, raw);
                var disks = config.Disks.Where(d => d.Storage is not null).ToList();
                return new TemplateInfo(new LaboTemplateDto
                {
                    Id = w.Id, VmId = w.VmId, Name = guest.Name, Node = guest.Node, OsType = config.OsType, MemoryMb = config.MemoryMb,
                    Cores = config.Sockets * config.Cores, CloudbaseInit = config.Disks.Any(d => d.IsCloudInit),
                    CloudInitUser = raw.GetValueOrDefault("ciuser") is { Length: > 0 } ciuser ? ciuser : null, Present = true
                }, disks.Count > 0 && disks.All(d => shared.Contains(d.Storage!)), CloudModelRules.ReadOldMark(raw.GetValueOrDefault("description")) is not null);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Template {VmId} du labo illisible : {Message}", w.VmId, ex.Message);
                return new TemplateInfo(new LaboTemplateDto { Id = w.Id, VmId = w.VmId, Name = guest.Name, Node = guest.Node, Present = false }, false);
            }
        }));
    }

    private async Task<IReadOnlyList<StorageSummary>> StoragesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await inventory.GetStoragesAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Stockages du labo illisibles : {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    ///     People offered: the active local accounts, then the identities already known (environment owners, people with
    ///     a right or an access row) that are not local accounts.
    /// </summary>
    private static async Task<IReadOnlyList<LaboPrincipalOption>> PeopleAsync(WilcoDbContext db, IReadOnlyList<LaboTemplateAccessRow> lines,
        CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => u.Enabled).OrderBy(u => u.DisplayName).ToListAsync(ct);
        var localIds = users.Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var result = users.Select(u => new LaboPrincipalOption { Id = AccountRules.LocalPrefix + u.Id, Label = u.DisplayName, Detail = u.Login }).ToList();

        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var owner in await db.LaboEnvironments.AsNoTracking().Select(e => new { e.OwnerId, e.OwnerName }).Distinct().ToListAsync(ct))
            known.TryAdd(owner.OwnerId, owner.OwnerName);
        foreach (var line in lines.Where(l => l.PrincipalType == LaboPrincipalType.User))
            known.TryAdd(line.PrincipalId, line.Label);
        foreach (var id in await db.RoleAssignments.AsNoTracking().Where(a => a.PrincipalType == PrincipalType.User).Select(a => a.PrincipalId).Distinct()
                     .ToListAsync(ct))
            known.TryAdd(id, id);

        result.AddRange(known
            .Where(k => AccountRules.LocalId(k.Key) is null && !localIds.Contains(k.Key) && !k.Key.StartsWith("system", StringComparison.Ordinal))
            .OrderBy(k => k.Value, StringComparer.CurrentCulture)
            .Select(k => new LaboPrincipalOption { Id = k.Key, Label = k.Value, Detail = Messages.Labo_Principal_EntraIdentity }));
        return result;
    }

    /// <summary>Name to keep on the row; an unknown local person or group is refused.</summary>
    private static async Task<string> PrincipalLabelAsync(WilcoDbContext db, LaboPrincipalType type, string id, CancellationToken ct)
    {
        switch (type)
        {
            case LaboPrincipalType.Everyone:
                return Messages.Labo_Principal_Everyone;
            case LaboPrincipalType.Group:
                return await db.Groups.AsNoTracking().Where(g => g.Id == id).Select(g => g.Name).FirstOrDefaultAsync(ct)
                       ?? throw ApiException.NotFound(F(Messages.Labo_Error_PrincipalUnknown, id));
            default:
                if (AccountRules.LocalId(id) is { } localId)
                {
                    return await db.Users.AsNoTracking().Where(u => u.Id == localId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
                           ?? throw ApiException.NotFound(F(Messages.Labo_Error_PrincipalUnknown, id));
                }

                // Entra ID identity (or Dev mode one): the name known by the lab, otherwise the identifier.
                return await db.LaboEnvironments.AsNoTracking().Where(e => e.OwnerId == id).Select(e => e.OwnerName).FirstOrDefaultAsync(ct) ?? id;
        }
    }

    /// <summary>Row seen by the interface: template name, and current name of the person or group (the one at adding time if it disappeared).</summary>
    private static LaboTemplateAccessDto ToDto(LaboTemplateAccessRow row, LaboTemplateDto? template, IReadOnlyList<LaboPrincipalOption> people,
        IReadOnlyList<LaboPrincipalOption> groups)
    {
        var current = row.PrincipalType switch
        {
            LaboPrincipalType.Everyone => Messages.Labo_Principal_Everyone,
            LaboPrincipalType.Group => groups.FirstOrDefault(g => g.Id == row.PrincipalId)?.Label,
            _ => people.FirstOrDefault(p => p.Id == row.PrincipalId)?.Label
        };
        return new LaboTemplateAccessDto
        {
            Id = row.Id,
            TemplateVmId = row.TemplateVmId,
            TemplateName = template?.Name ?? $"VM {row.TemplateVmId}",
            PrincipalType = row.PrincipalType,
            PrincipalId = row.PrincipalId,
            Label = current ?? (people.Count + groups.Count == 0 ? row.Label : $"{row.Label} ({Messages.Labo_Principal_Removed})"),
            CreatedAt = row.CreatedAt,
            CreatedBy = row.CreatedBy
        };
    }

    private static AuditDetail Describe(LaboTemplateAccessRow row) => row.PrincipalType switch
    {
        LaboPrincipalType.Everyone => AuditDetail.Of(nameof(Messages.AuditText_Labo_Everyone)),
        LaboPrincipalType.Group => AuditDetail.Of(nameof(Messages.AuditText_Labo_PrincipalGroup), row.Label, row.PrincipalId),
        _ => AuditDetail.Of(nameof(Messages.AuditText_Labo_PrincipalUser), row.Label, row.PrincipalId)
    };
}
