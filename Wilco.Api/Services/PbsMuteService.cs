using System.Diagnostics;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Silent PBS: classified cause, "Power on" through the management card declared on the PBS page, "Restart the service"
///     through the maintenance SSH key. The card is a row of <c>node_management_cards</c> under the PBS name (server id, node "localhost"), its
///     password in the vault (never returned). Every write is armed (arming veto of the BMC clients and of the SSH key) and audited, failure
///     included.
/// </summary>
public interface IPbsMuteService
{
    /// <summary>Cause of the silence and management card: read-only (the power is read on the card if it answers).</summary>
    Task<PbsMuteDto> ReadAsync(string serverId, CancellationToken ct);

    /// <summary>
    ///     Starts the powered-off server through its card; refused without a card, with a silent card or a host already on. Audit 3111.
    /// </summary>
    Task<PbsMuteDto> PowerOnAsync(string serverId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Restarts <c>proxmox-backup</c> and <c>proxmox-backup-proxy</c> through the SSH key ("pbs-service-restart" verb). Audit 3154.
    /// </summary>
    Task RestartServiceAsync(string serverId, AppUser user, CancellationToken ct);

    /// <summary>Declares the PBS management card (password in the vault; empty: kept). Audit 3155.</summary>
    Task<PbsMuteDto> SaveCardAsync(string serverId, ManagementCardRequest request, AppUser user, CancellationToken ct);
}

internal sealed class PbsMuteService(NodeSshService ssh, IProxmoxClientFactory clients, NodeFirmwareSteps firmware, IIpmiClient ipmi, IRedfishClient redfish,
    IDbContextFactory<WilcoDbContext> contexts, IEncryptionService encryption, ICoffreSecrets coffre,
    Microsoft.Extensions.Options.IOptions<Wilco.Api.Configuration.WilcoOptions> options, IAuditService audit, TimeProvider time, HealthAfterChange afterChange, ILogger<PbsMuteService> logger,
    EndpointUrlRules urls, PbsModules modules) : IPbsMuteService
{
    private const string CardNode = NodeSshRules.PbsNode;

    private async Task<DatacenterRecord> ServerAsync(string serverId, CancellationToken ct)
    {
        var server = await ssh.GetEndpointAsync(serverId, ct);
        return server.Kind == EndpointKind.Pbs ? server : throw ApiException.NotFound(F(Messages.Error_Pbs_NotFound, serverId));
    }

    public async Task<PbsMuteDto> ReadAsync(string serverId, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        string? error = null;
        try
        {
            await clients.CreateReader(server).GetAsync<PveVersion>("version", ct: ct);
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        var row = await firmware.CardAsync(server.Id, CardNode, ct);
        var dto = new PbsMuteDto { ServerId = server.Id, Name = server.Name, Cause = error is null ? PbsMuteCauses.Unknown : PbsMuteRules.Classify(error), Error = error };
        if (row is null)
            return dto with { CanRestartService = true };
        var card = ToDto(row);
        try
        {
            var (power, canOn) = await ReadPowerAsync(server, row, ct);
            var (on, restart) = PbsMuteRules.Gestures(true, power);
            return dto with { Card = card, Power = power, CanPowerOn = on && canOn, CanRestartService = restart };
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            logger.LogInformation("Carte de gestion du PBS {Server} illisible : {Message}", server.Name, ex.Message);
            return dto with { Card = card, CardError = ex.Message, CanRestartService = true };
        }
    }

    private async Task<(HostPowerState Power, bool CanPowerOn)> ReadPowerAsync(DatacenterRecord server, NodeManagementCardRow row, CancellationToken ct)
    {
        if (row.Kind == ManagementCardKind.Ipmi)
        {
            var power = await ipmi.PowerAsync(firmware.IpmiTarget(server, row), ct);
            return (power, power == HostPowerState.Off);
        }

        var reading = await firmware.ReadAsync(firmware.Target(server, row), withInventory: false, ct);
        return (reading.Power, reading.Reset is { } reset && NodeHardwareRules.CanPowerOn(reading.Power, reset.Allowed));
    }

    public async Task<PbsMuteDto> PowerOnAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        var context = new AuditContext { EntityName = server.Name, Datacenter = server };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var row = await firmware.CardAsync(server.Id, CardNode, ct) ?? throw ApiException.InvalidState(F(Messages.Sante_Gestes2_Pbs_NoCard, server.Name));
            AuditDetail details;
            if (row.Kind == ManagementCardKind.Ipmi)
            {
                var target = firmware.IpmiTarget(server, row);
                if (await ipmi.PowerAsync(target, ct) != HostPowerState.Off)
                    throw ApiException.InvalidState(F(Messages.Hardware_NotOff, server.Name));
                await ipmi.ControlAsync(target, true, user, ct);
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Chassis), "power up", target.Host, target.Port);
            }
            else
            {
                var target = firmware.Target(server, row);
                var reading = await firmware.ReadAsync(target, withInventory: false, ct);
                if (reading.Power != HostPowerState.Off)
                    throw ApiException.InvalidState(F(Messages.Hardware_NotOff, server.Name));
                if (reading.Reset is not { } reset || !NodeHardwareRules.CanPowerOn(reading.Power, reset.Allowed))
                    throw ApiException.InvalidState(F(Messages.Hardware_NoPowerOn, server.Name));
                await redfish.PostAsync(target, reset.Target, new Dictionary<string, string> { ["ResetType"] = "On" }, user, ct);
                details = AuditDetail.Of(nameof(Messages.AuditText_Hw_Reset), "On", NodeHardwareRules.KindName(row.Kind), row.Address);
            }

