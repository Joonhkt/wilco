using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     The object groups, read by "What … has rights to": the storage of groups (tables, CRUD) replaces
///     <see cref="NoObjectGroupSource" />; without it, no group exists and only the rights on "all", a datacenter, a pool, a VM or a client
///     are explained.
/// </summary>
public interface IObjectGroupSource
{
    /// <summary>All object groups (identifier → group).</summary>
    Task<IReadOnlyDictionary<string, ObjectGroupDto>> GetAllAsync(CancellationToken ct);
}

/// <summary>No object group (before the storage is wired).</summary>
internal sealed class NoObjectGroupSource : IObjectGroupSource
{
    public Task<IReadOnlyDictionary<string, ObjectGroupDto>> GetAllAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, ObjectGroupDto>>(new Dictionary<string, ObjectGroupDto>());
}

/// <summary>"What … has rights to" and proposals of the "Give rights" wizard: reads the data, the computation is in the pure core.</summary>
public interface IAccessExplainService
{
    /// <summary>A person ("user:&lt;id&gt;", external identifier) or a group of people ("group:&lt;id&gt;").</summary>
    Task<AccessExplanationDto> ExplainAsync(string principalId, CancellationToken ct);

    /// <summary>Storages, networks and ISOs of a VM pool: same name (ticked), or used by its VMs (unticked).</summary>
    Task<SuggestionsDto> SuggestAsync(string datacenterId, string pool, CancellationToken ct);
}

internal sealed class AccessExplainService(IDbContextFactory<WilcoDbContext> contexts, IAccessResolver access, IRoleCatalog roles, IDatacenterRepository datacenters,
    IObjectGroupSource objectGroups, IInventoryService inventory, IGuestOperationsService guests, IIsoService isos, IProxmoxClientFactory clients,
    ISettingsService settings, ILogger<AccessExplainService> logger, IObjectInventory? objects = null)
    : IAccessExplainService
{
    public async Task<AccessExplanationDto> ExplainAsync(string principalId, CancellationToken ct)
    {
        var effective = await access.PreviewAsync(principalId, ct);
        var isGroup = principalId.StartsWith(RightsService.GroupPrincipalPrefix, StringComparison.Ordinal);
        var assignments = new List<ExplainAssignment>();
        if (effective.BreakGlass)
        {
            // Break-glass account: its rights are not rows in the database, they are those the computation gives it by default.
            assignments.AddRange(BreakGlassRules.Assignments(principalId).Select(a => new ExplainAssignment(a, null)));
        }
        else if (effective.Active)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var groupNames = await db.Groups.AsNoTracking().Where(g => effective.GroupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
            var userId = principalId.StartsWith(AccountRules.LocalPrefix, StringComparison.Ordinal) ? principalId[AccountRules.LocalPrefix.Length..]
                : isGroup || await db.Users.AnyAsync(u => u.Id == principalId, ct) ? "" : principalId;
            var rows = await db.RoleAssignments.AsNoTracking()
                .Where(a => (a.PrincipalType == PrincipalType.User && a.PrincipalId == userId)
                            || (a.PrincipalType == PrincipalType.Group && effective.GroupIds.Contains(a.PrincipalId)))
                .ToListAsync(ct);
            assignments.AddRange(rows.Select(r => new ExplainAssignment(RightsService.ToDto(r),
                r.PrincipalType == PrincipalType.Group && !isGroup ? groupNames.GetValueOrDefault(r.PrincipalId) ?? r.PrincipalId : null)));
        }

        var definitions = await roles.GetAsync(ct);
        return AccessRules.Explain(new ExplainInput
        {
            PrincipalId = principalId, DisplayName = effective.DisplayName, IsGroup = isGroup, Assignments = assignments,
            Roles = definitions.ToDictionary(r => r.Key, r => r.Value.Functions, StringComparer.Ordinal),
            RoleNames = definitions.ToDictionary(r => r.Key, r => r.Value.Name, StringComparer.Ordinal),
            ObjectGroups = await WithMissingAsync(await objectGroups.GetAllAsync(ct), ct),
            Datacenters = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal)
        });
    }

    /// <summary>
    ///     Members deleted in Proxmox marked "not found", like the Objects list (the sentence still said they were present).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, ObjectGroupDto>> WithMissingAsync(IReadOnlyDictionary<string, ObjectGroupDto> groups, CancellationToken ct)
    {
        if (objects is null || groups.Count == 0)
            return groups;
        var missing = await objects.MissingAsync([.. groups.Values.SelectMany(g => g.Members)], groups, ct);
        return missing.Count == 0
            ? groups
            : groups.ToDictionary(p => p.Key, p => p.Value with
            {
                Members = [.. p.Value.Members.Select(m => missing.Contains((m.Type, m.Id)) ? m with { NotFound = true } : m)]
            }, StringComparer.Ordinal);
    }

    public async Task<SuggestionsDto> SuggestAsync(string datacenterId, string pool, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var inPool = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => !g.IsTemplate && string.Equals(g.Pool, pool, StringComparison.Ordinal))
            .OrderBy(g => g.VmId).ToList();
        var limit = (int)Math.Clamp(settings.GetInteger(RightsSettings.AssistantMaxVms), 1, 500);
        var usage = new List<SuggestGuest>();
        foreach (var guest in inPool.Take(limit))
            usage.Add(AccessSuggestRules.Usage(guest.VmId, guest.Name, await guests.GetRawConfigAsync(datacenterId, guest.VmId, ct)));
        return AccessRules.Suggest(new SuggestInput
        {
            DatacenterId = datacenterId, DatacenterName = datacenter.Name, Pool = pool, Guests = usage,
            Storages = [.. (await inventory.GetStoragesAsync(datacenter, ct)).Select(s => s.Storage).Distinct(StringComparer.Ordinal)],
            Networks = await NetworksAsync(datacenter, ct),
            Isos = await IsosAsync(datacenterId, ct)
        });
    }

    /// <summary>SDN VNets and their zone; SDN absent or unreadable: none (the bridges of a node are in the "localnetwork" zone).</summary>
    private async Task<IReadOnlyList<SuggestNetwork>> NetworksAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var vnets = NetworkParsers.Vnets(await clients.CreateReader(datacenter).GetAsync<System.Text.Json.JsonElement>("cluster/sdn/vnets", ct: ct));
            return [.. vnets.Where(v => v.Zone is { Length: > 0 }).Select(v => new SuggestNetwork(v.Zone!, v.Name))];
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("VNets SDN de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return [];
        }
    }

    private async Task<IReadOnlyList<string>> IsosAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            return [.. (await isos.GetFilesAsync(datacenterId, ct)).Select(f => f.VolId).Distinct(StringComparer.Ordinal)];
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("ISO de {Datacenter} illisibles : {Message}", datacenterId, ex.Message);
            return [];
        }
    }
}
