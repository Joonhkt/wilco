using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>PVE storages of type "pbs" of all datacenters, with what serves to match them to a declared PBS server.</summary>
public sealed record PbsWriterSet(IReadOnlyList<PbsWriterSource> Writers, IReadOnlyList<string> Warnings)
{
    /// <summary>Datacenters whose storages could not be read, with their last list read (null: never read since startup).</summary>
    public IReadOnlyList<PbsUnreadDatacenter> Unread { get; init; } = [];

    /// <summary>Datacenters declared when this set was read: one added since is not in it.</summary>
    public IReadOnlyList<string> Datacenters { get; init; } = [];

    /// <summary>Those that write to this server (same host and port, or same fingerprint).</summary>
    public IReadOnlyList<PbsWriterDto> For(DatacenterRecord server) =>
        Writers.Where(w => PbsWriterMatcher.Matches(server, w.Dto.Server, w.Port, w.Fingerprint)).Select(w => w.Dto).ToList();

    /// <summary>
    ///     Warnings that matter for these storages (deletion of a VM with its backups): an unreadable datacenter that wrote, at its
    ///     last read, to the same datastore and namespace of the same PBS; never read: counted, as a precaution.
    /// </summary>
    public IReadOnlyList<string> WarningsFor(IReadOnlyCollection<PbsWriterSource> sources) =>
        Unread.Count == 0
            ? Warnings
            : [.. Unread.Where(u => u.LastKnown is null || u.LastKnown.Any(k => sources.Any(s => Compare(s, k) != StorageMatch.Different))).Select(u => u.Warning)];

    /// <summary>
    ///     This "pbs" storage of the datacenter writes to a datastore and a namespace of the same PBS as a storage of another datacenter (read, or
    ///     unreadable at its last read): its vm/N groups may come from the other one. False if it is not a known "pbs" storage.
    /// </summary>
    public bool SharesPbsStore(string datacenterId, string storage) => PbsSharing(datacenterId, storage) is { Shared: true };

    /// <summary>
    ///     Who else writes where this "pbs" storage writes: shared, or the datacenters that may write there too (never read since startup, or
    ///     server that cannot be told from this one). An unreadable datacenter counts by its last read. Null: not a known "pbs" storage of this
    ///     datacenter.
    /// </summary>
    public StorageSharing? PbsSharing(string datacenterId, string storage)
    {
        var known = Writers.Concat(Unread.SelectMany(u => u.LastKnown ?? [])).ToList();
        if (known.FirstOrDefault(w => w.Dto.DatacenterId == datacenterId && w.Dto.Storage == storage) is not { } mine)
            return null;
        var others = known.Where(w => w.Dto.DatacenterId != datacenterId).Select(w => (w.Dto.DatacenterId, w.Dto.DatacenterName, Match: Compare(mine, w))).ToList();
        return new StorageSharing(others.Any(o => o.Match == StorageMatch.Same),
            [.. Unread.Where(u => u.DatacenterId != datacenterId && u.LastKnown is null).Select(u => u.Name ?? u.DatacenterId)
                .Concat(others.Where(o => o.Match == StorageMatch.Unsure).Select(o => o.DatacenterName)).Distinct(StringComparer.Ordinal)])
        {
            Others = [.. Unread.Where(u => u.DatacenterId != datacenterId && u.LastKnown is null).Select(u => u.DatacenterId)
                .Concat(others.Where(o => o.Match != StorageMatch.Different).Select(o => o.DatacenterId)).Distinct(StringComparer.Ordinal)]
        };
    }

