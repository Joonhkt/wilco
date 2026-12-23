using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Collection of the task archive (<see cref="TaskArchiveRules" />): for each online node of each datacenter and for each
///     PBS server, the running tasks first (GET …/tasks, source=active or running=1: a finished task not yet filed by Proxmox is
///     kept, the running ones hold back the cursor), then the new ones since the last pass (since), then going back to the
///     older ones (until), slice by slice (start, limit), resumed after a cut. Name of the targeted VM kept at collection time,
///     except for the tasks of a former VM with the same VMID (up to its deletion). Read-only; tasks too old removed
///     ("Task history: retention", 0: never).
/// </summary>
public interface ITaskArchiveCollector
{
    Task CollectAllAsync(CancellationToken ct);
    Task CollectAsync(DatacenterRecord endpoint, CancellationToken ct);
}

internal sealed class TaskArchiveCollector(
    IDatacenterRepository repository,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ITaskArchiveStore store,
    ISettingsService settings,
    TimeProvider time,
    ILogger<TaskArchiveCollector> logger) : ITaskArchiveCollector
{
    private delegate Task<IReadOnlyList<TaskDto>> PageReader(TaskArchiveRequest request, CancellationToken ct);

    private int PageSize => (int)Math.Max(1, settings.GetInteger(TasksSettings.ArchivePageSize));

    public async Task CollectAllAsync(CancellationToken ct)
    {
        foreach (var endpoint in (await repository.GetAllAsync(ct)).Concat(await pbsServers.GetAllAsync(ct)))
        {
            try
            {
                await CollectAsync(endpoint, ct);
            }
            // An unreadable datacenter (offline, token refused) does not prevent the following ones; its cursor stays where it was.
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Archive des tâches : {Endpoint} non lu ({Message})", endpoint.Name, ex.Message);
            }
        }

        if (TaskArchiveRules.PurgeBefore(settings.GetInteger(TasksSettings.ArchiveDays), time.GetUtcNow()) is { } before
            && await store.PurgeAsync(before, ct) is var purged and > 0)
            logger.LogInformation("Archive des tâches : {Count} tâches d'avant le {Before:d} retirées", purged, before);
    }

    public async Task CollectAsync(DatacenterRecord endpoint, CancellationToken ct)
    {
        var reader = clients.CreateReader(endpoint);
        if (endpoint.Kind == EndpointKind.Pbs)
        {
            await CollectNodeAsync(endpoint, "localhost",
                async (request, token) => await ReadPbsAsync(reader, endpoint, Query(request), token),
                async token => await ReadPbsAsync(reader, endpoint, new Dictionary<string, string?> { ["running"] = "1", ["limit"] = Limit() }, token),
                ct);
            return;
        }

        var nodes = (await inventory.GetNodesAsync(endpoint, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        var names = await NamesAsync(endpoint, ct);
        var destroys = (await store.LastDestroysAsync(endpoint, ct)).ToList();
        foreach (var node in nodes)
        {
            try
            {
                await CollectNodeAsync(endpoint, node,
                    async (request, token) => Named(await ReadPveAsync(reader, endpoint, node, Query(request), token), names, destroys),
                    async token => Named(await ReadPveAsync(reader, endpoint, node, new Dictionary<string, string?> { ["source"] = "active", ["limit"] = Limit() }, token),
                        names, destroys),
                    ct);
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogInformation("Archive des tâches : nœud {Node} de {Datacenter} non lu ({Message})", node, endpoint.Name, ex.Message);
            }
        }
    }

    /// <summary>One node (<see cref="TaskArchiveRules.CollectAsync" />): its cursor read again, then kept as the collection goes.</summary>
    private async Task CollectNodeAsync(DatacenterRecord endpoint, string node, PageReader read, Func<CancellationToken, Task<IReadOnlyList<TaskDto>>> active,
        CancellationToken ct)
    {
        var before = await store.GetCursorAsync(endpoint.Id, node, ct);
        var cursor = await TaskArchiveRules.CollectAsync(before, PageSize, time.GetUtcNow().ToUnixTimeSeconds(), active, (request, token) => read(request, token),
            async (tasks, token) => await store.AddAsync(endpoint.Id, tasks, token), (c, token) => store.SaveCursorAsync(endpoint.Id, node, c, token), ct);
        if (cursor.BackfillDone && !before.BackfillDone)
            logger.LogInformation("Archive des tâches : {Node} de {Endpoint} lu jusqu'au bout de ce que Proxmox garde (depuis le {Oldest:d})", node, endpoint.Name,
                cursor.Oldest is { } oldest ? DateTimeOffset.FromUnixTimeSeconds(oldest) : null);
    }

    private string Limit() => PageSize.ToString(CultureInfo.InvariantCulture);

    private static Dictionary<string, string?> Query(TaskArchiveRequest request)
    {
        var query = new Dictionary<string, string?>
        {
            ["start"] = request.Start.ToString(CultureInfo.InvariantCulture), ["limit"] = request.Limit.ToString(CultureInfo.InvariantCulture)
        };
        if (request.Since is { } since)
            query["since"] = since.ToString(CultureInfo.InvariantCulture);
        if (request.Until is { } until)
            query["until"] = until.ToString(CultureInfo.InvariantCulture);
        return query;
    }

    private static async Task<IReadOnlyList<TaskDto>> ReadPveAsync(ProxmoxClient reader, DatacenterRecord datacenter, string node,
        Dictionary<string, string?> query, CancellationToken ct) =>
        [.. (await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node)}/tasks", query, ct)).Where(t => t.Upid is not null)
            .Select(t => TaskQueryService.ToDto(datacenter, t))];

    private static async Task<IReadOnlyList<TaskDto>> ReadPbsAsync(ProxmoxClient reader, DatacenterRecord server, Dictionary<string, string?> query,
        CancellationToken ct) =>
        [.. (await reader.GetAsync<List<PbsTaskListItem>>("nodes/localhost/tasks", query, ct)).Where(t => t.Upid is not null)
            .Select(t => PbsService.ToTaskDto(server, t))];

    /// <summary>
    ///     Name of the targeted VM, that of the inventory at collection time; not for a task of a former VM with the same VMID (up to its
    ///     deletion, known to the archive or read in the same slice).
    /// </summary>
    private static IReadOnlyList<TaskDto> Named(IReadOnlyList<TaskDto> page, IReadOnlyDictionary<int, string> names, List<TaskDto> destroys)
    {
        destroys.AddRange(page.Where(t => GuestTaskHistory.IsSuccessfulDestroy(t) && t.TargetId is not null));
        var upids = page.Select(t => t.Upid).ToHashSet(StringComparer.Ordinal);
        var known = destroys.Where(d => !upids.Contains(d.Upid)).DistinctBy(d => d.Upid, StringComparer.Ordinal);
        return
        [
            .. GuestTaskHistory.NameCurrentGuests(page.Concat(known),
                    t => GuestTaskHistory.NameIn(t, names))
                .Where(t => upids.Contains(t.Upid))
        ];
    }

    private async Task<IReadOnlyDictionary<int, string>> NamesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        }
        catch (Exception ex) when (ex is Exceptions.ApiException or HttpRequestException)
        {
            logger.LogDebug("Archive des tâches de {Datacenter} : noms des VM illisibles ({Message})", datacenter.Name, ex.Message);
            return new Dictionary<int, string>();
        }
    }
}
