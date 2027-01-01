using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     The servers of wilco that are of the product of a module: those to link to it by hand, and the way back of those it serves. SECURITY. Only those that the
///     caller may change from their own form, as the link itself asks: the page of the modules does not open them.
/// </summary>
internal sealed class ProductServers(
    ModuleLinks links, TakeBackCommand back, IAccessContext access, IInventoryService inventory, IDbContextFactory<WilcoDbContext> contexts)
{
    /// <summary>What to type on the server of wilco for each one that this module serves.</summary>
    public Task<IReadOnlyList<ModuleWayBackDto>> WaysBackAsync(string id, CancellationToken ct) => ModuleErrors.OfAsync<IReadOnlyList<ModuleWayBackDto>>(async () =>
    {
        var product = (await links.Hub.FindAsync(id, ct)).Module.Declared.Product;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var given = await db.ModulePlaces.AsNoTracking().Where(p => p.Kind == product && p.Module == id).Select(p => p.Record).ToListAsync(ct);
        var ways = new List<ModuleWayBackDto>();
        foreach (var server in (await OfProductAsync(db, product, ct)).Where(s => given.Contains(s.Record)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            ways.Add(new ModuleWayBackDto(server.Name, ModulePlaces.WayBackCommands(product, server.Record), (await back.FindAsync(product, server.Record, ct)).Left));
        return ways;
    });

    /// <summary>
    ///     Those that no module serves: never given to one, or given to one that is gone. The module only gives a name for its place, wilco the address of its
    ///     server: the person compares.
    /// </summary>
    public Task<IReadOnlyList<ModuleFreeServerDto>> FreeAsync(string id, CancellationToken ct) => ModuleErrors.OfAsync<IReadOnlyList<ModuleFreeServerDto>>(async () =>
    {
        var product = (await links.Hub.FindAsync(id, ct)).Module.Declared.Product;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var all = await OfProductAsync(db, product, ct);
        if (all.Count == 0)
            return all;
        var given = await db.ModulePlaces.AsNoTracking().Where(p => p.Kind == product).ToListAsync(ct);
        var linked = (await links.Hub.AllAsync(ct)).Where(v => v.Module.IsLinked).ToList();
        var served = given.Where(g => linked.Any(v => v.Module.Id == g.Module && v.Protections.ContainsKey(g.Place))).Select(g => g.Record).ToHashSet(StringComparer.Ordinal);
        return [.. all.Where(s => !served.Contains(s.Record)).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    });

    private async Task<IReadOnlyList<ModuleFreeServerDto>> OfProductAsync(WilcoDbContext db, string product, CancellationToken ct) => product switch
    {
        ModuleServers.Pbs when access.Scope(Capabilities.Datacenters).IsEverything => await db.Endpoints.AsNoTracking().Where(e => e.Kind == EndpointKind.Pbs)
            .Select(e => new ModuleFreeServerDto(e.Id, e.Name, e.ApiUrl, db.ActionSchedules.Count(s => s.TargetKind == PlanTargetKind.Pbs && s.TargetId == e.Id)))
            .ToListAsync(ct),
        ModuleServers.HaProxy or ModuleServers.Traefik when access.Scope(Capabilities.IntegrationsManage).IsEverything => [.. (await db.ReverseProxies.AsNoTracking().ToListAsync(ct))
            .Where(p => Enum.TryParse<ReverseProxyKind>(p.Kind, out var kind) && ProxyModules.ProductOf(kind) == product).Select(p => new ModuleFreeServerDto(p.Id, p.Name, p.Address, 0))],
        ModuleServers.Docker when !access.Scope(Capabilities.VmConfig).IsEmpty => await DockerAsync(db, ct),
        _ => []
    };

    private async Task<IReadOnlyList<ModuleFreeServerDto>> DockerAsync(WilcoDbContext db, CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.VmConfig);
        var hosts = await db.DockerHosts.AsNoTracking().Select(h => new { h.DatacenterId, h.VmId, h.Address }).ToListAsync(ct);
        var schedules = await db.ActionSchedules.AsNoTracking().Where(s => s.TargetKind == PlanTargetKind.Docker).Select(s => new { s.DatacenterId, s.TargetId }).ToListAsync(ct);
        var found = new List<ModuleFreeServerDto>();
        foreach (var group in hosts.GroupBy(h => h.DatacenterId))
        {
            var guests = await GuestsAsync(group.Key, ct);
            foreach (var host in group)
            {
                var guest = guests.FirstOrDefault(g => g.VmId == host.VmId);
                if (!scope.CoversGuest(host.DatacenterId, host.VmId, guest?.Pool))
                    continue;
                var number = host.VmId.ToString(CultureInfo.InvariantCulture);
                found.Add(new ModuleFreeServerDto($"{host.DatacenterId}/{number}", guest?.Name ?? $"VM {number}", host.Address,
                    schedules.Count(s => s.DatacenterId == host.DatacenterId && s.TargetId == number)));
            }
        }

        return found;
    }

    // For their names and their pools: an unreachable datacenter leaves the numbers, to whoever has the whole datacenter or this VM.
    private async Task<IReadOnlyList<GuestSummary>> GuestsAsync(string datacenter, CancellationToken ct)
    {
        try
        {
            return await inventory.GetGuestsAsync(await inventory.GetDatacenterAsync(datacenter, ct), ct);
        }
        catch (Exception unread) when (unread is ApiException or HttpRequestException)
        {
            return [];
        }
    }
}