    /// <summary>
    ///     Other datacenters that may write where this storage writes without it being known for sure: storages not read this time, or a server
    ///     that cannot be told from this one. Storage unknown (null): every datacenter not read.
    /// </summary>
    public IReadOnlyList<string> MayWrite(string? datacenterId, string? storage)
    {
        var mine = Writers.FirstOrDefault(w => w.Dto.DatacenterId == datacenterId && w.Dto.Storage == storage);
        return
        [
            .. Unread.Where(u => u.DatacenterId != datacenterId && (mine is null || u.LastKnown is null || u.LastKnown.Any(k => Compare(mine, k) != StorageMatch.Different)))
                .Select(u => u.Name ?? u.DatacenterId)
                .Concat(Writers.Where(w => mine is not null && w.Dto.DatacenterId != datacenterId && Compare(mine, w) == StorageMatch.Unsure).Select(w => w.Dto.DatacenterName))
                .Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>Datacenters that write, may write, or wrote at their last read, where this storage writes, whatever VMs they have today.</summary>
    public IReadOnlyList<string> SharedWith(PbsWriterSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return [.. Writers.Concat(Unread.SelectMany(u => u.LastKnown ?? [])).Where(w => w.Dto.DatacenterId != source.Dto.DatacenterId && Compare(source, w) != StorageMatch.Different)
            .Select(w => w.Dto.DatacenterName).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Same datastore and namespace of the same PBS: server written the same way, or same fingerprint; two different fingerprints are two
    ///     servers. Otherwise a name and an address are compared by their addresses (<see cref="PbsWriterSource.Addresses" />); not known, a doubt.
    /// </summary>
    public static StorageMatch Compare(PbsWriterSource a, PbsWriterSource b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (!string.Equals(a.Dto.Datastore, b.Dto.Datastore, StringComparison.Ordinal) || (a.Dto.Namespace ?? "") != (b.Dto.Namespace ?? ""))
            return StorageMatch.Different;
        var samePort = (a.Port ?? PbsContentRules.DefaultPort) == (b.Port ?? PbsContentRules.DefaultPort);
        if (a.Host == b.Host && samePort)
            return StorageMatch.Same;
        if (a.Fingerprint is { Length: > 0 } first && b.Fingerprint is { Length: > 0 } second)
            return string.Equals(first, second, StringComparison.OrdinalIgnoreCase) ? StorageMatch.Same : StorageMatch.Different;
        if (!samePort)
            return StorageMatch.Different;
        if (a.Addresses is not { } mine || b.Addresses is not { } theirs)
            return StorageMatch.Unsure;
        return mine.Intersect(theirs, StringComparer.Ordinal).Any() ? StorageMatch.Same : StorageMatch.Different;
    }
}

/// <summary>
///     Is a backup storage also written by another datacenter? <paramref name="Shared" />: yes; <paramref name="Unread" />: names of the
///     datacenters that may write there (not read, or storage that cannot be compared). Only <see cref="Alone" /> lets a backup be taken for that
///     of the VM on its number alone.
/// </summary>
public sealed record StorageSharing(bool Shared, IReadOnlyList<string> Unread)
{
    /// <summary>Proven: every datacenter was read, none other writes there.</summary>
    public bool Alone => !Shared && Unread.Count == 0;

    /// <summary>Identifiers of the datacenters that write there, or may.</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>Their storages with the same files, or maybe; a datacenter of <see cref="Others" /> without any here: its storages were never read.</summary>
    public IReadOnlyList<(string DatacenterId, string Storage)> OtherStorages { get; init; } = [];

    /// <summary>Why several backups of <paramref name="storage" /> are not deleted at once; null: <see cref="Alone" />.</summary>
    public string? Refusal(string storage) =>
        Alone ? null : string.Format(CultureInfo.CurrentCulture, Shared ? Messages.StoragePurge_Shared : Messages.StoragePurge_SharingUnknown, storage);
}

/// <summary>Datacenter with unreadable storages: the warning shown, and its "pbs" storages read the last time.</summary>
public sealed record PbsUnreadDatacenter(string DatacenterId, string Warning, IReadOnlyList<PbsWriterSource>? LastKnown)
{
    public string? Name { get; init; }
}

/// <summary>A "pbs" storage of a datacenter, and the address / fingerprint of its PBS.</summary>
public sealed record PbsWriterSource(PbsWriterDto Dto, int? Port, string? Fingerprint)
{
    /// <summary>Addresses of the server, looked up only when another datacenter writes the same datastore on a server written differently; null: not known.</summary>
    public IReadOnlyList<string>? Addresses { get; init; }

    /// <summary>Server as compared: lower case, without brackets nor final dot.</summary>
    public string Host => StorageSharingRules.Servers(new StorageLocation { Server = Dto.Server }) is { Count: > 0 } servers ? servers[0] : "";
}

/// <summary>
///     PVE side of PBS backups: which storages write where (GET /storage, type pbs: datastore, namespace, user), which recent vzdump
///     failures (logs of failed tasks), and the backup storages of a datacenter (datacenter form).
/// </summary>
public interface IPbsWriterService
{
    Task<PbsWriterSet> GetWritersAsync(bool refresh, CancellationToken ct);

    /// <summary>Recent "Backup of VM … failed" failures, read from the logs of the failed vzdump tasks of each datacenter.</summary>
    Task<IReadOnlyList<PbsBackupFailureDto>> GetVzdumpFailuresAsync(bool refresh, CancellationToken ct);

    /// <summary>Storages of a datacenter that accept backups (PBS first), and the nodes where they are active.</summary>
    Task<IReadOnlyList<DatacenterBackupStorageDto>> GetBackupStoragesAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     The files of this storage are also those of a storage of another datacenter (<see cref="StorageSharingRules.Compare" />): its archives
    ///     may come from the other one. True as well when a configuration was never read or cannot be compared (a doubt counts as shared).
    /// </summary>
    Task<bool> IsFileStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct);

    /// <summary>
    ///     Whether the backups of this storage may come from another datacenter: NAS also declared elsewhere, or "pbs" storage on the same
    ///     server, datastore and namespace as a storage of another datacenter; says when it cannot tell.
    /// </summary>
    /// <remarks><paramref name="recent" />: for a page, an answer a few seconds old will do; never before a write.</remarks>
    Task<StorageSharing> BackupStorageSharingAsync(DatacenterRecord datacenter, string storage, CancellationToken ct, bool recent = false);
}

internal sealed class PbsWriterService(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ISettingsService settings,
    IHostAddressResolver resolver,
    TimeProvider time,
    ILogger<PbsWriterService> logger) : IPbsWriterService
{
    /// <summary>A DNS that does not answer must not hold a deletion: beyond, the two names stay a doubt.</summary>
    private static readonly TimeSpan _ResolveTimeout = TimeSpan.FromSeconds(3);

    private const string WritersKey = "writers";
    private const string FailuresKey = "failures";

    private readonly AsyncTtlCache<PbsWriterSet> _Writers = new(time);

    // Last list read of each datacenter: a datacenter that became unreadable only blocks the PBS it was writing to.
    private readonly ConcurrentDictionary<string, IReadOnlyList<PbsWriterSource>> _LastRead = new(StringComparer.Ordinal);

    // Same rule for the file storages (NFS, CIFS, CephFS, folder) of each datacenter.
    private readonly ConcurrentDictionary<string, IReadOnlyList<(string Storage, StorageLocation Location)>> _LastShares = new(StringComparer.Ordinal);
    private readonly AsyncTtlCache<IReadOnlyList<PbsBackupFailureDto>> _Failures = new(time);

    private readonly AsyncTtlCache<StorageSharing> _Sharing = new(time);

    private TimeSpan CacheDuration => TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.WritersCacheSeconds));

    public async Task<PbsWriterSet> GetWritersAsync(bool refresh, CancellationToken ct)
    {
        if (refresh)
            _Writers.Invalidate(WritersKey);
        var set = await _Writers.GetOrAddAsync(WritersKey, CacheDuration, ReadWritersAsync, ct);
        // Datacenter added or removed since this set was kept: read again, nobody is judged with the ones of before.
        if (refresh || (await datacenters.GetAllAsync(ct)).Select(d => d.Id).ToHashSet(StringComparer.Ordinal).SetEquals(set.Datacenters))
            return set;
        _Writers.Invalidate(WritersKey);
        return await _Writers.GetOrAddAsync(WritersKey, CacheDuration, ReadWritersAsync, ct);
    }

    public async Task<IReadOnlyList<PbsBackupFailureDto>> GetVzdumpFailuresAsync(bool refresh, CancellationToken ct)
    {
        if (refresh)
            _Failures.Invalidate(FailuresKey);
        return await _Failures.GetOrAddAsync(FailuresKey, CacheDuration, ReadFailuresAsync, ct);
    }

    public async Task<IReadOnlyList<DatacenterBackupStorageDto>> GetBackupStoragesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToList();
        var storages = (await inventory.GetStoragesAsync(datacenter, ct))
            .Where(s => s.Active && s.Accepts("backup"))
            .ToList();
        var configs = await ReadConfigsAsync(datacenter, ct);

        return storages
            .GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Select(g =>
            {
                var config = configs?.FirstOrDefault(c => c.Storage == g.Key);
                var on = g.Select(s => s.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                return new DatacenterBackupStorageDto
                {
                    Storage = g.Key, Type = g.First().Type, Shared = g.Any(s => s.Shared), Nodes = on,
                    MissingOn = nodes.Except(on, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
                    Datastore = config?.Datastore, Namespace = config?.Type == "pbs" ? PbsContentRules.Namespace(config.Namespace) : null
                };
            })
            .OrderByDescending(s => s.IsPbs)
            .ThenBy(s => s.Storage, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<PbsWriterSet> ReadWritersAsync(CancellationToken ct)
    {
        var all = await datacenters.GetAllAsync(ct);
        var perDatacenter = await Task.WhenAll(all.Select(async dc =>
        {
            try
            {
                var configs = await clients.CreateReader(dc).GetAsync<List<PveStorageConfig>>("storage",
                    new Dictionary<string, string?> { ["type"] = "pbs" }, ct);
                var writers = configs
                    .Where(c => c.Type == "pbs" && !string.IsNullOrWhiteSpace(c.Datastore))
                    .Select(c => new PbsWriterSource(new PbsWriterDto
                    {
                        DatacenterId = dc.Id, DatacenterName = dc.Name, Storage = c.Storage, Datastore = c.Datastore!.Trim(),
                        Namespace = PbsContentRules.Namespace(c.Namespace), Username = c.Username?.Trim(), Server = c.Server?.Trim() ?? "", Port = c.Port,
                        Disabled = c.Disable == 1
                    }, c.Port, c.Fingerprint))
                    .ToList();
                _LastRead[dc.Id] = writers;
                return (Writers: writers, Unread: (PbsUnreadDatacenter?)null);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Stockages PBS de {Datacenter} illisibles (GET /storage) : {Message}", dc.Name, ex.Message);
                return ([], new PbsUnreadDatacenter(dc.Id, F(Messages.Pbs_Writers_Unreadable, dc.Name, ex.Message),
                    _LastRead.GetValueOrDefault(dc.Id)) { Name = dc.Name });
            }
        }));

        var unread = perDatacenter.Select(d => d.Unread).OfType<PbsUnreadDatacenter>().ToList();
        var writers = perDatacenter.SelectMany(d => d.Writers).ToList();
        var withAddresses = await WithAddressesAsync([.. writers, .. unread.SelectMany(u => u.LastKnown ?? [])], ct);
        return new PbsWriterSet(writers.Select(withAddresses).ToList(), unread.Select(u => u.Warning).ToList())
        {
            Unread = [.. unread.Select(u => u with { LastKnown = u.LastKnown?.Select(withAddresses).ToList() })], Datacenters = [.. all.Select(d => d.Id)]
        };
    }

    /// <summary>Adds the addresses of the servers that only the DNS can tell apart; the others are not looked up.</summary>
    private async Task<Func<PbsWriterSource, PbsWriterSource>> WithAddressesAsync(IReadOnlyList<PbsWriterSource> sources, CancellationToken ct)
    {
        var hosts = sources.Where(s => sources.Any(o => o.Dto.DatacenterId != s.Dto.DatacenterId && PbsWriterSet.Compare(s, o) == StorageMatch.Unsure))
            .Select(s => s.Host).Distinct(StringComparer.Ordinal).ToList();
        var found = await Task.WhenAll(hosts.Select(async host => (Host: host, Addresses: await AddressesAsync(host, ct))));
        var addresses = found.ToDictionary(f => f.Host, f => f.Addresses, StringComparer.Ordinal);
        return source => source with { Addresses = addresses.GetValueOrDefault(source.Host) };
    }

    public async Task<bool> IsFileStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct) =>
        !(await FileStorageSharingAsync(datacenter, storage, ct)).Alone;

    public async Task<StorageSharing> BackupStorageSharingAsync(DatacenterRecord datacenter, string storage, CancellationToken ct, bool recent = false)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        if (recent)
        {
            // Kept for the datacenters of now: one added or removed is judged at once.
            var known = string.Join(',', (await datacenters.GetAllAsync(ct)).Select(d => d.Id).Order(StringComparer.Ordinal));
            return await _Sharing.GetOrAddAsync($"{datacenter.Id}|{storage}|{known}", CacheDuration, token => BackupStorageSharingAsync(datacenter, storage, token), ct);
        }

        var set = await GetWritersAsync(false, ct);

        return set.PbsSharing(datacenter.Id, storage) ?? await FileStorageSharingAsync(datacenter, storage, ct);
    }

    private async Task<StorageSharing> FileStorageSharingAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        var others = (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id).ToList();
        if (others.Count == 0)
            return new StorageSharing(false, []);
        if ((await ReadConfigsAsync(datacenter, ct))?.FirstOrDefault(c => c.Storage == storage) is not { } config)
            return new StorageSharing(false, [datacenter.Name]);
        var mine = Location(config);
        if (mine.Type == "pbs")
            return (await GetWritersAsync(true, ct)).PbsSharing(datacenter.Id, storage) ?? new StorageSharing(false, [datacenter.Name]);
        // "local" of the node: its own disk, whatever the others are.
        if (StorageSharingRules.OnItsOwnDisk(mine))
            return new StorageSharing(false, []);
        var unread = new List<string>();
        var (shared, writing, storages) = (false, new List<string>(), new List<(string DatacenterId, string Storage)>());
        // At the same time: an unreachable datacenter only costs its own delay.
        await Task.WhenAll(others.Select(other => ReadConfigsAsync(other, ct)));
        foreach (var other in others)
        {
            if (!_LastShares.TryGetValue(other.Id, out var locations))
            {
                unread.Add(other.Name);
                writing.Add(other.Id);
                continue;
            }

            var matches = new List<StorageMatch>();
            foreach (var (id, location) in locations)
            {
                var match = await CompareAsync(mine, location, ct);
                matches.Add(match);
                if (match != StorageMatch.Different)
                    storages.Add((other.Id, id));
            }

            if (matches.All(m => m == StorageMatch.Different))
                continue;
            writing.Add(other.Id);
            if (matches.Contains(StorageMatch.Same))
                shared = true;
            else
                unread.Add(other.Name);
        }

        return new StorageSharing(shared, shared ? [] : unread) { Others = writing, OtherStorages = storages };
    }

    /// <summary>Compared as written, then by the addresses of the servers when only their names differ.</summary>
    private async Task<StorageMatch> CompareAsync(StorageLocation mine, StorageLocation other, CancellationToken ct)
    {
        if (StorageSharingRules.Compare(mine, other, (_, _) => true) == StorageMatch.Different)
            return StorageMatch.Different;
        var addresses = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal);
        foreach (var host in StorageSharingRules.Servers(mine).Concat(StorageSharingRules.Servers(other)).Distinct(StringComparer.Ordinal))
            addresses[host] = await AddressesAsync(host, ct);
        return StorageSharingRules.Compare(mine, other,
            (a, b) => addresses[a] is { } first && addresses[b] is { } second ? first.Intersect(second, StringComparer.Ordinal).Any() : null);
    }

