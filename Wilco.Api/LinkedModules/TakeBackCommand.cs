using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.LinkedModules;

/// <summary><c>modules take-back</c>, typed on the server of wilco once it has stopped: what was done, and what is left to do, in words.</summary>
internal sealed class TakeBackCommand(ModulePlaces places, IDbContextFactory<WilcoDbContext> contexts, IPbsServerRepository pbs)
{
    /// <param name="arguments">After <c>modules</c>.</param>
    /// <param name="ct">Stops it.</param>
    public async Task<(int Exit, string Said)> RunAsync(string[] arguments, CancellationToken ct)
    {
        if (arguments is not ["take-back", var kind, var record])
            return (1, $"{Messages.Module_Back_Usage}{await GivenAsync(ct)}");
        var (name, left) = await FindAsync(kind, record, ct);
        if (await places.TakeBackAsync(kind, record, ct))
            return (0, $"{F(Messages.Module_Back_Done, name ?? $"{kind} {record}")}\n{left}".TrimEnd());
        return (1, name is null ? $"{F(Messages.Module_Back_Unknown, $"{kind} {record}")}{await GivenAsync(ct)}" : F(Messages.Module_Back_Here, name));
    }

    /// <summary>The name of this server, null if wilco does not have it; and what its module had alone.</summary>
    public async Task<(string? Name, string? Left)> FindAsync(string kind, string record, CancellationToken ct)
    {
        if (kind == ModuleServers.Pbs)
            return await pbs.GetAsync(record, ct) is { } server
                ? (server.Name, server.TokenSecret.Length == 0 ? F(Messages.Module_Back_Secret, server.TokenId) : null)
                : (null, null);
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (kind == ModuleServers.Docker)
            return ((await db.DockerHosts.AsNoTracking().ToListAsync(ct)).Find(h => $"{h.DatacenterId}/{h.VmId.ToString(CultureInfo.InvariantCulture)}" == record)?.Address,
                Messages.Module_Back_Key);
        var proxy = await db.ReverseProxies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == record, ct);
        return proxy is not null && Enum.TryParse<ReverseProxyKind>(proxy.Kind, out var product) && ProxyModules.ProductOf(product) == kind
            ? (proxy.Name, kind == ModuleServers.HaProxy ? Messages.Module_Back_Key
                : proxy is { Username: { } account, Secret: null } ? F(Messages.Module_Back_Password, account) : null)
            : (null, null);
    }

    /// <summary>The command of each server that a module keeps: whoever mistyped it finds it there.</summary>
    private async Task<string> GivenAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var given = await db.ModulePlaces.AsNoTracking().OrderBy(p => p.Kind).ThenBy(p => p.Record).ToListAsync(ct);
        return given.Count == 0 ? "" : $"\n{Messages.Module_Back_Given}\n{string.Join('\n', given.Select(p => ModulePlaces.WayBack(p.Kind, p.Record)))}";
    }
}
