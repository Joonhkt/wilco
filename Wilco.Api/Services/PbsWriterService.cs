using System.Collections.Concurrent;
using System.Globalization;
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
            : [.. Unread.Where(u => u.LastKnown is null || u.LastKnown.Any(k => sources.Any(s => SameStore(s, k)))).Select(u => u.Warning)];

    /// <summary>
    ///     This "pbs" storage of the datacenter writes to a datastore and a namespace of the same PBS as a storage of another datacenter (read, or
    ///     unreadable at its last read): its vm/N groups may come from the other one. False if it is not a known "pbs" storage.
    /// </summary>
    public bool SharesPbsStore(string datacenterId, string storage) =>
        Writers.FirstOrDefault(w => w.Dto.DatacenterId == datacenterId && w.Dto.Storage == storage) is { } mine
        && Writers.Concat(Unread.SelectMany(u => u.LastKnown ?? [])).Any(w => w.Dto.DatacenterId != datacenterId && SameStore(mine, w));

    private static bool SameStore(PbsWriterSource a, PbsWriterSource b) =>
        string.Equals(a.Dto.Datastore, b.Dto.Datastore, StringComparison.Ordinal) && (a.Dto.Namespace ?? "") == (b.Dto.Namespace ?? "")
        && (a.Fingerprint is { Length: > 0 } fa && string.Equals(fa, b.Fingerprint, StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.Dto.Server, b.Dto.Server, StringComparison.OrdinalIgnoreCase)
            && (a.Port ?? PbsContentRules.DefaultPort) == (b.Port ?? PbsContentRules.DefaultPort));
}

/// <summary>Datacenter with unreadable storages: the warning shown, and its "pbs" storages read the last time.</summary>
public sealed record PbsUnreadDatacenter(string DatacenterId, string Warning, IReadOnlyList<PbsWriterSource>? LastKnown);

/// <summary>A "pbs" storage of a datacenter, and the address / fingerprint of its PBS.</summary>
public sealed record PbsWriterSource(PbsWriterDto Dto, int? Port, string? Fingerprint);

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
    ///     This NFS or CIFS storage of the datacenter is also declared by another datacenter (same server and same path): its archives may
    ///     come from the other one. False for another type, an unreadable configuration or another unreadable datacenter (ignored).
    /// </summary>
    Task<bool> IsFileStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct);

    /// <summary>
    ///     The backups of this storage may come from another datacenter: NAS also declared elsewhere (<see cref="IsFileStorageSharedAsync" />),
    ///     or "pbs" storage on the same server, datastore and namespace as a storage of another datacenter.
    /// </summary>
    Task<bool> IsBackupStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct);
}

internal sealed class PbsWriterService(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ISettingsService settings,
    TimeProvider time,
    ILogger<PbsWriterService> logger) : IPbsWriterService
{
    private const string WritersKey = "writers";
    private const string FailuresKey = "failures";

    private readonly AsyncTtlCache<PbsWriterSet> _Writers = new(time);

    // Last list read of each datacenter: a datacenter that became unreadable only blocks the PBS it was writing to.
    private readonly ConcurrentDictionary<string, IReadOnlyList<PbsWriterSource>> _LastRead = new(StringComparer.Ordinal);
    private readonly AsyncTtlCache<IReadOnlyList<PbsBackupFailureDto>> _Failures = new(time);

    private TimeSpan CacheDuration => TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.WritersCacheSeconds));

    public async Task<PbsWriterSet> GetWritersAsync(bool refresh, CancellationToken ct)
    {
        if (refresh)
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
                    _LastRead.GetValueOrDefault(dc.Id)));
            }
        }));

        var unread = perDatacenter.Select(d => d.Unread).OfType<PbsUnreadDatacenter>().ToList();
        return new PbsWriterSet(perDatacenter.SelectMany(d => d.Writers).ToList(), unread.Select(u => u.Warning).ToList()) { Unread = unread };
    }

    public async Task<bool> IsFileStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        if (ShareKey((await ReadConfigsAsync(datacenter, ct))?.FirstOrDefault(c => c.Storage == storage)) is not { } key)
            return false;
        foreach (var other in (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id))
        {
            if ((await ReadConfigsAsync(other, ct))?.Any(c => ShareKey(c) == key) == true)
                return true;
        }

        return false;
    }

    public async Task<bool> IsBackupStorageSharedAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        return (await GetWritersAsync(false, ct)).SharesPbsStore(datacenter.Id, storage) || await IsFileStorageSharedAsync(datacenter, storage, ct);
    }

    private static string? ShareKey(PveStorageConfig? config) =>
        config is null ? null : StorageSharingRules.ShareKey(config.Type, config.Server, config.Export, config.Share, config.Subdir);

    /// <summary>Configuration of the storages of a datacenter (null if unreadable: the form does without the datastore and namespace).</summary>
    private async Task<List<PveStorageConfig>?> ReadConfigsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct);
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
