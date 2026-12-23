using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Entities.Localization;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Saved environment and role of a server.</summary>
public sealed record ServerClass(ServerEnvironment? Environment, ServerRole? Role);

/// <summary>
///     Partners and classification of servers: wilco data only (no Proxmox writes, no arming), always
///     audited. A client has at most one partner: attaching it to another removes it from the first.
/// </summary>
public interface IPartnersService
{
    Task<IReadOnlyList<PartnerDto>> GetAllAsync(CancellationToken ct);
    Task<PartnerDetailDto> GetDetailAsync(string code, CancellationToken ct);
    Task<PartnerDto> CreateAsync(PartnerUpsertRequest request, AppUser user, CancellationToken ct);
    Task<PartnerDto> UpdateAsync(string code, PartnerUpsertRequest request, AppUser user, CancellationToken ct);
    Task<PartnerDto> AttachAsync(string code, PartnerAttachRequest request, AppUser user, CancellationToken ct);
    Task<PartnerDto> DetachAsync(string code, string client, AppUser user, CancellationToken ct);

    /// <summary>Deletes a partner without attached client or linked group, its name typed again (<paramref name="confirm" />).</summary>
    Task DeleteAsync(string code, string? confirm, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<ServerClassItem>> SetServerClassesAsync(string clientCode, ServerClassesRequest request, AppUser user, CancellationToken ct);

    /// <summary>Classification of the servers of a datacenter, by VM number.</summary>
    Task<IReadOnlyDictionary<int, ServerClass>> GetClassesAsync(string datacenterId, CancellationToken ct);

    /// <summary>Partner of a client, null without a partner.</summary>
    Task<ClientPartnerRef?> PartnerOfAsync(string clientCode, CancellationToken ct);

    /// <summary>Partner code of each client (push to the portal).</summary>
    Task<IReadOnlyDictionary<string, string>> PartnerByClientAsync(CancellationToken ct);
}

internal sealed class PartnersService(
    IDbContextFactory<WilcoDbContext> contexts,
    IClientRegistry registry,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IAuditService audit,
    TimeProvider time,
    ISettingsService settings,
    IRightsService rights) : IPartnersService
{
    public async Task<IReadOnlyList<PartnerDto>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Partners.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var links = await db.ClientPartners.AsNoTracking().ToListAsync(ct);
        var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        var registered = (await registry.GetAllAsync(ct)).Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        return [.. rows.Select(r => ToDto(r, names, links, registered))];
    }

