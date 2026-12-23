using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     "What is left of it" (page of a deleted VM), read at opening: its backups on each backup storage (PBS
///     included, with the server that keeps them), the scheduled backups that cite it, its leftover HA resource, the client page of its pool.
///     An unreadable part does not prevent the others (it is named).
/// </summary>
public interface IGuestRemainsService
{
    /// <summary>Remains of the VM; <paramref name="refresh" /> reads the lists of the backup storages again (shared reading otherwise).</summary>
    Task<GuestRemainsDto> GetAsync(string datacenterId, int vmId, bool refresh, CancellationToken ct);

    /// <summary>
    ///     Deleted VMs of the datacenter of which a backup remains (inventory), kept for the duration of the setting "Reread of deleted
    ///     VMs"; inventory or backups unreadable: none (never an existing VM given as deleted).
    /// </summary>
    Task<IReadOnlyList<DeletedGuestDto>> ListDeletedAsync(string datacenterId, bool refresh, CancellationToken ct);
}

internal sealed class GuestRemainsService(
    IInventoryService inventory,
    IClientState backups,
    IPbsWriterService writers,
    IPbsServerRepository pbsServers,
    IClusterConfigService config,
    IClientRegistry registry,
    IAuditRepository auditLog,
    IProxmoxClientFactory clients,
    IDatacenterRepository datacenters,
    IRelocationStore relocations,
    BackupListCache backupLists,
    ISettingsService settings,
    TimeProvider time,
    ILogger<GuestRemainsService> logger) : IGuestRemainsService
{
    private readonly AsyncTtlCache<IReadOnlyList<DeletedGuestDto>> _Deleted = new(time);
    private int _Hooked;

    public async Task<IReadOnlyList<DeletedGuestDto>> ListDeletedAsync(string datacenterId, bool refresh, CancellationToken ct)
    {
        // A deleted backup (VMs and backups, PBS group) empties the kept list: the "deleted · backup" row does not outlive its last backup.
        if (Interlocked.Exchange(ref _Hooked, 1) == 0)
            backupLists.Changed += OnBackupsChanged;
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var ttl = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(InventaireSettings.DeletedCacheSeconds)));
        // "Read again": the kept list and the read backups (shared) start over together.
        if (refresh)
            _Deleted.Invalidate(datacenter.Id);
        // Display only: previous list served during the reread, wait bounded to the timeout of one call.
        var stale = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(HealthSettings.BackupListingSeconds)));
        var wait = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        try
        {
            return await _Deleted.GetOrAddAsync(datacenter.Id, ttl, token => ReadDeletedAsync(datacenter, refresh, token), ct, stale, warm: true, wait);
        }
        catch (TimeoutException) when (!ct.IsCancellationRequested)
        {
            throw ProxmoxApiErrors.Timeout(datacenter.Name, "deleted-guests");
        }
    }

    private void OnBackupsChanged(string? datacenterId)
    {
        if (datacenterId is null)
            _Deleted.InvalidateWhere(_ => true);
        else
            _Deleted.Invalidate(datacenterId);
    }

    private async Task<IReadOnlyList<DeletedGuestDto>> ReadDeletedAsync(DatacenterRecord datacenter, bool refresh, CancellationToken ct)
    {
        IReadOnlyList<(int VmId, string? Name, IReadOnlyList<GuestRemainsBackupsDto> Groups)> found;
        PbsWriterSet? set = null;
        try
        {
            // Inventory first: unreachable, it throws and nothing is given as deleted; empty (not read yet), nothing is concluded.
            var guests = await inventory.GetGuestsAsync(datacenter, ct);
            if (guests.Count == 0)
            {
                _Deleted.Invalidate(datacenter.Id);
                return [];
            }

            var copies = await backups.GetCopiesAsync(datacenter, refresh, ct);
            var existing = guests.Select(g => g.VmId).ToList();
            var movedAway = await relocations.MovedAwayAsync(datacenter.Id, ct);
            found = GuestRemainsRules.Deleted(copies, existing, movedAway);
            if (found.Count > 0)
            {
                set = await TryWritersAsync(ct);
                var (others, blind) = await OthersAsync(datacenter, set, copies, ct);
                found = GuestRemainsRules.Deleted(copies, existing, movedAway, others, blind);
            }
        }
        catch (ApiException ex)
        {
            logger.LogInformation("VM supprimées de {Datacenter} : inventaire ou sauvegardes illisibles ({Message})", datacenter.Name, ex.Message);
            // An unreadable reading is not kept: the next one reads again.
            _Deleted.Invalidate(datacenter.Id);
            return [];
        }

        var list = new List<DeletedGuestDto>();
        if (found.Count == 0)
            return list;
        // PBS writers, PBS servers and log: read once for the datacenter, not once per VM.
        var servers = set is null ? [] : await pbsServers.GetAllAsync(ct);
        var deletions = await auditLog.GetGuestDeletionsAsync(datacenter.Id, [.. found.Select(f => f.VmId)], ct);
        foreach (var (vmId, notesName, read) in found)
        {
            var groups = Attach(datacenter, read, set, servers);
            var deletion = deletions.GetValueOrDefault(vmId);
            var last = groups[0];
            list.Add(new DeletedGuestDto
            {
                DatacenterId = datacenter.Id, VmId = vmId, Type = GuestRemainsRules.TypeOf(last.LastVolId),
                Name = deletion?.Name ?? notesName ?? string.Format(CultureInfo.CurrentCulture, Messages.Remains_DefaultName, vmId),
                DeletedAt = deletion?.At, DeletedBy = deletion?.By, Count = groups.Sum(g => g.Count), LastBackup = last.Last, LastStorage = last.Storage,
                Restore = GuestRemainsRules.LatestRestorable(groups)
            });
        }

        return list;
    }

    /// <summary>PBS writers of all the datacenters; unreadable: null (the groups stay as they are).</summary>
    private async Task<PbsWriterSet?> TryWritersAsync(CancellationToken ct)
    {
        try
        {
            return await writers.GetWritersAsync(false, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("VM supprimées : stockages PBS illisibles ({Message})", ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     The other datacenters (live VMs, backups read, same PBS + datastore + namespace) and the storages of this one that cannot
    ///     be judged: unreadable PBS writers (all its PBS storages), or an unreadable neighbor that writes to the same place. Nothing there is
    ///     given as deleted.
    /// </summary>
    private async Task<(IReadOnlyList<OtherDatacenterGuests> Others, IReadOnlyList<string> Blind)> OthersAsync(DatacenterRecord datacenter, PbsWriterSet? set,
        IReadOnlyList<BackupCopyDto> copies, CancellationToken ct)
    {
        var blind = new HashSet<string>(StringComparer.Ordinal);
        if (set is null)
        {
            blind.UnionWith(copies.Where(c => GuestRemainsRules.PbsSnapshot(c.VolId) is not null).Select(c => c.Storage));
            return ([], [.. blind]);
        }

        var mine = set.Writers.Where(w => w.Dto.DatacenterId == datacenter.Id).ToList();
        var result = new List<OtherDatacenterGuests>();
        foreach (var other in (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id))
        {
            var theirs = set.Writers.Where(w => w.Dto.DatacenterId == other.Id).ToList();
            try
            {
                var guests = await inventory.GetGuestsAsync(other, ct);
                if (guests.Count == 0)
                {
                    BlindUnread(mine, theirs, blind);
                    continue;
                }

                result.Add(new OtherDatacenterGuests([.. guests.Select(g => g.VmId)], await backups.GetCopiesAsync(other, false, ct),
                    theirs.Any(w => mine.Any(m => SameStore(m, w)))));
            }
            catch (ApiException ex)
            {
                logger.LogInformation("VM supprimées de {Datacenter} : {Other} illisible ({Message})", datacenter.Name, other.Name, ex.Message);
                BlindUnread(mine, theirs, blind);
            }
        }

        return (result, [.. blind]);
    }

    /// <summary>Storages of this datacenter that write to the same place as an unreadable neighbor.</summary>
    private static void BlindUnread(List<PbsWriterSource> mine, List<PbsWriterSource> theirs, HashSet<string> blind) =>
        blind.UnionWith(mine.Where(m => theirs.Any(w => SameStore(m, w))).Select(m => m.Dto.Storage));

    /// <summary>Same PBS server (host and port, or fingerprint), same datastore, same namespace.</summary>
    private static bool SameStore(PbsWriterSource a, PbsWriterSource b) =>
        string.Equals(a.Dto.Datastore, b.Dto.Datastore, StringComparison.Ordinal) && PbsContentRules.Namespace(a.Dto.Namespace) == PbsContentRules.Namespace(b.Dto.Namespace)
        && (string.Equals(a.Dto.Server, b.Dto.Server, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port
            || !string.IsNullOrEmpty(a.Fingerprint) && string.Equals(a.Fingerprint, b.Fingerprint, StringComparison.OrdinalIgnoreCase));

    public async Task<GuestRemainsDto> GetAsync(string datacenterId, int vmId, bool refresh, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        try
        {
            var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Remains_GuestExists, context.DisplayName));
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            // Gone: we look for what is left of it.
        }

        var unreadable = new List<string>();
        var groups = await GroupsAsync(datacenter, vmId, refresh, unreadable, ct);
        var jobs = await JobsAsync(datacenter, vmId, unreadable, ct);
        var sid = await HaAsync(datacenter, vmId, unreadable, ct);
        var deletion = await auditLog.GetGuestDeletionAsync(datacenterId, vmId, ct);
        GuestRemainsClientDto? client = null;
        if (deletion?.Pool is { Length: > 0 } pool)
        {
            var found = (await registry.GetAllAsync(ct)).FirstOrDefault(c => c.DatacenterId == datacenterId && c.Pool == pool);
            client = found is null ? null : new GuestRemainsClientDto(found.Code, found.Name);
        }

        var type = groups.Select(g => GuestRemainsRules.TypeOf(g.LastVolId)).FirstOrDefault(t => t is not null)
                   ?? (sid is null ? null : sid.StartsWith("ct:", StringComparison.Ordinal) ? GuestType.Lxc : GuestType.Qemu);
        return new GuestRemainsDto
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Type = type, Backups = groups, Jobs = jobs, HaSid = sid,
            Client = client, Unreadable = unreadable
        };
    }

    /// <summary>Its backups per storage, read again; a PBS storage is attached to the declared PBS server that carries it.</summary>
    private async Task<IReadOnlyList<GuestRemainsBackupsDto>> GroupsAsync(DatacenterRecord datacenter, int vmId, bool refresh, List<string> unreadable,
        CancellationToken ct)
    {
        IReadOnlyList<GuestRemainsBackupsDto> groups;
        try
        {
            // Reading shared with the Clients space and the backup report: read again only on request ("Read again").
            groups = GuestRemainsRules.Groups(await backups.GetCopiesAsync(datacenter, refresh, ct), vmId);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Restes de la VM {VmId} : sauvegardes de {Datacenter} illisibles ({Message})", vmId, datacenter.Name, ex.Message);
            unreadable.Add(Messages.Remains_Unreadable_Backups);
            return [];
        }

        return await WithServersAsync(datacenter, groups, ct);
    }

    /// <summary>Attaches each PBS storage to the declared PBS server that carries it (restore); unreadable PBS storages: as they are.</summary>
    private async Task<IReadOnlyList<GuestRemainsBackupsDto>> WithServersAsync(DatacenterRecord datacenter, IReadOnlyList<GuestRemainsBackupsDto> groups,
        CancellationToken ct)
    {
        if (groups.Count == 0)
            return groups;
        var set = await TryWritersAsync(ct);
        return set is null ? groups : Attach(datacenter, groups, set, await pbsServers.GetAllAsync(ct));
    }

    private static IReadOnlyList<GuestRemainsBackupsDto> Attach(DatacenterRecord datacenter, IReadOnlyList<GuestRemainsBackupsDto> groups, PbsWriterSet? set,
        IReadOnlyList<DatacenterRecord> servers)
    {
        if (set is null)
            return groups;
        return
        [
            .. groups.Select(g =>
            {
                var source = set.Writers.FirstOrDefault(w => w.Dto.DatacenterId == datacenter.Id && w.Dto.Storage == g.Storage);
                var server = source is null ? null : servers.FirstOrDefault(s => PbsWriterMatcher.Matches(s, source.Dto.Server, source.Port, source.Fingerprint));
                return source is null || server is null
                    ? g
                    : g with
                    {
                        ServerId = server.Id, ServerName = server.Name, Datastore = source.Dto.Datastore, Namespace = source.Dto.Namespace, Writer = source.Dto
                    };
            })
        ];
    }

    /// <summary>Scheduled backups whose VM list still mentions it.</summary>
    private async Task<IReadOnlyList<GuestRemainsJobDto>> JobsAsync(DatacenterRecord datacenter, int vmId, List<string> unreadable, CancellationToken ct)
    {
        try
        {
            var read = await config.GetBackupJobsAsync(datacenter.Id, ct);
            if (read.Error is not null)
            {
                unreadable.Add(Messages.Remains_Unreadable_Jobs);
                return [];
            }

            return [.. read.Jobs.Where(j => GuestRemainsRules.Cites(j, vmId)).Select(j => new GuestRemainsJobDto(j.Id, BackupPlannerRules.Name(j), j.VmIds.Count == 1))];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Restes de la VM {VmId} : sauvegardes programmées de {Datacenter} illisibles ({Message})", vmId, datacenter.Name, ex.Message);
            unreadable.Add(Messages.Remains_Unreadable_Jobs);
            return [];
        }
    }

    /// <summary>HA resource left without a VM ("vm:104" or "ct:104"); null: none.</summary>
    private async Task<string?> HaAsync(DatacenterRecord datacenter, int vmId, List<string> unreadable, CancellationToken ct)
    {
        try
        {
            var resources = await clients.CreateReader(datacenter).GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct);
            return resources.Select(r => r.Sid).FirstOrDefault(s => s == $"vm:{vmId}" || s == $"ct:{vmId}");
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Restes de la VM {VmId} : ressources HA de {Datacenter} illisibles ({Message})", vmId, datacenter.Name, ex.Message);
            unreadable.Add(Messages.Remains_Unreadable_Ha);
            return null;
        }
    }
}
