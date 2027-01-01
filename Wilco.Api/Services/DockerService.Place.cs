using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>The connection of a Docker host that a module keeps, or would keep.</summary>
internal sealed partial class DockerService
{
    /// <summary>A connection that goes to a module.</summary>
    /// <param name="Keeper">The one that receives this new host; null: it has it, and what changed is done there.</param>
    /// <param name="Settings">As the module takes them.</param>
    /// <param name="HostKey">Compared by a person, or the one already kept.</param>
    private sealed record ByModule(string? Keeper, IReadOnlyDictionary<string, object?> Settings, string HostKey);

    public async Task<PlaceOfferDto> PlaceOfferAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var record = PlaceRecord(datacenter.Id, vmId);
        if (await servers.IsGivenAsync(ModuleServers.Docker, record, ct))
            return await servers.OfferAsync(user, ModuleServers.Docker, record, ct);
        // wilco reaches a host that it has already itself, and goes on.
        return await SavedHostAsync(datacenter.Id, vmId, ct) is null ? await servers.OfferAsync(user, ModuleServers.Docker, null, ct) : new PlaceOfferDto();
    }

    public async Task<PlacePrintDto> ProbePlaceAsync(string datacenterId, int vmId, PlaceProbeRequest request, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (address, port) = ModuleServers.HostAndPort(request.Address);
        await EnsureVmAddressAsync(context, address, F(Messages.Docker_Audit_Tried, "-", address, port), user, ct);
        var record = PlaceRecord(context.Datacenter.Id, vmId);
        return await servers.ProbeAsync(user, ModuleServers.Docker,
            request with { Record = await servers.IsGivenAsync(ModuleServers.Docker, record, ct) ? record : null }, ct);
    }

    public async Task<PlaceKeyDto> PlaceKeyAsync(string datacenterId, int vmId, PlaceKeyStep step, AppUser user, CancellationToken ct) =>
        await servers.KeyAsync(user, ModuleServers.Docker, PlaceRecord((await inventory.GetDatacenterAsync(datacenterId, ct)).Id, vmId), step, ct);

    /// <summary>
    ///     A new host goes to the module that keeps the Docker hosts, if there is one; one that a form gave it changes there first. Null: wilco reaches this
    ///     host itself, or its place is in the settings of the module and nothing of it changes.
    /// </summary>
    private async Task<ByModule?> ByModuleAsync(GuestContext context, DockerHostRow? saved, DockerHostRequest request, AppUser user, CancellationToken ct)
    {
        var (address, login, dir) = (request.Address.Trim(), request.User.Trim(), request.StacksDir.Trim().TrimEnd('/'));
        var isSame = IsSame(saved, request);
        string? keeper = null;
        var served = await servers.ServedAsync(user, ModuleServers.Docker, PlaceRecord(context.Datacenter.Id, context.Guest.VmId), ct);
        switch (served)
        {
            case Served.Here:
                if (saved is not null || (keeper = await servers.KeeperAsync(ModuleServers.Docker, request.Module, ct)) is null)
                    return null;
                break;
            case Served.There there:
                // Its module would go on with the old connection, whatever this page shows.
                return saved is null || isSame ? null : throw there.Why;
        }

        var level = request.Access ?? DockerAccessLevel.ReadWrite;
        // SECURITY. The module only knows the machine by this key: a person compared it, or it is the one already kept.
        var kept = IsSameMachine(saved, request) ? saved!.HostKey : null;
        var hostKey = request.HostKey ?? kept;
        if (hostKey is null || (hostKey != kept && !(request.HostKeyConfirmed && user.IsPerson)))
            throw ApiException.Validation(Messages.Module_Reason_FirstContact);
        var settings = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["label"] = context.Guest.Name, ["address"] = address, ["ssh-user"] = login, ["ssh-host-key"] = hostKey, ["ssh-port"] = request.Port,
            ["level"] = level == DockerAccessLevel.Read ? "read" : "write", ["stacks-dir"] = dir
        };
        if (served is Served.Added added && !(isSame && saved!.Access == level && hostKey == kept))
            await servers.ChangeAsync(user, added, settings);
        return new ByModule(keeper, settings, hostKey);
    }

    /// <summary>
    ///     "Try" for a host that a module keeps, or would keep: it shows the host key, and the connection is tried at the save. For one that it does not change
    ///     from here: its own state, and nothing typed is tried. Null: wilco tries itself.
    /// </summary>
    private async Task<DockerTryDto?> TryByModuleAsync(GuestContext context, DockerHostRow? saved, DockerHostRequest request, AppUser user, CancellationToken ct)
    {
        var record = PlaceRecord(context.Datacenter.Id, context.Guest.VmId);
        var served = await servers.ServedAsync(user, ModuleServers.Docker, record, ct);
        if (served is Served.There there)
            return saved is null || IsSame(saved, request) ? new DockerTryDto { HostKey = saved?.HostKey, Error = await servers.TroubleAsync(there, ct) } : throw there.Why;
        if (served is Served.Here && (saved is not null || await servers.KeeperAsync(ModuleServers.Docker, request.Module, ct) is null))
            return null;
        var (address, port) = (request.Address.Trim(), request.Port.ToString(CultureInfo.InvariantCulture));
        var shown = await servers.ProbeAsync(user, ModuleServers.Docker, new PlaceProbeRequest
        {
            Address = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]:{port}" : $"{address}:{port}", Record = served is Served.Here ? null : record,
            Module = request.Module
        }, ct);
        return new DockerTryDto { HostKey = shown.HostKey };
    }

    private static bool IsSameMachine(DockerHostRow? saved, DockerHostRequest request) =>
        saved is not null && string.Equals(saved.Address, request.Address.Trim(), StringComparison.OrdinalIgnoreCase) && saved.Port == request.Port;

    /// <summary>Nothing changes of its connection.</summary>
    private static bool IsSame(DockerHostRow? saved, DockerHostRequest request) => IsSameMachine(saved, request)
        && (saved!.User, saved.StacksDir) == (request.User.Trim(), request.StacksDir.Trim().TrimEnd('/')) && (request.Access ?? saved.Access) == saved.Access;

    private static string PlaceRecord(string datacenterId, int vmId) => $"{datacenterId}/{vmId.ToString(CultureInfo.InvariantCulture)}";

    private async Task<DockerHostRow?> SavedHostAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.DockerHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == datacenterId && h.VmId == vmId, ct);
    }
}
