using System.Collections.Concurrent;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Backup lists read from Proxmox, kept server side: a VM's page reads the same list for its pill, its tab and its
///     launcher, and each browsed folder of a backup opens a PBS read session. The content of a storage is
///     kept in full, per datacenter, node and storage: the next VM's page does not read the storages again. One reading serves everyone for the duration of the
///     "operations.sauvegardes.cache-liste" setting (0: nothing kept). A backup, a restore or a deletion empties the datacenter
///     concerned; a failure is never kept.
/// </summary>
internal sealed class BackupListCache(TimeProvider time, ISettingsService settings)
{
    private readonly AsyncTtlCache<IReadOnlyList<StorageBackup>> _Lists = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<BackupFileEntry>> _Folders = new(time);

    /// <summary>Last reading of each storage read (cache key): run again in the background at the end of a backup or a deletion.</summary>
    private readonly ConcurrentDictionary<string, Func<CancellationToken, Task<IReadOnlyList<StorageBackup>>>> _Readers = new(StringComparer.Ordinal);

    /// <summary>
    ///     Raised when the backups of a datacenter change (identifier) or of all of them (null): the other readings derived from backups
    ///     (shared list of the client status, deleted VMs of the inventory) are emptied by it, otherwise a "deleted · backup" line remains after
    ///     the last backup is deleted.
    /// </summary>
    public event Action<string?>? Changed;

    /// <summary>Node of the key of a shared storage: its content is the same seen from every node.</summary>
    public const string AnyNode = "*";

    private TimeSpan Ttl => TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(OperationsSettings.BackupListCacheSeconds)));

    /// <summary>
    ///     Backups of a VM on a storage of a node; <paramref name="read" /> reads the whole backup content of the storage. A backup
    ///     without a known no. belongs to no VM (otherwise it would show, be restored and be removed with every VM).
    /// </summary>
    public async Task<IReadOnlyList<BackupDto>> StorageAsync(string datacenterId, string node, string storage, int vmId,
        Func<CancellationToken, Task<IReadOnlyList<StorageBackup>>> read, CancellationToken ct)
    {
        // Never an earlier list (it is used for actions: restore, deletion); wait bounded to the timeout of one call, the shared
        // reading continues in the background: TimeoutException, storage reported unreadable by the caller.
        var wait = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        var key = Key(datacenterId, node, storage);
        if (Ttl is { Ticks: > 0 })
            _Readers[key] = read;
        var all = Ttl is { Ticks: > 0 } ttl ? await _Lists.GetOrAddAsync(key, ttl, read, ct, wait: wait) : await read(ct);
        return all.Where(b => b.VmId == vmId).Select(b => b.Backup).ToList();
    }

    /// <summary>Entries of a folder of a backup (the content of a backup does not change: only its deletion makes it outdated).</summary>
    public Task<IReadOnlyList<BackupFileEntry>> FolderAsync(string datacenterId, string node, string storage, string volume, string folder,
        Func<CancellationToken, Task<IReadOnlyList<BackupFileEntry>>> read, CancellationToken ct) =>
        Ttl is { Ticks: > 0 } ttl ? _Folders.GetOrAddAsync(Key(datacenterId, node, storage, volume, folder), ttl, read, ct) : read(ct);

    /// <summary>Empties the lists of a datacenter (after a backup, a restore or a deletion).</summary>
    public void Invalidate(string datacenterId)
    {
        var prefix = datacenterId + "|";
        _Lists.InvalidateWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        _Folders.InvalidateWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        Changed?.Invoke(datacenterId);
    }

    /// <summary>
    ///     End of a backup or a deletion (successful or not): empties the datacenter's lists, then reads the already read storages again in the
    ///     background, so that the next visit finds the list up to date and warm (Lab t10: earlier list served, then a cold reading of 1.4 to 3 s).
    /// </summary>
    public void InvalidateAndWarm(string datacenterId)
    {
        var prefix = datacenterId + "|";
        var readers = _Readers.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        Invalidate(datacenterId);
        if (Ttl is not { Ticks: > 0 } ttl)
            return;
        foreach (var (key, read) in readers)
            _ = WarmAsync(key, ttl, read);
    }

    private async Task WarmAsync(string key, TimeSpan ttl, Func<CancellationToken, Task<IReadOnlyList<StorageBackup>>> read)
    {
        try
        {
            await _Lists.GetOrAddAsync(key, ttl, read, CancellationToken.None);
        }
        catch (Exception)
        {
            // Unreadable or silent storage: nothing is kept, the next visit reads again (and reports the failure itself).
        }
    }

    /// <summary>Empties everything (a deletion on a PBS server: the storages of datacenters attached to it are not listed here).</summary>
    public void InvalidateAll()
    {
        _Lists.InvalidateWhere(_ => true);
        _Folders.InvalidateWhere(_ => true);
        Changed?.Invoke(null);
    }

    private static string Key(string datacenterId, params string[] parts) => datacenterId + "|" + string.Join('|', parts);
}

/// <summary>A backup of a storage's content and the VM it belongs to (null: not told by Proxmox, shown to every VM).</summary>
internal sealed record StorageBackup(int? VmId, BackupDto Backup);
