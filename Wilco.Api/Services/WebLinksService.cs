using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Kept links of an access point: generation date and targets (nodes or datastores).</summary>
public sealed record StoredWebLinks(DateTimeOffset GeneratedAt, IReadOnlyList<WebLinkTargetDto> Targets);

/// <summary>
///     Generation and storage of the web links of a datacenter or PBS server, without rights checking (adding an access point,
///     catch-up, regeneration requested by an administrator): the nodes and their IP (GET /cluster/status) or the datastores
///     (GET /admin/datastore) are read once, then kept. The Web links page only reads what is kept.
/// </summary>
public interface IWebLinksStore
{
    /// <summary>Reads the targets from Proxmox again and keeps them (Proxmox error passed up as is, nothing is changed then).</summary>
    Task<StoredWebLinks> GenerateAsync(DatacenterRecord endpoint, CancellationToken ct);

    /// <summary>Like <see cref="GenerateAsync" />, without ever failing: false (and a trace) if the access point did not answer.</summary>
    Task<bool> TryGenerateAsync(DatacenterRecord endpoint, CancellationToken ct);

    /// <summary>Generates the links of the access points that do not have any yet (added before this feature, or unreachable when added).</summary>
    Task GenerateMissingAsync(CancellationToken ct);

    /// <summary>Kept links, by access point identifier (those that have none are absent).</summary>
    Task<IReadOnlyDictionary<string, StoredWebLinks>> ReadAsync(IReadOnlyCollection<string> endpointIds, CancellationToken ct);
}

/// <summary>Web links page: what the caller can open, without reading Proxmox; regeneration on demand.</summary>
public interface IWebLinksService
{
    /// <summary>
    ///     Datacenters read in full (the interface address is only given to them) then PBS servers (with their reading), each with its
    ///     kept links.
    /// </summary>
    Task<IReadOnlyList<EndpointLinksDto>> GetAsync(AppUser user, CancellationToken ct);

    /// <summary>Reads the nodes or datastores of an access point again (a node added to the cluster, a datastore created) and keeps them.</summary>
    Task<EndpointLinksDto> RegenerateAsync(string endpointId, AppUser user, CancellationToken ct);
}

internal sealed class WebLinksStore(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IProxmoxClientFactory clients,
    TimeProvider time,
    ILogger<WebLinksStore> logger) : IWebLinksStore
{
    public async Task<StoredWebLinks> GenerateAsync(DatacenterRecord endpoint, CancellationToken ct)
    {
        var reader = clients.CreateReader(endpoint);
        var targets = endpoint.Kind == EndpointKind.Pbs
            ? WebLinkTargets.Datastores(await DatastoresAsync(reader, ct))
            : WebLinkTargets.Nodes(await reader.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct));
        var generatedAt = time.GetUtcNow();

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.WebLinks.FirstOrDefaultAsync(l => l.EndpointId == endpoint.Id, ct);
        if (row is null)
        {
            row = new WebLinksRow { EndpointId = endpoint.Id };
            db.WebLinks.Add(row);
        }

        row.GeneratedAt = generatedAt;
        row.TargetsJson = WebLinkTargets.Serialize(targets);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Liens web de {Endpoint} générés : {Count} cible(s)", endpoint.Name, targets.Count);
        return new StoredWebLinks(generatedAt, targets);
    }

    public async Task<bool> TryGenerateAsync(DatacenterRecord endpoint, CancellationToken ct)
    {
        try
        {
            await GenerateAsync(endpoint, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreachable, missing right, access point deleted in the meantime: retried by the catch-up (WebLinksBackfill).
            logger.LogInformation("Liens web de {Endpoint} non générés : {Message}", endpoint.Name, ex.Message);
            return false;
        }
    }

    public async Task GenerateMissingAsync(CancellationToken ct)
    {
        List<(string Id, EndpointKind Kind)> missing;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            missing = (await db.Endpoints.Where(e => !db.WebLinks.Any(l => l.EndpointId == e.Id))
                    .Select(e => new { e.Id, e.Kind })
                    .ToListAsync(ct))
                .Select(e => (e.Id, e.Kind))
                .ToList();
        }

        foreach (var (id, kind) in missing)
        {
            var record = kind == EndpointKind.Pbs ? await pbsServers.GetAsync(id, ct) : await datacenters.GetAsync(id, ct);
            if (record is not null)
                await TryGenerateAsync(record, ct);
        }
    }

    public async Task<IReadOnlyDictionary<string, StoredWebLinks>> ReadAsync(IReadOnlyCollection<string> endpointIds, CancellationToken ct)
    {
        if (endpointIds.Count == 0)
            return new Dictionary<string, StoredWebLinks>(StringComparer.Ordinal);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.WebLinks.AsNoTracking().Where(l => endpointIds.Contains(l.EndpointId)).ToListAsync(ct);
        return rows.ToDictionary(r => r.EndpointId, r => new StoredWebLinks(r.GeneratedAt, WebLinkTargets.Deserialize(r.TargetsJson)),
            StringComparer.Ordinal);
    }

    /// <summary>Datastores the token sees: the datastore list, otherwise their usage.</summary>
    private static async Task<IEnumerable<string>> DatastoresAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return (await reader.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct)).Select(d => d.Store);
        }
        catch (ApiException)
        {
            return (await reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct)).Select(u => u.Store);
        }
    }
}