    /// <summary>Addresses of a server name; null: unknown (does not resolve, or the DNS does not answer).</summary>
    private async Task<IReadOnlyList<string>?> AddressesAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var address))
            return [address.ToString()];
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(_ResolveTimeout);
        try
        {
            return await resolver.ResolveAsync(host, patience.Token) is { Count: > 0 } found ? found : null;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogInformation("Serveur de stockage {Host} non résolu : {Message}", host, ex.Message);
            return null;
        }
    }

    private static StorageLocation Location(PveStorageConfig config) => new()
    {
        Type = config.Type, Server = config.Server, Server2 = config.Server2, Export = config.Export, Share = config.Share, Subdir = config.Subdir,
        Volume = config.Volume, MonHost = config.Monhost, FsName = config.FsName, Path = config.Path, Shared = config.Shared == 1
    };

    /// <summary>Configuration of the storages of a datacenter (null if unreadable: the form does without the datastore and namespace).</summary>
    private async Task<List<PveStorageConfig>?> ReadConfigsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var configs = await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct);
            _LastShares[datacenter.Id] = [.. configs.Select(c => (c.Storage, Location(c)))];
            return configs;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Configuration des stockages de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            return null;
        }
    }

    private async Task<IReadOnlyList<PbsBackupFailureDto>> ReadFailuresAsync(CancellationToken ct)
    {
        var maxLogs = (int)settings.GetInteger(PbsSettings.VzdumpLogs);
        if (maxLogs == 0)
            return [];
        var since = time.GetUtcNow().AddHours(-settings.GetInteger(PbsSettings.VzdumpWindowHours)).ToUnixTimeSeconds();
        var all = await datacenters.GetAllAsync(ct);
        var perDatacenter = await Task.WhenAll(all.Select(dc => ReadFailuresAsync(dc, since, maxLogs, ct)));
        return perDatacenter.SelectMany(f => f).ToList();
    }

    private async Task<IReadOnlyList<PbsBackupFailureDto>> ReadFailuresAsync(DatacenterRecord dc, long since, int maxLogs, CancellationToken ct)
    {
        var reader = clients.CreateReader(dc);
        List<PveTaskListItem> tasks;
        try
        {
            tasks = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Tâches de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
            return [];
        }

        var failed = tasks
            .Where(t => t is { Type: "vzdump", Upid: not null, Node: not null } && t.EndTime >= since && !string.IsNullOrEmpty(t.Status)
                        && TaskStateMapper.From("stopped", t.Status) == TaskState.Error)
            .OrderByDescending(t => t.EndTime)
            .Take(maxLogs)
            .ToList();

        var failures = new Dictionary<int, PbsBackupFailureDto>();
        var lines = settings.GetInteger(PbsSettings.VzdumpLogLines).ToString(CultureInfo.InvariantCulture);
        foreach (var task in failed)
        {
            var endedAt = DateTimeOffset.FromUnixTimeSeconds(task.EndTime ?? 0);
            IReadOnlyList<(int VmId, string Message)> found;
            try
            {
                var log = await reader.GetAsync<List<PveTaskLogLine>>($"nodes/{task.Node}/tasks/{Uri.EscapeDataString(task.Upid!)}/log",
                    new Dictionary<string, string?> { ["start"] = "0", ["limit"] = lines }, ct);
                found = PbsContentRules.VzdumpFailures(log.OrderBy(l => l.N).Select(l => l.T ?? ""));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Journal de {Upid} ({Datacenter}) illisible : {Message}", task.Upid, dc.Name, ex.Message);
                continue;
            }

            // Tasks are walked from the most recent to the oldest: only the last failure of each VM is kept.
            foreach (var (vmId, message) in found.Where(f => !failures.ContainsKey(f.VmId)))
            {
                failures[vmId] = new PbsBackupFailureDto
                {
                    DatacenterId = dc.Id, DatacenterName = dc.Name, VmId = vmId, Message = message, Time = endedAt, Upid = task.Upid,
                    OwnerCheck = PbsContentRules.OwnerCheckFailure(message) is not null
                };
            }
        }

        return failures.Values.ToList();
    }
}