    public async Task<PartnerDetailDto> GetDetailAsync(string code, CancellationToken ct)
    {
        var partner = (await GetAllAsync(ct)).FirstOrDefault(p => p.Code == code) ?? throw NotFound(code);
        var clients = (await registry.GetAllAsync(ct)).Where(c => partner.Clients.Contains(c.Code)).OrderBy(c => c.Name, StringComparer.CurrentCulture).ToList();
        var dcIds = clients.Select(c => c.DatacenterId).Append(partner.DatacenterId).OfType<string>().Distinct(StringComparer.Ordinal);
        var guests = new Dictionary<string, IReadOnlyList<GuestSummary>?>(StringComparer.Ordinal);
        var classes = new Dictionary<string, IReadOnlyDictionary<int, ServerClass>>(StringComparer.Ordinal);
        foreach (var id in dcIds)
        {
            classes[id] = await GetClassesAsync(id, ct);
            guests[id] = await datacenters.GetAsync(id, ct) is { } dc ? await TryGuestsAsync(dc, ct) : null;
        }

        IReadOnlyList<GuestSummary>? Of(string dc, string pool) =>
            guests.GetValueOrDefault(dc) is { } all ? [.. all.Where(g => !g.IsTemplate && string.Equals(g.Pool, pool, StringComparison.Ordinal))] : null;
        ServerEnvironment? Env(string dc, int vmId) => classes.GetValueOrDefault(dc)?.GetValueOrDefault(vmId)?.Environment;

        var counted = new List<(string DatacenterId, int VmId, ServerEnvironment? Environment)>();
        var rows = new List<PartnerClientDto>();
        foreach (var client in clients)
        {
            var vms = Of(client.DatacenterId, client.Pool);
            var envs = (vms ?? []).Select(v => Env(client.DatacenterId, v.VmId)).ToList();
            counted.AddRange((vms ?? []).Select(v => (client.DatacenterId, v.VmId, Env(client.DatacenterId, v.VmId))));
            rows.Add(new PartnerClientDto
            {
                Code = client.Code, Name = client.Name, Servers = vms?.Count ?? 0, Unknown = vms is null,
                Environments = [.. ClientPartnerRules.Environments.Where(e => envs.Contains(e))],
                Alerts = (vms ?? []).Count(v => !v.IsRunning)
            });
        }

        var own = partner is { DatacenterId: { } pdc, Pool: { } pool } ? Of(pdc, pool) ?? [] : [];
        var servers = own.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g =>
        {
            var c = classes.GetValueOrDefault(g.DatacenterId)?.GetValueOrDefault(g.VmId);
            return new PartnerServerDto
            {
                VmId = g.VmId, Name = g.Name, Status = g.Status, Environment = c?.Environment,
                Role = ClientPartnerRules.Role(c?.Role, ClientRules.RoleOf(g.Tags, settings.GetText(ClientsSettings.ApplicationTag)))
            };
        }).ToList();
        counted.AddRange(own.Select(g => (g.DatacenterId, g.VmId, Env(g.DatacenterId, g.VmId))));
        var (total, byEnvironment) = ClientPartnerRules.Totals(counted);
        return new PartnerDetailDto { Partner = partner, Clients = rows, Servers = servers, ByEnvironment = byEnvironment, TotalServers = total };
    }

    public async Task<PartnerDto> CreateAsync(PartnerUpsertRequest request, AppUser user, CancellationToken ct)
    {
        request = Normalize(request);
        if (ClientPartnerRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.Partners.AnyAsync(p => p.Code == request.Code, ct) || await db.Clients.AnyAsync(c => c.Code == request.Code, ct))
            throw ApiException.Conflict(F(Messages.Partners_Error_Exists, request.Code));
        var row = new PartnerRow
        {
            Code = request.Code, Name = request.Name, DatacenterId = request.DatacenterId, Pool = request.Pool, CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        db.Partners.Add(row);
        await db.SaveChangesAsync(ct);
        await LogSavedAsync(user, AuditActions.PartnerCreate, row);
        return (await GetAllAsync(ct)).First(p => p.Code == row.Code);
    }

    public async Task<PartnerDto> UpdateAsync(string code, PartnerUpsertRequest request, AppUser user, CancellationToken ct)
    {
        request = Normalize(request) with { Code = code };
        if (ClientPartnerRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Partners.FirstOrDefaultAsync(p => p.Code == code, ct) ?? throw NotFound(code);
        row.Name = request.Name;
        row.DatacenterId = request.DatacenterId;
        row.Pool = request.Pool;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await db.SaveChangesAsync(ct);
        await LogSavedAsync(user, AuditActions.PartnerUpdate, row);
        return (await GetAllAsync(ct)).First(p => p.Code == code);
    }

    public async Task<PartnerDto> AttachAsync(string code, PartnerAttachRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var partner = await db.Partners.FirstOrDefaultAsync(p => p.Code == code, ct) ?? throw NotFound(code);
        var known = (await registry.GetAllAsync(ct)).ToDictionary(c => c.Code, StringComparer.Ordinal);
        if (request.Clients.FirstOrDefault(c => !known.ContainsKey(c)) is { } unknown)
            throw ApiException.Validation(F(Messages.Partners_Error_ClientUnknown, unknown));
        var links = await db.ClientPartners.ToListAsync(ct);
        var moves = ClientPartnerRules.Attach(links.ToDictionary(l => l.ClientCode, l => l.PartnerCode, StringComparer.Ordinal), code, request.Clients);
        // Partner linked to the portal: attaching a client opens it to these groups; only if the caller holds their functions on this client.
        var portail = await db.ClientDirectoryGroups.AsNoTracking().Where(g => g.ScopeType == (int)PortalScopeType.Partner && g.ScopeCode == code)
            .Select(g => g.Role).ToListAsync(ct);
        foreach (var move in moves.Where(_ => portail.Count > 0))
        {
            var wanted = portail.SelectMany(r => Portail.Annuaire.RegleGroupesClients.Fonctions((PortalRole)r))
                .Distinct(StringComparer.Ordinal).Select(f => new AccessGrant(f, ScopeType.Client, move.Client, null));
            try
            {
                await rights.EnsureCallerHoldsAsync(user, wanted, AuditActions.PartnerAttach, AuditEntityTypes.Client, move.Client, known[move.Client].Name);
            }
            catch (ApiException refus) when (refus.StatusCode == StatusCodes.Status403Forbidden)
            {
                throw ApiException.Forbidden(F(Messages.Partners_Error_PortalCeiling, known[move.Client].Name, refus.Message));
            }
        }

        var now = time.GetUtcNow();
        foreach (var move in moves)
        {
            // One partner at a time: the key is the client, the previous link is replaced.
            if (links.FirstOrDefault(l => l.ClientCode == move.Client) is { } old)
                db.ClientPartners.Remove(old);
            db.ClientPartners.Add(new ClientPartnerRow { ClientCode = move.Client, PartnerCode = code, AttachedAt = now, AttachedBy = user.Email });
        }

        await db.SaveChangesAsync(ct);
        foreach (var move in moves)
        {
            await audit.LogAsync(user, AuditActions.PartnerAttach, AuditEntityTypes.Client, move.Client, new AuditContext
            {
                EntityName = known[move.Client].Name,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Partner_Attach), partner.Name,
                    move.From is { } from ? string.Format(CultureInfo.InvariantCulture, Messages.AuditText_Partner_Moved, from) : "")
            });
        }

        return (await GetAllAsync(ct)).First(p => p.Code == code);
    }

    public async Task<PartnerDto> DetachAsync(string code, string client, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var partner = await db.Partners.FirstOrDefaultAsync(p => p.Code == code, ct) ?? throw NotFound(code);
        var link = await db.ClientPartners.FirstOrDefaultAsync(l => l.ClientCode == client && l.PartnerCode == code, ct)
                   ?? throw ApiException.NotFound(F(Messages.Partners_Error_NotAttached, client));
        db.ClientPartners.Remove(link);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.PartnerDetach, AuditEntityTypes.Client, client, new AuditContext
        {
            EntityName = client, Detail = AuditDetail.Of(nameof(Messages.AuditText_Partner_Detach), client, partner.Name)
        });
        return (await GetAllAsync(ct)).First(p => p.Code == code);
    }

    public async Task DeleteAsync(string code, string? confirm, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Partners.FirstOrDefaultAsync(p => p.Code == code, ct) ?? throw NotFound(code);
        // Records still only in the registry (like the partner page): the link of a removed record goes away with the partner.
        var clients = (await GetAllAsync(ct)).First(p => p.Code == code).Clients.Count;
        var groups = (await db.ClientDirectoryGroups.AsNoTracking().Where(g => g.ScopeType == (int)PortalScopeType.Partner).Select(g => g.ScopeCode).ToListAsync(ct))
            .Count(s => string.Equals(s, code, StringComparison.OrdinalIgnoreCase));
        if (ClientPartnerRules.DeleteBlock(row.Name, clients, groups) is { } block)
            throw ApiException.Conflict(block);
        if (!ClientPartnerRules.DeleteConfirmed(row.Code, confirm))
            throw ApiException.Validation(F(Messages.Partners_Error_ConfirmName, row.Code));
        db.Partners.Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.PartnerDelete, AuditEntityTypes.Partner, row.Code, new AuditContext
        {
            EntityName = row.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Partner_Deleted), row.Name, row.Code)
        });
    }

    public async Task<IReadOnlyList<ServerClassItem>> SetServerClassesAsync(string clientCode, ServerClassesRequest request, AppUser user, CancellationToken ct)
    {
        if (request.Items.Count == 0)
            throw ApiException.Validation(Messages.Partners_Error_NoItems);
        var client = (await registry.GetAllAsync(ct)).FirstOrDefault(c => c.Code == clientCode)
                     ?? throw ApiException.NotFound(F(Messages.Partners_Error_ClientUnknown, clientCode));
        var datacenter = await datacenters.GetAsync(client.DatacenterId, ct)
                         ?? throw ApiException.NotFound(F(Messages.Partners_Error_ClientUnknown, clientCode));
        // Only the machines of the client pool (read from the inventory); a value outside the list is refused.
        var pool = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate && string.Equals(g.Pool, client.Pool, StringComparison.Ordinal))
            .ToDictionary(g => g.VmId);
        foreach (var item in request.Items)
        {
            if (!pool.ContainsKey(item.VmId))
                throw ApiException.Validation(F(Messages.Partners_Error_VmNotInClient, item.VmId));
            if ((item.Environment is { } e && !Enum.IsDefined(e)) || (item.Role is { } r && !Enum.IsDefined(r)))
                throw ApiException.Validation(Messages.Partners_Error_Value);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = request.Items.Select(i => i.VmId).ToList();
        var rows = await db.ServerClasses.Where(s => s.DatacenterId == client.DatacenterId && ids.Contains(s.VmId)).ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var item in request.Items.DistinctBy(i => i.VmId))
        {
            var row = rows.FirstOrDefault(r => r.VmId == item.VmId);
            if (row is null)
            {
                row = new ServerClassRow { DatacenterId = client.DatacenterId, VmId = item.VmId };
                db.ServerClasses.Add(row);
            }

            row.Environment = (int?)item.Environment;
            row.Role = (int?)item.Role;
            row.UpdatedAt = now;
            row.UpdatedBy = user.Email;
        }

        await db.SaveChangesAsync(ct);
        var summary = string.Join(", ", request.Items.Select(i => $"{pool[i.VmId].Name} = {ClientPartnerRules.ClassLabel(i.Environment, i.Role)}"));
        await audit.LogAsync(user, AuditActions.ClientServerClasses, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Partner_Classes), request.Items.Count, summary)
        });
        return request.Items;
    }

    public async Task<IReadOnlyDictionary<int, ServerClass>> GetClassesAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ServerClasses.AsNoTracking().Where(s => s.DatacenterId == datacenterId)
            .ToDictionaryAsync(s => s.VmId, s => new ServerClass((ServerEnvironment?)s.Environment, (ServerRole?)s.Role), ct);
    }

    public async Task<ClientPartnerRef?> PartnerOfAsync(string clientCode, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await (from l in db.ClientPartners.AsNoTracking()
                      join p in db.Partners.AsNoTracking() on l.PartnerCode equals p.Code
                      where l.ClientCode == clientCode
                      select new ClientPartnerRef(p.Code, p.Name)).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> PartnerByClientAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ClientPartners.AsNoTracking().ToDictionaryAsync(l => l.ClientCode, l => l.PartnerCode, StringComparer.Ordinal, ct);
    }

    private async Task<IReadOnlyList<GuestSummary>?> TryGuestsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await inventory.GetGuestsAsync(datacenter, ct);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private Task LogSavedAsync(AppUser user, string action, PartnerRow row) =>
        audit.LogAsync(user, action, AuditEntityTypes.Partner, row.Code, new AuditContext
        {
            EntityName = row.Name,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Partner_Saved), row.Name, row.Code, row.Pool is null ? "-" : $"{row.DatacenterId}/{row.Pool}")
        });

    private static PartnerDto ToDto(PartnerRow row, IReadOnlyDictionary<string, string> names, IEnumerable<ClientPartnerRow> links, IReadOnlySet<string> registered) => new()
    {
        Code = row.Code, Name = row.Name, DatacenterId = row.DatacenterId, Pool = row.Pool,
        DatacenterName = row.DatacenterId is { } id ? names.GetValueOrDefault(id) : null,
        Clients = ClientPartnerRules.Members(row.Code, links.Select(l => (l.ClientCode, l.PartnerCode)), registered)
    };

    private static PartnerUpsertRequest Normalize(PartnerUpsertRequest request) => request with
    {
        Code = request.Code.Trim(), Name = request.Name.Trim(),
        DatacenterId = TextRules.NullIfBlank(request.DatacenterId),
        Pool = TextRules.NullIfBlank(request.Pool)
    };

    private static ApiException NotFound(string code) =>
        ApiException.NotFound(F(Messages.Partners_Error_NotFound, code));
}