internal sealed class WebLinksService(
    IDatacenterService datacenters,
    IPbsServerService pbsServers,
    IDatacenterRepository datacenterRecords,
    IPbsServerRepository pbsRecords,
    IWebLinksStore store) : IWebLinksService
{
    public async Task<IReadOnlyList<EndpointLinksDto>> GetAsync(AppUser user, CancellationToken ct)
    {
        // PBS servers: the list is empty without reading them (on "all"). No Proxmox read here: the active URL comes from the
        // connection check, the targets from the database.
        var endpoints = (await datacenters.GetAllAsync(user, ct)).Where(WebLinks.HasUi).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Concat((await pbsServers.GetAllAsync(user, ct)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase))
            .ToList();
        var stored = await store.ReadAsync([.. endpoints.Select(e => e.Id)], ct);
        return endpoints.Select(e => ToDto(e, stored.GetValueOrDefault(e.Id))).ToList();
    }

    public async Task<EndpointLinksDto> RegenerateAsync(string endpointId, AppUser user, CancellationToken ct)
    {
        var record = await datacenterRecords.GetAsync(endpointId, ct) ?? await pbsRecords.GetAsync(endpointId, ct)
                     ?? throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, endpointId));
        // The caller's scope first: an access point they do not see answers 404 without Proxmox being read again or its links rewritten.
        var endpoint = record.Kind == EndpointKind.Pbs ? await pbsServers.GetAsync(record.Id, user, ct) : await datacenters.GetAsync(record.Id, user, ct);
        return ToDto(endpoint, await store.GenerateAsync(record, ct));
    }

    private static EndpointLinksDto ToDto(DatacenterDto endpoint, StoredWebLinks? stored) =>
        new() { Endpoint = endpoint, GeneratedAt = stored?.GeneratedAt, Targets = stored?.Targets ?? [] };
}

/// <summary>
///     Catch-up of the web links: at startup, then at the pace of the connection check ("proxmox.ping.intervalle" setting), the
///     access points without links (added before this feature, or unreachable when added) are generated as soon as they answer. Once
///     generated, they are not read again (except "Regenerate").
/// </summary>
internal sealed class WebLinksBackfill(IWebLinksStore store, ISettingsService settings, TimeProvider time, ILogger<WebLinksBackfill> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await store.GenerateMissingAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Rattrapage des liens web en échec");
            }

            await Task.Delay(TimeSpan.FromSeconds(settings.GetInteger(DashboardSettings.PingSeconds)), time, stoppingToken);
        }
    }
}
