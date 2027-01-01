using System.Globalization;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.LinkedModules;

/// <param name="Sameness">Is it the server of the record?</param>
/// <param name="Address">Where the module reaches it, if it says so.</param>
internal sealed record PlaceTrial(Sameness Sameness, string? Address = null);

/// <summary>Before a server is linked by hand: its module reads the place with its own secret, and wilco reads the server as it always did.</summary>
internal sealed class PlaceTrials(ModuleService modules, ProxyModules proxyModules, IDockerService docker, IReverseProxyService proxies, IPbsServerRepository backups,
    IProxmoxClientFactory clients)
{
    private sealed record PbsAddress(string? Address = null);

    private sealed record HostContainers(IReadOnlyList<HostContainer> Containers);

    private sealed record HostContainer(string Id);

    /// <summary>What the module cannot read is an error; what wilco cannot read proves nothing.</summary>
    public Task<PlaceTrial> ReadAsync(AppUser user, string kind, string record, string place, CancellationToken ct) => kind switch
    {
        ModuleServers.Pbs => PbsAsync(user, record, place, ct),
        ModuleServers.Docker => DockerAsync(user, record, place, ct),
        _ => ProxyAsync(user, record, place, ct)
    };

    private async Task<PlaceTrial> PbsAsync(AppUser user, string record, string place, CancellationToken ct)
    {
        var state = await modules.ReadAsync<PbsAddress>(user, place, "server.status", null, ct);
        var stores = (await modules.ReadAsync<PbsStoreRows>(user, place, "datastore.list", null, ct)).Datastores.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var certificate = await OptionalAsync(async () =>
            (await modules.ReadAsync<List<PbsCertificateRow>>(user, place, "server.certificate", null, ct)).Find(c => c.Served)?.Fingerprint, ct);
        var reader = await backups.GetAsync(record, ct) is { } server ? clients.CreateReader(server) : null;
        var here = new PbsSigns(
            await OptionalAsync(async () => (await reader!.GetAsync<List<PveCertificate>>("nodes/localhost/certificates/info", ct: ct)).Find(c => c.Filename == "proxy.pem")?.Fingerprint, ct),
            await OptionalAsync(async () => (await reader!.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct)).Select(s => s.Store).ToHashSet(StringComparer.Ordinal), ct));
        return new PlaceTrial(SameServer.OfPbs(here, new PbsSigns(certificate, stores)), state.Address);
    }

    private async Task<PlaceTrial> DockerAsync(AppUser user, string record, string place, CancellationToken ct)
    {
        var there = (await modules.ReadAsync<HostContainers>(user, place, "host.read", ModuleOrders.Given(new { stats = false }), ct)).Containers;
        var parts = record.Split('/');
        var here = await OptionalAsync(async () => await docker.ReadAsync(parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture), true, ct, user), ct);
        return new PlaceTrial(SameServer.Of(here is { Error: null } ? here.Containers.Select(c => c.Id).ToHashSet(StringComparer.Ordinal) : null,
            there.Select(c => c.Id).ToHashSet(StringComparer.Ordinal)));
    }

    private async Task<PlaceTrial> ProxyAsync(AppUser user, string record, string place, CancellationToken ct)
    {
        var state = await proxyModules.StateAsync(user, place, ct);
        if (state.Read != ReverseProxyReadState.Read)
            throw ModuleErrors.Failed("", state.Error ?? "");
        var there = ReverseProxySites.Group(await proxyModules.RoutesAsync(user, place, ct));
        var here = await OptionalAsync(async () => await proxies.ReadNowAsync(record, ct), ct);
        return new PlaceTrial(SameServer.OfSites(here is { State: ReverseProxyReadState.Read } ? here.Sites : null, there));
    }

    // Whatever keeps it from being read, a person compares.
    private static async Task<T?> OptionalAsync<T>(Func<Task<T?>> read, CancellationToken ct) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
