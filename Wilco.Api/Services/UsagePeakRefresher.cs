using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Background reading of the Proxmox histories for the maxima ("max 24 h"): at startup, then at the configured interval ("Maxima
///     re-read"), and immediately for a datacenter that a page requests before it has been read. Per datacenter: one rrddata per online
///     node, per active storage (once for a shared storage) and per running VM (templates excluded), a few at a time ("Simultaneous
///     maxima reads"). PBS servers: their history (nodes/localhost/rrd) and that of each datastore
///     (admin/datastore/{store}/rrd). Read-only; a refused read leaves the item without a maximum.
/// </summary>
internal sealed class UsagePeakRefresher(
    IDatacenterRepository repository,
    IPbsServerRepository pbsServers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    UsagePeakCache cache,
    ISettingsService settings,
    TimeProvider time,
    ILogger<UsagePeakRefresher> logger,
    IAuditRepository? audit = null,
    GuestCreationCache? creations = null) : BackgroundService
{
    private static readonly Dictionary<string, string?> _Day = new() { ["timeframe"] = "day", ["cf"] = "MAX" };

    private TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(InterfaceSettings.PeakCacheMinutes)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(force: false, stoppingToken);
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            wait.CancelAfter(Interval);
            try
            {
                await cache.Requests.Reader.ReadAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Interval elapsed: re-read of all datacenters whose reading has aged.
            }
        }
    }

    /// <summary>Re-reads the datacenters never read or read longer ago than the configured interval (all with <paramref name="force" />).</summary>
    internal async Task RefreshAsync(bool force, CancellationToken ct)
    {
        try
        {
            var datacenters = await repository.GetAllAsync(ct);
            cache.Keep(datacenters.Select(d => d.Id).ToHashSet(StringComparer.Ordinal));
            var stale = time.GetUtcNow() - Interval + TimeSpan.FromSeconds(5);
            foreach (var datacenter in datacenters.Where(d => force || cache.Get(d.Id) is not { } h || h.ReadAt < stale))
                await IsolatedAsync(datacenter, ReadAsync, ct);

            var servers = await pbsServers.GetAllAsync(ct);
            cache.KeepPbs(servers.Select(s => s.Id).ToHashSet(StringComparer.Ordinal));
            foreach (var server in servers.Where(s => force || cache.GetPbs(s.Id) is not { } h || h.ReadAt < stale))
                await IsolatedAsync(server, ReadPbsAsync, ct);
        }
        // Timeout exceeded (OperationCanceledException outside shutdown) included: an exception escaping from here would stop the API.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Relecture des maxima impossible");
        }
    }

    /// <summary>A failed reading (unexpected response, unreadable secret…) does not prevent that of the following datacenters and PBS.</summary>
    private async Task IsolatedAsync(DatacenterRecord record, Func<DatacenterRecord, CancellationToken, Task> read, CancellationToken ct)
    {
        try
        {
            await read(record, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Maxima de {Name} non relus", record.Name);
        }
    }

    private async Task ReadPbsAsync(DatacenterRecord server, CancellationToken ct)
    {
        var reader = clients.CreateReader(server);

        async Task<List<T>?> Read<T>(string path)
        {
            try
            {
                return await reader.GetAsync<List<T>>(path, _Day, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Historique {Path} du PBS {Server} illisible : {Message}", path, server.Name, ex.Message);
                return null;
            }
        }

        var stores = await Read<PbsDatastoreUsage>("status/datastore-usage");
        if (stores is null)
            return;
        var node = await Read<PbsRrdPoint>("nodes/localhost/rrd") ?? [];
        var datastores = new Dictionary<string, IReadOnlyList<UsageSample>>(StringComparer.Ordinal);
        foreach (var store in stores.Where(s => s.Total is > 0))
        {
            if (await Read<PbsRrdPoint>($"admin/datastore/{Uri.EscapeDataString(store.Store)}/rrd") is { } points)
                datastores[store.Store] = points.Select(p => new UsageSample(p.Time, p.Used, p.Total)).ToList();
        }

        cache.SetPbs(server.Id, new PbsHistory(time.GetUtcNow(), node.Select(p => new UsageSample(p.Time, p.Cpu, p.Cpu is null ? null : 1)).ToList(),
            node.Select(p => new UsageSample(p.Time, p.MemUsed, p.MemTotal)).ToList(), datastores));
    }

    private async Task ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        IReadOnlyList<NodeSummary> nodes;
        IReadOnlyList<StorageSummary> storages;
        IReadOnlyList<GuestSummary> guests;
        try
        {
            nodes = await inventory.GetNodesAsync(datacenter, ct);
            storages = await inventory.GetStoragesAsync(datacenter, ct);
            guests = await inventory.GetGuestsAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Maxima de {Datacenter} non relus : {Message}", datacenter.Name, ex.Message);
            return;
        }

        var reader = clients.CreateReader(datacenter);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(InterfaceSettings.PeakParallelReads)));

        async Task<T?> Read<T>(string path, Func<T, T> map) where T : class
        {
            await gate.WaitAsync(ct);
            try
            {
                return map(await reader.GetAsync<T>(path, _Day, ct));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Historique {Path} de {Datacenter} illisible : {Message}", path, datacenter.Name, ex.Message);
                return null;
            }
            finally
            {
                gate.Release();
            }
        }

        var online = nodes.Where(n => n is { Online: true, StatsUnavailable: false }).ToList();
        var nodeTasks = online.Select(async n => (n.Name, Points: await Read<List<PveNodeRrdPoint>>($"nodes/{n.Name}/rrddata", p => p))).ToList();
        var onlineNames = online.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var storageTasks = storages.Where(s => s is { Active: true, Total: > 0 } && onlineNames.Contains(s.Node))
            .GroupBy(DatacenterHistory.StorageKey, StringComparer.Ordinal)
            .Select(async g => (Key: g.Key, Points: await Read<List<PveStorageRrdPoint>>(
                $"nodes/{g.First().Node}/storage/{Uri.EscapeDataString(g.First().Storage)}/rrddata", p => p)))
            .ToList();
        // Disks of each VM: "images" content (and "rootdir" if there are containers) of each active storage, once for a
        // shared storage; a PBS storage holds no disk.
        async Task<List<PveStorageContent>> ReadVolumes(StorageSummary storage, string content)
        {
            await gate.WaitAsync(ct);
            try
            {
                return await reader.GetAsync<List<PveStorageContent>>($"nodes/{storage.Node}/storage/{Uri.EscapeDataString(storage.Storage)}/content",
                    new Dictionary<string, string?> { ["content"] = content }, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Disques du stockage {Storage} de {Datacenter} illisibles : {Message}", storage.Storage, datacenter.Name, ex.Message);
                return [];
            }
            finally
            {
                gate.Release();
            }
        }

        string[] contents = guests.Any(g => g.Type == GuestType.Lxc) ? ["images", "rootdir"] : ["images"];
        var volumeTasks = storages.Where(s => s is { Active: true } && s.Type != "pbs" && onlineNames.Contains(s.Node))
            .GroupBy(DatacenterHistory.StorageKey, StringComparer.Ordinal)
            .SelectMany(g => contents.Select(content => ReadVolumes(g.First(), content)))
            .ToList();
        var guestTasks = guests.Where(g => g is { IsRunning: true, IsTemplate: false } && onlineNames.Contains(g.Node))
            .Select(async g => (g.VmId, g.CpuCores, Points: await Read<List<PveRrdPoint>>(
                $"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/rrddata", p => p)))
            .ToList();

        var nodeHistories = new Dictionary<string, NodeHistory>(StringComparer.Ordinal);
        foreach (var (name, points) in await Task.WhenAll(nodeTasks))
        {
            if (points is null)
                continue;
            var cores = online.First(n => n.Name == name).CpuCores;
            nodeHistories[name] = new NodeHistory(
                points.Select(p => new UsageSample(p.Time, p.Cpu * (p.MaxCpu ?? cores), p.MaxCpu ?? cores)).ToList(),
                points.Select(p => new UsageSample(p.Time, p.MemUsed, p.MemTotal)).ToList(),
                points.Select(p => new UsageSample(p.Time, p.RootUsed, p.RootTotal)).ToList(),
                points.Select(p => new UsageSample(p.Time, p.Iowait, p.Iowait is null ? null : 1)).ToList());
        }

        var storageHistories = new Dictionary<string, IReadOnlyList<UsageSample>>(StringComparer.Ordinal);
        foreach (var (key, points) in await Task.WhenAll(storageTasks))
        {
            if (points is not null)
                storageHistories[key] = points.Select(p => new UsageSample(p.Time, p.Used, p.Total)).ToList();
        }

        // "Max 24 h" of the current VM only: history kept per number by Proxmox, cut at the known creation (journal, tasks).
        var created = await CreatedAsync(reader, datacenter, guests, ct);
        var guestHistories = new Dictionary<int, GuestHistory>();
        foreach (var (vmId, vcpus, all) in await Task.WhenAll(guestTasks))
        {
            if (all is null)
                continue;
            var points = GuestCreationRules.SinceCreation(all, p => DateTimeOffset.FromUnixTimeSeconds(p.Time), created.GetValueOrDefault(vmId));
            guestHistories[vmId] = new GuestHistory(
                points.Select(p => new UsageSample(p.Time, p.Cpu * (p.MaxCpu ?? vcpus), p.MaxCpu ?? vcpus)).ToList(),
                points.Select(p => new UsageSample(p.Time, p.Mem, p.MaxMem)).ToList());
        }

        var diskSizes = InventoryMapper.DiskSizes((await Task.WhenAll(volumeTasks)).SelectMany(v => v));
        cache.Set(datacenter.Id, new DatacenterHistory(time.GetUtcNow(), nodeHistories, storageHistories, guestHistories, diskSizes));
        logger.LogDebug("Maxima de {Datacenter} relus : {Nodes} nœud(s), {Storages} stockage(s), {Guests} VM", datacenter.Name, nodeHistories.Count,
            storageHistories.Count, guestHistories.Count);
    }

    /// <summary>
    ///     Creations of the running VMs: the kept ones (<see cref="GuestCreationCache" />, no read), otherwise one read for the whole
    ///     datacenter (cluster tasks and journal), kept in turn; unreadable: none (full history, as before).
    /// </summary>
    private async Task<IReadOnlyDictionary<int, DateTimeOffset?>> CreatedAsync(ProxmoxClient reader, DatacenterRecord datacenter,
        IReadOnlyList<GuestSummary> guests, CancellationToken ct)
    {
        creations?.Retain(datacenter.Id, guests.Select(g => g.VmId).ToList());
        var wanted = guests.Where(g => g is { IsRunning: true, IsTemplate: false }).Select(g => g.VmId).Distinct().ToList();
        var result = new Dictionary<int, DateTimeOffset?>();
        var missing = new List<int>();
        foreach (var vmId in wanted)
            if (creations?.Known(datacenter.Id, vmId) is { } known)
                result[vmId] = known.Latest;
            else
                missing.Add(vmId);
        if (missing.Count == 0 || audit is null)
            return result;
        try
        {
            var readAt = time.GetUtcNow();
            var all = await GuestCreationReader.ReadAllAsync(reader, datacenter.Id, audit, settings, ct);
            foreach (var vmId in missing)
            {
                DateTimeOffset? at = all.TryGetValue(vmId, out var found) ? found : null;
                creations?.Fill(datacenter.Id, vmId, at, readAt);
                result[vmId] = at;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Créations des VM de {Datacenter} illisibles : maxima sur l'historique entier ({Message})", datacenter.Name, ex.Message);
        }

        return result;
    }
}