            await audit.LogAsync(user, AuditActions.PbsPowerOn, AuditEntityTypes.PbsServer, server.Id, context with { Detail = details, Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.PbsPowerOn, AuditEntityTypes.PbsServer, server.Id,
                context with { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_NodeSsh_Refused), ex.Message), Duration = stopwatch.Elapsed });
            throw;
        }
        catch (Exception ex) when (ex is RedfishException or IpmiException)
        {
            await audit.LogAsync(user, AuditActions.PbsPowerOn, AuditEntityTypes.PbsServer, server.Id, context with { Success = false, Details = ex.Message, Duration = stopwatch.Elapsed });
            throw ApiException.ConnectorUnavailable(ex.Message);
        }

        afterChange.Request(server.Id);
        return await ReadAsync(serverId, ct);
    }

    public async Task RestartServiceAsync(string serverId, AppUser user, CancellationToken ct)
    {
        var server = await ServerAsync(serverId, ct);
        if (await modules.PlaceToChangeAsync(user, server, ct) is not null)
        {
            await RestartByModuleAsync(server, user, ct);
            afterChange.Request(server.Id);
            return;
        }

        // Arming and audit (3154, success and failure): those of the SSH key (NodeSshRules.Modifies).
        var run = await ssh.RunAsync(server, CardNode, NodeSshCommand.PbsServiceRestart, user, _ => Task.CompletedTask, ct);
        if (!run.Success)
            throw ApiException.InvalidState(run.Error ?? server.Name);
        afterChange.Request(server.Id);
    }

    // The SSH key audits itself: by the module, the same entry is written here.
    private async Task RestartByModuleAsync(DatacenterRecord server, AppUser user, CancellationToken ct)
    {
        var context = new AuditContext { EntityName = server.Name, Datacenter = server };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await modules.WriteAsync(user, server, new PbsOrder.Asked("server.restart-service", new { }),
                () => throw ApiException.InvalidState(F(Messages.Docker_NotByModule, server.Name)), ct);
            await audit.LogAsync(user, AuditActions.PbsServiceRestart, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
        {
            await audit.LogAsync(user, AuditActions.PbsServiceRestart, AuditEntityTypes.PbsServer, server.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    public async Task<PbsMuteDto> SaveCardAsync(string serverId, ManagementCardRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = await ServerAsync(serverId, ct);
        // The card address sets where its password goes at the next "Power on": armed like every write of a production server.
        await clients.EnsureArmedAsync(server, user, OperationCodes.ForAudit(AuditActions.PbsManagementCard, AuditEntityTypes.PbsServer), ct);
        var saved = await firmware.CardAsync(server.Id, CardNode, ct);
        if (NodeHardwareValidator.Validate(request, saved is null ? null : ToDto(saved)) is { } error)
            throw ApiException.Validation(error);
        // Same rule as the card of a node: never the loopback, a link-local or metadata (the password would go there).
        await urls.EnsureHostAllowedAsync(request.Kind == ManagementCardKind.Ipmi
            ? NodeHardwareRules.IpmiEndpointOf(request.Address)?.Host
            : NodeHardwareRules.RootOf(request.Address)?.Host, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.NodeManagementCards.FirstOrDefaultAsync(c => c.DatacenterId == server.Id && c.Node == CardNode, ct);
            // Password entered: to the vault once the database has accepted the row, before the commit (NodeHardwareService.SaveCardAsync).
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var typed = !string.IsNullOrEmpty(request.Password);
            var password = typed ? options.Value.VaultBackToDatabase ? encryption.Encrypt(request.Password!)! : "" : row?.Password ?? "";

            if (row is null)
            {
                row = new NodeManagementCardRow { DatacenterId = server.Id, Node = CardNode, Address = request.Address.Trim(), Username = request.Username.Trim(), Password = password };
                db.NodeManagementCards.Add(row);
            }

            if (!NodeHardwareRules.SameDestination(row.Kind, row.Address, request.Kind, request.Address))
                (row.CertificateFingerprint, row.CertificatePinnedAt, row.PresentedFingerprint, row.PresentedAt) = (null, null, null, null);
            (row.Kind, row.Address, row.Username, row.Password, row.UpdatedAt, row.UpdatedBy) =
                (request.Kind, request.Address.Trim(), request.Username.Trim(), password, time.GetUtcNow(), user.Email);
            await db.SaveChangesAsync(ct);
            if (typed)
                coffre.WriteCard(server.Id, CardNode, request.Kind, request.Address.Trim(), request.Password!);
            await transaction.CommitAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.PbsManagementCard, AuditEntityTypes.PbsServer, server.Id, new AuditContext
        {
            EntityName = server.Name, Datacenter = server,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Hw_Added), NodeHardwareRules.KindName(request.Kind), request.Address.Trim(), request.Username.Trim(),
                AuditDetail.Of(string.IsNullOrEmpty(request.Password) ? nameof(Messages.AuditText_Hw_PasswordKept) : nameof(Messages.AuditText_Hw_PasswordChanged)))
        });
        return await ReadAsync(serverId, ct);
    }

    private ManagementCardDto ToDto(NodeManagementCardRow row) => new()
    {
        DatacenterId = row.DatacenterId, Node = row.Node, Kind = row.Kind, Address = row.Address, Username = row.Username,
        HasPassword = !string.IsNullOrEmpty(row.Password) || coffre.Lire(CleSecret.DeLaCarte(row.DatacenterId, row.Node)) is { Length: > 0 },
        UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy, CertificateFingerprint = row.CertificateFingerprint, CertificatePinnedAt = row.CertificatePinnedAt
    };
}
