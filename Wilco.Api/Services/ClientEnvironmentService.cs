using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Detected clients: the VLANs of the zones (client addressing plan) of the client datacenters, their pools, machines and
///     backups read from Proxmox, compared with the OpenTofu state read from Terrakube (<see cref="ClientEnvironmentRules" />). No write
///     to Proxmox or Terrakube. "Resume" only creates the registry record, datacenter armed, recorded (refusals included).
/// </summary>
public interface IClientEnvironmentService
{
    /// <summary>Clients of all the client datacenters; an unreadable datacenter is noted, the others shown.</summary>
    Task<DetectedClientsDto> DetectAsync(CancellationToken ct);

    /// <summary>The client of a page as detected (Network block of the page); Proxmox unreadable: the error propagates.</summary>
    Task<ClientEnvironmentDto> GetForClientAsync(ClientDto client, CancellationToken ct);

    /// <summary>Creates the record of a detected client, nothing else; 404 unknown, 403 not armed, 409 already in the registry or without a
    /// pool.</summary>
    Task<ClientDto> TakeOverAsync(ClientTakeOverRequest request, AppUser user, CancellationToken ct);
}

internal sealed class ClientEnvironmentService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory proxmox,
    IClientRegistry registry,
    ITerrakubeClient terrakube,
    IGatusClient gatus,
    IAuditService audit,
    IArmingService arming,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ClientEnvironmentService> logger) : IClientEnvironmentService
{
    public async Task<DetectedClientsDto> DetectAsync(CancellationToken ct)
    {
        var records = await ClientDatacentersAsync(ct);
        var (configured, states, error, _) = await StatesAsync(ct);
        var known = await registry.GetAllAsync(ct);
        var probes = await ProbeCodesAsync(ct);
        var labo = await LaboAsync(ct);
        var plan = settings.ClientNetwork();
        var found = new List<DetectedClientDto>();
        var notes = new List<string>();
        foreach (var datacenter in records)
        {
            try
            {
                found.AddRange(ClientEnvironmentRules.Detect(plan, await ReadAsync(plan, datacenter, labo, ct), states, known, probes, records.Count == 1));
            }
            catch (ApiException ex)
            {
                notes.Add($"{datacenter.Name} : {ex.Message}");
            }
        }

        return new DetectedClientsDto
        {
            Clients = found, NextFreeCc = ClientEnvironmentRules.NextFreeCc(found.Select(c => c.Cc)), Datacenters = [.. records.Select(d => d.ToRef())],
            Zones = [.. plan.Zones.Select(z => z.Name)], TerrakubeConfigured = configured, TerrakubeError = error, Notes = notes
        };
    }

    public async Task<ClientEnvironmentDto> GetForClientAsync(ClientDto client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        var records = await ClientDatacentersAsync(ct);
        var (configured, states, error, namesWorkspaces) = await StatesAsync(ct);
        if (records.FirstOrDefault(d => d.Id == client.DatacenterId) is not { } datacenter)
            return new ClientEnvironmentDto { TerrakubeConfigured = configured, TerrakubeError = ErrorForOne(error, namesWorkspaces, null) };
        // Two stages: the client no. of the record's pool first (without subnets), then the subnets of its VLANs only.
        var labo = await LaboAsync(ct);
        var probes = await ProbeCodesAsync(ct);
        var plan = settings.ClientNetwork();
        var first = ClientEnvironmentRules.Detect(plan, await ReadAsync(plan, datacenter, labo, ct, _ => false), states, [client], probes, records.Count == 1)
            .FirstOrDefault(c => c.RegistryCode == client.Code);
        var detected = first is null
            ? null
            : ClientEnvironmentRules.Detect(plan, await ReadAsync(plan, datacenter, labo, ct, v => plan.ParseTag(v.Tag)?.Cc == first.Cc), states, [client], probes,
                records.Count == 1).FirstOrDefault(c => c.RegistryCode == client.Code);
        return new ClientEnvironmentDto { Client = detected, TerrakubeConfigured = configured, TerrakubeError = ErrorForOne(error, namesWorkspaces, detected) };
    }

    /// <summary>
    ///     What to say to whoever sees one client: never the name of the workspace of another. Its own state read: the others are not its business.
    /// </summary>
    internal static string? ErrorForOne(string? error, bool namesWorkspaces, DetectedClientDto? client) =>
        !namesWorkspaces ? error : client?.Workspace is null ? Messages.Terrakube_Error_SomeStates : null;

    public async Task<ClientDto> TakeOverAsync(ClientTakeOverRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var records = await ClientDatacentersAsync(ct);
        var datacenter = records.FirstOrDefault(d => d.Id == request.DatacenterId)
                         ?? throw ApiException.Validation(Messages.Clients_Validation_Datacenter);
        var cc = request.Cc.ToString("00", CultureInfo.InvariantCulture);

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.ClientTakeOver, AuditEntityTypes.Client, $"n° {cc}", new AuditContext
            {
                EntityName = $"n° {cc}", Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_TakeOverRefused), cc, refusal.Message)
            });
            return refusal;
        }

        if (!arming.IsArmed(user.ArmingId, datacenter))
            throw await RefuseAsync(ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name));
        var (_, states, _, _) = await StatesAsync(ct);
        var known = await registry.GetAllAsync(ct);
        var plan = settings.ClientNetwork();
        var client = ClientEnvironmentRules.Detect(plan, await ReadAsync(plan, datacenter, await LaboAsync(ct), ct), states, known, null, records.Count == 1)
            .FirstOrDefault(c => c.Cc == request.Cc);
        if (client is null)
            throw await RefuseAsync(ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_Error_NotFound, cc, datacenter.Name)));
        if (client.RegistryCode is { } code)
            throw await RefuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientTakeOver_Error_Known, cc, code)));
        if (client.TakeOverBlocker is { } blocker)
            throw await RefuseAsync(ApiException.Conflict(blocker));

        var row = new ClientRow
        {
            Code = client.SuggestedCode!, Name = client.Name, DatacenterId = datacenter.Id, Pool = client.Pool!, Active = true, CreatedAt = time.GetUtcNow(),
            CreatedBy = user.Email
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.Clients.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                logger.LogInformation(ex, "Reprise du client n° {Cc} en conflit", cc);
                throw await RefuseAsync(ApiException.Conflict(Messages.Clients_Error_ImportConflict));
            }
        }

        var vlans = string.Join(", ", client.Vlans.Where(v => v.Vnet is not null).Select(v => v.Tag.ToString(CultureInfo.InvariantCulture)));
        await audit.LogAsync(user, AuditActions.ClientTakeOver, AuditEntityTypes.Client, row.Code, new AuditContext
        {
            EntityName = row.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_TakeOver), cc, vlans.Length == 0 ? "—" : vlans, row.Pool,
                client.Machines.Count.ToString(CultureInfo.InvariantCulture), client.Workspace ?? "—")
        });
        logger.LogInformation("Client n° {Cc} repris au registre sous le code {Code} par {User}", cc, row.Code, user.Email);
        return row.ToDto(datacenter.Name);
    }

    /// <summary>Client datacenters ("Client datacenters" parameter), by name.</summary>
    private async Task<IReadOnlyList<DatacenterRecord>> ClientDatacentersAsync(CancellationToken ct)
    {
        var setting = settings.GetText(ClientsSettings.Datacenters);
        return [.. (await datacenters.GetAllAsync(ct)).Where(d => ClientRules.IsClientDatacenter(setting, d.Name)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>OpenTofu states: Terrakube not set up = none; unreachable or an unreadable workspace = message, the rest is kept.</summary>
    private async Task<(bool Configured, IReadOnlyList<OpenTofuState> States, string? Error, bool NamesWorkspaces)> StatesAsync(CancellationToken ct)
    {
        if (!await terrakube.IsConfiguredAsync(ct))
            return (false, [], null, false);
        try
        {
            var read = await terrakube.GetStatesAsync(ct);
            return (true, read.States, read.Errors.Count == 0 ? null : string.Join(Words.Semicolon, read.Errors), read.Errors.Count > 0);
        }
        catch (ApiException ex)
        {
            return (true, [], ex.Message, false);
        }
    }

    /// <summary>Codes of the clients that have a probe; null without Gatus (probes then never count as missing).</summary>
    private async Task<IReadOnlySet<string>?> ProbeCodesAsync(CancellationToken ct)
    {
        if (!await gatus.IsConfiguredAsync(ct))
            return null;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.Probes.AsNoTracking().Select(p => p.ClientCode).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    private async Task<LaboSettingsRow?> LaboAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LaboSettings.AsNoTracking().FirstOrDefaultAsync(ct);
    }

    /// <summary>
    ///     Client VNets, pools, machines and backup tasks of a datacenter, and the subnets of the VNets selected by
    ///     <paramref name="subnetsOf" /> (all by default), read a few at a time; Proxmox unreadable: the error propagates.
    /// </summary>
    private async Task<ClientDatacenterRead> ReadAsync(ClientNetworkPlan plan, DatacenterRecord datacenter, LaboSettingsRow? labo, CancellationToken ct,
        Func<SdnVnetDto, bool>? subnetsOf = null)
    {
        var reader = proxmox.CreateReader(datacenter);
        var vnets = SdnParsers.Vnets(await reader.GetAsync<JsonElement>("cluster/sdn/vnets", ct: ct)).Where(v => plan.ParseTag(v.Tag) is not null).ToList();
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var subnets = await Task.WhenAll(vnets.Where(v => subnetsOf?.Invoke(v) ?? true).Select(async vnet =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return SdnParsers.Subnets(vnet.Name, await reader.GetAsync<JsonElement>($"cluster/sdn/vnets/{Uri.EscapeDataString(vnet.Name)}/subnets", ct: ct));
            }
            finally
            {
                gate.Release();
            }
        }));
        var pools = await reader.GetAsync<List<PvePoolListItem>>("pools", ct: ct);
        var jobs = await reader.GetAsync<List<PveBackupJob>>("cluster/backup", ct: ct);
        IReadOnlyList<string> excluded = labo is { DatacenterId: { } dc } && dc == datacenter.Id ? ["labo", labo.Pool] : ["labo"];
        return new ClientDatacenterRead(datacenter.ToRef(), vnets, [.. subnets.SelectMany(s => s)], [.. pools.Select(p => (p.PoolId, p.Comment))],
            await inventory.GetGuestsAsync(datacenter, ct), [.. jobs.Select(j => j.ToInfo())], excluded);
    }
}
