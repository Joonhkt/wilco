using Entities.Models;
using Entities.Settings;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Readings shared by the dashboard and the client pages, kept for the time of the "Re-read of client backups and Semaphore
///     tasks" parameter: last backup of each VM of a datacenter (all backup storages, like Health), last
///     tasks of a Semaphore project. A failure is never kept.
/// </summary>
public interface IClientState
{
    /// <summary>Last backup of each VM of the datacenter (by VMID), across all backup storages of the online nodes.</summary>
    Task<IReadOnlyDictionary<int, ClientBackupDto>> GetBackupsAsync(DatacenterRecord datacenter, CancellationToken ct);

    /// <summary>
    ///     All the backups of the datacenter (Reports › Backups, page of a deleted VM): same reading and same retention as
    ///     <see cref="GetBackupsAsync" />; <paramref name="refresh" /> reads again.
    /// </summary>
    Task<IReadOnlyList<BackupCopyDto>> GetCopiesAsync(DatacenterRecord datacenter, bool refresh, CancellationToken ct);

    /// <summary>Last tasks of the Semaphore project ("Semaphore tasks read for clients" parameter), most recent first.</summary>
    Task<IReadOnlyList<SemaphoreTaskDto>> GetSemaphoreTasksAsync(int projectId, CancellationToken ct);

    /// <summary>
    ///     Tasks of a stopped VM (who stopped it, Alerts page: two Proxmox readings per VM), read by <paramref name="read" /> and kept for the
    ///     same time (page in just over a second).
    /// </summary>
    Task<IReadOnlyList<TaskDto>> GetGuestTasksAsync(string datacenterId, int vmId, Func<CancellationToken, Task<IReadOnlyList<TaskDto>>> read, CancellationToken ct);
}

internal sealed class ClientState(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IBackupInventoryReader backupReader,
    BackupListCache backupLists,
    ISemaphoreClient semaphore,
    ISettingsService settings,
    TimeProvider time) : IClientState
{
    private readonly AsyncTtlCache<IReadOnlyList<BackupCopyDto>> _Copies = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<SemaphoreTaskDto>> _Tasks = new(time);
    private readonly AsyncTtlCache<IReadOnlyList<TaskDto>> _GuestTasks = new(time);

    private int _Hooked;

    private void OnBackupsChanged(string? datacenterId)
    {
        if (datacenterId is null)
            _Copies.InvalidateWhere(_ => true);
        else
            _Copies.Invalidate(datacenterId);
    }

    private TimeSpan Ttl => TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(ClientsSettings.StateCacheSeconds)));

    public async Task<IReadOnlyDictionary<int, ClientBackupDto>> GetBackupsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var latest = new Dictionary<int, ClientBackupDto>();
        foreach (var copy in await GetCopiesAsync(datacenter, false, ct))
        {
            if (!latest.TryGetValue(copy.VmId, out var known) || known.At < copy.At)
                latest[copy.VmId] = new ClientBackupDto { At = copy.At, Storage = copy.Storage, SizeBytes = copy.Size };
        }

        return latest;
    }

    public async Task<IReadOnlyList<BackupCopyDto>> GetCopiesAsync(DatacenterRecord datacenter, bool refresh, CancellationToken ct)
    {
        // Backups deleted or created: the shared list is read again, not served until it expires.
        if (Interlocked.Exchange(ref _Hooked, 1) == 0)
            backupLists.Changed += OnBackupsChanged;
        if (refresh)
            _Copies.Invalidate(datacenter.Id);
        // Display only (pages, alerts, portal sync): the last list is served during the new reading (at most the reading timeout
        // of a storage after it expired); without it, the wait is bounded to the timeout of one call, the new reading continues in the background.
        var stale = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(HealthSettings.BackupListingSeconds)));
        var wait = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        try
        {
            return await _Copies.GetOrAddAsync(datacenter.Id, Ttl, token => ReadCopiesAsync(datacenter, token), ct, stale, warm: true, wait);
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            throw ProxmoxApiErrors.Timeout(datacenter.Name, "backups");
        }
    }

    public Task<IReadOnlyList<SemaphoreTaskDto>> GetSemaphoreTasksAsync(int projectId, CancellationToken ct) =>
        _Tasks.GetOrAddAsync(projectId.ToString(System.Globalization.CultureInfo.InvariantCulture), Ttl,
            token => semaphore.GetTasksAsync(projectId, null, (int)Math.Clamp(settings.GetInteger(ClientsSettings.SemaphoreTasks), 1, 200), token), ct);

    public Task<IReadOnlyList<TaskDto>> GetGuestTasksAsync(string datacenterId, int vmId, Func<CancellationToken, Task<IReadOnlyList<TaskDto>>> read, CancellationToken ct) =>
        _GuestTasks.GetOrAddAsync(datacenterId + "|" + vmId.ToString(System.Globalization.CultureInfo.InvariantCulture), Ttl, read, ct);

    /// <summary>Same reading as the "VMs without backup" check of Health (<see cref="IBackupInventoryReader" />).</summary>
    private async Task<IReadOnlyList<BackupCopyDto>> ReadCopiesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Living VMs: a deleted VM keeps its backups ("What is left of it"), dated to its birth and not to its deletion.
        var living = (await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId).ToHashSet();
        var entries = await backupReader.ReadAsync(clients.CreateReader(datacenter), datacenter.Id, await inventory.GetNodesAsync(datacenter, ct), living, ct);
        return entries.Where(e => e.CTime is not null).Select(e => new BackupCopyDto(datacenter.Id, e.VmId,
            DateTimeOffset.FromUnixTimeSeconds(e.CTime!.Value), e.Size, e.Storage, e.VolId, e.Notes)).ToList();
    }
}
