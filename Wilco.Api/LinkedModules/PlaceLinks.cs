using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Contrats.Modules;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Gives a server that wilco reaches itself to a place that its module has already. SECURITY. The module only gives the name of a place: it must read there
///     what wilco reads on the server, or a person says that they are the same. Nothing is written before.
/// </summary>
internal sealed class PlaceLinks(FunctionGuard guard, ModuleLinks links, ModulePlaces places, PlaceTrials trials, ArmingProofs armings, SignedChanges signatures,
    ISettingsService settings, ModuleService modules, IDockerService docker, IReverseProxyStore proxies, IPbsServerRepository backups, IProxmoxClientFactory clients,
    IJobRunner jobs, ILogger<PlaceLinks> logger)
{
    private sealed record Server(string Kind, string Record, string Name, string Address);

    public Task<ModulePlaceLinkedDto> LinkAsync(AppUser user, ModulePlaceLinkRequest request, CancellationToken ct) => ModuleErrors.OfAsync(async () =>
    {
        await EnsureAllowedAsync(request, ct);
        var server = await ServerAsync(request, ct);
        var view = (await links.Hub.AllAsync(ct)).FirstOrDefault(v => v.Module.IsLinked && v.Protections.ContainsKey(request.Place))
                   ?? throw new ModuleRefusedException(ModuleErrorCodes.UnknownPlace);
        if (view.Module.Declared.Product != server.Kind)
            throw ApiException.Validation(Messages.Module_Place_OtherProduct);
        if (!await places.IsFreeAsync(server.Kind, server.Record, view.Module.Id, request.Place, ct))
            throw NotFree();
        EnsureIdle(server);
        await EnsureSameAsync(user, server, view, request, ct);
        await EnsureDecidedAsync(user, server, view, request, ct);

        // Decided: it goes to its end even if the caller leaves.
        if (!await places.LinkAsync(server.Kind, server.Record, view.Module.Id, request.Place, CancellationToken.None))
            throw NotFree();
        var linked = request.ForgetSecret ? await ForgetAsync(server) : new ModulePlaceLinkedDto(false, null);
        await modules.LogAsync(user, AuditActions.Update, view.Module.Id, view.Module.Name,
            AuditDetail.Of(nameof(Messages.AuditText_Module_PlaceLinked), server.Name, LabelOf(view, request.Place), view.Module.Name) + " · "
            + AuditDetail.Of(linked.SecretForgotten ? nameof(Messages.AuditText_Module_SecretForgotten) : nameof(Messages.AuditText_Module_SecretKept)));
        return linked;
    });

    /// <summary>The right that opens the form of this very server. A kind that nobody knows is asked the widest one.</summary>
    private Task EnsureAllowedAsync(ModulePlaceLinkRequest request, CancellationToken ct)
    {
        var record = request.Record.Split('/', 2);
        return guard.CheckAsync(request.Kind switch
        {
            ModuleServers.Docker => new FunctionAttribute(Capabilities.VmConfig) { Check = FunctionCheck.Guest },
            ModuleServers.HaProxy or ModuleServers.Traefik => new FunctionAttribute(Capabilities.IntegrationsManage) { Check = FunctionCheck.Everything },
            _ => new FunctionAttribute(Capabilities.Datacenters) { Check = FunctionCheck.Everything }
        }, name => name == "vmId" ? record[^1] : record[0], "POST /api/modules/places/link", ct);
    }

    private async Task<Server> ServerAsync(ModulePlaceLinkRequest request, CancellationToken ct)
    {
        switch (request.Kind)
        {
            case ModuleServers.Pbs:
                var pbs = await backups.GetAsync(request.Record, ct) ?? throw ApiException.NotFound(Text(Messages.Error_Pbs_NotFound, request.Record));
                return new Server(request.Kind, pbs.Id, pbs.Name, pbs.ApiUrl);
            case ModuleServers.Docker:
                var parts = request.Record.Split('/', 2);
                if (!int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                    throw ApiException.NotFound(Text(Messages.Docker_HostUnknown, request.Record));
                var host = await docker.GetHostAsync(parts[0], vmId, ct);
                return new Server(request.Kind, FormattableString.Invariant($"{host.DatacenterId}/{host.VmId}"), host.VmName, host.Address);
            case ModuleServers.HaProxy or ModuleServers.Traefik:
                var proxy = (await proxies.GetAllAsync(ct)).FirstOrDefault(p => p.Id == request.Record && ProxyModules.ProductOf(p.Kind) == request.Kind)
                            ?? throw ApiException.NotFound(Messages.Error_Proxy_NotFound);
                return new Server(request.Kind, proxy.Id, proxy.Name, proxy.Address);
            default:
                throw ApiException.Validation(Messages.Module_Place_OtherProduct);
        }
    }

    // A job that wilco makes by itself is refused its next order as soon as the server has a module: it would stop halfway. A reverse proxy has none.
    private void EnsureIdle(Server server)
    {
        var running = jobs.GetRecent().FirstOrDefault(j => !j.IsFinished && server.Kind switch
        {
            ModuleServers.Pbs => j.DatacenterId == server.Record,
            ModuleServers.Docker => server.Record.Split('/') is [var datacenter, var vm] && j.Origin == DockerRules.HostUrl(datacenter, int.Parse(vm, CultureInfo.InvariantCulture)),
            _ => false
        });
        if (running is not null)
            throw ApiException.Conflict(Text(Messages.Module_Place_Working, server.Name, running.Title));
    }

    private async Task EnsureSameAsync(AppUser user, Server server, ModuleView view, ModulePlaceLinkRequest request, CancellationToken ct)
    {
        var trial = await trials.ReadAsync(user, server.Kind, server.Record, request.Place, ct);
        var place = LabelOf(view, request.Place);
        if (trial.Sameness == Sameness.Other)
            throw new ApiException(ModuleErrorCodes.OtherServer, Text(Messages.Module_Place_OtherServer, server.Name, place), StatusCodes.Status409Conflict);
        if (trial.Sameness == Sameness.Unproven && !request.Confirmed)
        {
            throw new ApiException(ModuleErrorCodes.PlaceUnproven, Text(Messages.Module_Place_Unproven, server.Name, server.Address, place, view.Module.Name),
                StatusCodes.Status409Conflict,
                context: JsonSerializer.Serialize(new ModulePlaceUnprovenDto(server.Name, server.Address, view.Module.Name, place, trial.Address), JsonSerializerOptions.Web));
        }
    }

    /// <summary>Signed where a passkey is asked, for this very link; otherwise by a person armed on this server.</summary>
    private async Task EnsureDecidedAsync(AppUser user, Server server, ModuleView view, ModulePlaceLinkRequest request, CancellationToken ct)
    {
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey) || view.Proof == ProofBy.Passkey)
        {
            signatures.Require(user, $"module-place {server.Kind} {server.Record} {view.Module.Id} {request.Place}"
                                     + (request.Confirmed ? " confirmed" : "") + (request.ForgetSecret ? " forget-secret" : ""));
        }
        else if (!await armings.IsArmedToLinkAsync(user, server.Kind, server.Record, Protection.Test, ct))
            throw ApiException.Locked(server.Kind is ModuleServers.Pbs or ModuleServers.Docker ? Text(Messages.Module_Place_Unarmed, server.Name) : Messages.Error_Module_Unarmed, server.Name);
        // What the module holds as a production is not handed to a test server without the arming of a production.
        else if (!await armings.IsArmedToLinkAsync(user, server.Kind, server.Record, view.Protections[request.Place], ct))
            throw ApiException.Locked(Messages.Error_Module_Unarmed, view.Module.Name);
    }

    /// <summary>The link is made: what goes wrong here is told, never undone.</summary>
    private async Task<ModulePlaceLinkedDto> ForgetAsync(Server server)
    {
        if (server.Kind is ModuleServers.Docker or ModuleServers.HaProxy)
            return new ModulePlaceLinkedDto(false, Messages.Module_Place_SharedKey);
        try
        {
            if (server.Kind == ModuleServers.Pbs)
            {
                await backups.ForgetSecretAsync(server.Record, CancellationToken.None);
                clients.Evict(server.Record);
            }
            else
                await proxies.ForgetSecretAsync(server.Record, CancellationToken.None);
            return new ModulePlaceLinkedDto(true, null);
        }
        catch (Exception error)
        {
            logger.LogError(error, "{Kind} {Record}: linked to its module, but its secret could not be erased", server.Kind, server.Record);
            return new ModulePlaceLinkedDto(false, Messages.Module_Place_SecretLeft);
        }
    }

    private static string LabelOf(ModuleView view, string place) => view.Module.Declared.Places.FirstOrDefault(p => p.Id == place)?.Label ?? place;

    private static ApiException NotFree() => new(ModuleErrorCodes.PlaceNotFree, Messages.Module_Place_NotFree, StatusCodes.Status409Conflict);

    private static string Text(string format, params object?[] values) => string.Format(CultureInfo.CurrentCulture, format, values);
}
