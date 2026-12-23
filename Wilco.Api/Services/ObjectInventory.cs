using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Objects that wilco knows, taken from the inventory (never typed): for the object picker and to mark "not found" a group
///     member that the inventory no longer knows. Readings already done elsewhere (cached inventory, pools, ISO, SDN), no new call.
/// </summary>
internal interface IObjectInventory
{
    /// <summary>
    ///     Objects of a nature (null: all those of the picker, ISO and networks included) of a datacenter (null: all). An unreachable
    ///     datacenter gives nothing.
    /// </summary>
    Task<IReadOnlyList<ObjectSearchResultDto>> SearchAsync(ObjectMemberType? type, string? datacenterId, bool fresh, CancellationToken ct);

    /// <summary>
    ///     Members that the inventory no longer knows ("not found"); a nature not read (datacenter unreachable, read refused) or that cannot be
    ///     read again (bridge, VLAN, PBS, profile, lab, client) is never marked.
    /// </summary>
    Task<IReadOnlySet<(ObjectMemberType Type, string Id)>> MissingAsync(IReadOnlyList<ObjectGroupMemberDto> members,
        IReadOnlyDictionary<string, ObjectGroupDto> groups, CancellationToken ct);
}

internal sealed class ObjectInventory(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IIsoService isos,
    ISdnService sdn,
    IMemoryCache cache,
    ISettingsService settings,
    ILogger<ObjectInventory> logger) : IObjectInventory
{
    /// <summary>Natures read again for "not found".</summary>
    private static readonly ObjectMemberType[] _Checked =
    [
        ObjectMemberType.Node, ObjectMemberType.Vm, ObjectMemberType.DockerHost, ObjectMemberType.Template, ObjectMemberType.Pool,
        ObjectMemberType.Storage, ObjectMemberType.Iso, ObjectMemberType.Network
    ];

    public async Task<IReadOnlyList<ObjectSearchResultDto>> SearchAsync(ObjectMemberType? type, string? datacenterId, bool fresh, CancellationToken ct)
    {
        IReadOnlySet<ObjectMemberType> types = type is { } one
            ? new HashSet<ObjectMemberType> { one }
            : ObjectGroupRules.Searchable.Where(t => t != ObjectMemberType.Group).ToHashSet();
        var found = new List<ObjectSearchResultDto>();
        // Reading kept for the time of the "securite.droits.objets-cache" setting: the object picker made 46 to 57 Proxmox calls per request.
        foreach (var datacenter in (await datacenters.GetAllAsync(ct)).Where(d => datacenterId is null || d.Id == datacenterId))
            found.AddRange((await ReadKeptAsync(datacenter, types, fresh, ct)).Objects);
        return found;
    }

    public async Task<IReadOnlySet<(ObjectMemberType Type, string Id)>> MissingAsync(IReadOnlyList<ObjectGroupMemberDto> members,
        IReadOnlyDictionary<string, ObjectGroupDto> groups, CancellationToken ct)
    {
        var missing = new HashSet<(ObjectMemberType, string)>();
        foreach (var member in members)
            if ((member.Type == ObjectMemberType.Group && !groups.ContainsKey(member.Id))
                || (member.Type is ObjectMemberType.Datacenter && !groups.ContainsKey(ObjectGroupRules.BuiltInId(member.Id))))
                missing.Add((member.Type, member.Id));

        var all = await datacenters.GetAllAsync(ct);
        foreach (var byDatacenter in members.Where(m => _Checked.Contains(m.Type) && Checkable(m)).GroupBy(ObjectGroupRules.DatacenterOf))
        {
            if (byDatacenter.Key is null)
                continue;
            if (all.FirstOrDefault(d => d.Id == byDatacenter.Key) is not { } datacenter)
            {
                // Datacenter deleted: its objects are not found.
                missing.UnionWith(byDatacenter.Select(m => (m.Type, m.Id)));
                continue;
            }

            var (objects, read) = await ReadKeptAsync(datacenter, byDatacenter.Select(m => m.Type == ObjectMemberType.DockerHost ? ObjectMemberType.Vm : m.Type).ToHashSet(), false, ct);
            var known = objects.Select(o => (o.Type, o.Id)).ToHashSet();
            foreach (var member in byDatacenter)
            {
                var type = member.Type == ObjectMemberType.DockerHost ? ObjectMemberType.Vm : member.Type;
                if (read.Contains(type) && !known.Contains((type, member.Id)))
                    missing.Add((member.Type, member.Id));
            }
        }

        return missing;
    }

    /// <summary>
    ///     Page of a group: each opening read ISO and SDN again (35 Proxmox calls); the full reading of a datacenter is kept
    ///     for the time of the setting, each nature read once then taken from memory.
    /// </summary>
    private async Task<(List<ObjectSearchResultDto> Objects, HashSet<ObjectMemberType> Read)> ReadKeptAsync(DatacenterRecord datacenter,
        IReadOnlySet<ObjectMemberType> types, bool fresh, CancellationToken ct)
    {
        var seconds = settings.GetInteger(RightsSettings.ObjectReadCacheSeconds);
        if (seconds <= 0)
            return await ReadAsync(datacenter, types, ct);
        var objects = new List<ObjectSearchResultDto>();
        var read = new HashSet<ObjectMemberType>();
        foreach (var type in types)
        {
            // Inventory generation in the key: a created or deleted VM (inventory invalidated) is no longer served from memory; "Refresh" reads again.
            // ISO and networks do not depend on it; each action on a VM made them be read again (55 Proxmox calls, 1.8 s for the group list).
            var key = (nameof(ObjectInventory), datacenter.Id, type, FollowsInventory(type) ? inventory.Generation(datacenter.Id) : 0);
            if (fresh || !cache.TryGetValue(key, out (List<ObjectSearchResultDto> Objects, bool Read) kept))
            {
                var reread = await ReadAsync(datacenter, new HashSet<ObjectMemberType> { type }, ct);
                kept = ([.. reread.Objects.Where(o => o.Type == type)], reread.Read.Contains(type));
                // A failed reading is not kept: the next one tries again.
                if (kept.Read)
                    cache.Set(key, kept, TimeSpan.FromSeconds(seconds));
            }

            objects.AddRange(kept.Objects);
            if (kept.Read)
                read.Add(type);
        }

        return (objects, read);
    }

    /// <summary>
    ///     Natures taken from the inventory (kept until its next change); ISO and networks, read separately, kept for the time of the setting.
    /// </summary>
    private static bool FollowsInventory(ObjectMemberType type) => type is not (ObjectMemberType.Iso or ObjectMemberType.Network);

    /// <summary>A network is read again if it is an SDN zone or a VNet; a bridge or a VLAN never.</summary>
    private static bool Checkable(ObjectGroupMemberDto member) =>
        !member.Id.EndsWith("/" + ObjectGroupRules.Wildcard, StringComparison.Ordinal)
        && (member.Type != ObjectMemberType.Network || member.Id.Split('/') is { Length: 2 or 3 } parts && parts[1] != AccessRules.LocalNetworkZone);

    /// <summary>Objects of these natures in a datacenter, and the natures actually read (a failed reading is not among them).</summary>
    private async Task<(List<ObjectSearchResultDto> Objects, HashSet<ObjectMemberType> Read)> ReadAsync(DatacenterRecord datacenter,
        IReadOnlySet<ObjectMemberType> types, CancellationToken ct)
    {
        var objects = new List<ObjectSearchResultDto>();
        var read = new HashSet<ObjectMemberType>();
        var dc = datacenter.Id;
        if (types.Contains(ObjectMemberType.Datacenter))
        {
            objects.Add(new ObjectSearchResultDto(ObjectMemberType.Datacenter, dc, datacenter.Name, null));
            read.Add(ObjectMemberType.Datacenter);
        }

        if (types.Contains(ObjectMemberType.Vm) || types.Contains(ObjectMemberType.Template) || types.Contains(ObjectMemberType.Pool))
            await TryAsync(datacenter, "VM", async () =>
            {
                var guests = await inventory.GetGuestsAsync(datacenter, ct);
                foreach (var guest in guests.Where(g => g.IsTemplate ? types.Contains(ObjectMemberType.Template) : types.Contains(ObjectMemberType.Vm)))
                    objects.Add(new ObjectSearchResultDto(guest.IsTemplate ? ObjectMemberType.Template : ObjectMemberType.Vm, AccessRules.VmScopeId(dc, guest.VmId),
                        $"{guest.Name} ({guest.VmId})", datacenter.Name));
                read.Add(ObjectMemberType.Vm);
                read.Add(ObjectMemberType.Template);
                if (!types.Contains(ObjectMemberType.Pool))
                    return;
                // Pools from /pools (an empty pool only appears there) and those of the inventory, like the choice of a "pool" scope.
                var pools = await clients.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct);
                foreach (var pool in pools.Select(p => p.PoolId).Concat(guests.Select(g => g.Pool).OfType<string>()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal))
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Pool, AccessRules.PoolScopeId(dc, pool), pool, datacenter.Name));
                read.Add(ObjectMemberType.Pool);
            });
        if (types.Contains(ObjectMemberType.Storage))
            await TryAsync(datacenter, "stockages", async () =>
            {
                foreach (var storage in (await inventory.GetStoragesAsync(datacenter, ct)).Select(s => s.Storage).Distinct(StringComparer.Ordinal))
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Storage, AccessRules.StorageScopeId(dc, storage), storage, datacenter.Name));
                read.Add(ObjectMemberType.Storage);
            });
        if (types.Contains(ObjectMemberType.Node))
            await TryAsync(datacenter, "nœuds", async () =>
            {
                foreach (var node in await inventory.GetNodesAsync(datacenter, ct))
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Node, AccessRules.NodeScopeId(dc, node.Name), node.Name, datacenter.Name));
                read.Add(ObjectMemberType.Node);
            });
        if (types.Contains(ObjectMemberType.Iso))
            await TryAsync(datacenter, "ISO", async () =>
            {
                foreach (var iso in (await isos.GetFilesAsync(dc, ct)).DistinctBy(f => f.VolId))
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Iso, AccessRules.IsoScopeId(dc, iso.VolId), iso.Name, $"{iso.Storage} · {datacenter.Name}"));
                read.Add(ObjectMemberType.Iso);
            });
        if (types.Contains(ObjectMemberType.Network))
            await TryAsync(datacenter, "SDN", async () =>
            {
                var page = await sdn.GetPageAsync(dc, ct);
                if (page.Error is not null)
                    return;
                foreach (var zone in page.Zones)
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Network, AccessRules.NetworkScopeId(dc, zone.Name), zone.Name, datacenter.Name));
                foreach (var vnet in page.Vnets)
                    objects.Add(new ObjectSearchResultDto(ObjectMemberType.Network, AccessRules.NetworkScopeId(dc, vnet.Zone, vnet.Name),
                        string.IsNullOrEmpty(vnet.Alias) ? vnet.Name : $"{vnet.Name} ({vnet.Alias})", $"{vnet.Zone} · {datacenter.Name}"));
                read.Add(ObjectMemberType.Network);
            });
        return (objects, read);
    }

    /// <summary>Reading of a datacenter: unreachable or refused, it gives nothing (and nothing is marked not found).</summary>
    private async Task TryAsync(DatacenterRecord datacenter, string what, Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation("Objets de {Datacenter} ({What}) illisibles : {Message}", datacenter.Name, what, ex.Message);
        }
    }
}
