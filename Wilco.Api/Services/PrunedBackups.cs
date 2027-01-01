using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Proxmox prunes at the end of a backup, by number, whoever made the others: on a storage that another datacenter writes to, or may write to, the
///     retention of a scheduled backup could delete those of its VM of the same number. A number is free when no other datacenter uses it there, and
///     every backup that could go is proven to be that of the VM of this datacenter.
/// </summary>
internal sealed class PrunedBackups(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IPbsWriterService writers,
    IDatacenterRepository datacenters,
    IGuestOperationsService guests,
    ISettingsService settings,
    ILogger<PrunedBackups> logger)
{
    /// <summary>Configurations of backups read at the same time.</summary>
    private const int MaxParallelReads = 6;

    /// <summary>
    ///     Numbers of the VMs of <paramref name="job" /> whose backups it must not prune. Null: not known (a datacenter that may write there, or its backups,
    ///     cannot be read). When it prunes no more than <paramref name="previous" />, what it is today, only the VMs that it adds count.
    /// </summary>
    public async Task<IReadOnlyList<int>?> UnprovenAsync(DatacenterRecord datacenter, BackupJobDto job, BackupJobDto? previous, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(job.Storage))
            return [];
        try
        {
            var sharing = await writers.BackupStorageSharingAsync(datacenter, job.Storage, ct);
            if (sharing.Alone)
                return [];
            var rule = (await clients.CreateReader(datacenter).GetAsync<List<PveStorageConfig>>("storage", ct: ct)).FirstOrDefault(s => s.Storage == job.Storage)?.Retention;
            var retention = BackupRunRules.Retention(job) ?? rule;
            if (!StoragePurgeRules.HasRule(retention))
                return [];
            var living = await inventory.GetGuestsAsync(datacenter, ct);
            var numbers = BackupRunRules.Covered(job, living).Select(g => g.VmId).ToHashSet();
            if (previous is not null && previous.Storage == job.Storage && StoragePurgeRules.KeepsAtLeast(BackupRunRules.Retention(previous) ?? rule, retention))
                numbers.ExceptWith(BackupRunRules.Covered(previous, living).Select(g => g.VmId));
            if (numbers.Count == 0)
                return [];
            if (await UsedElsewhereAsync(datacenter, sharing, ct) is not { } unproven)
                return null;
            var backups = await ReadAsync(datacenter, job.Storage, [.. numbers.Except(unproven)], ct);
            var found = new ConcurrentBag<int>();
            await Parallel.ForEachAsync(backups, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads, CancellationToken = ct }, async (backup, token) =>
            {
                if (!await guests.IsBackupProvenAsync(datacenter.Id, backup.VmId, backup.VolId, token))
                    found.Add(backup.VmId);
            });
            return [.. numbers.Where(id => unproven.Contains(id) || found.Contains(id)).Order()];
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Backups of {Storage} on {Datacenter} cannot all be told apart: {Message}", job.Storage, datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Numbers of the VMs of the datacenters that write there, or may; null: one of them does not answer.</summary>
    private async Task<HashSet<int>?> UsedElsewhereAsync(DatacenterRecord datacenter, StorageSharing sharing, CancellationToken ct)
    {
        var others = (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id && sharing.Others.Contains(d.Id, StringComparer.Ordinal)).ToList();
        // Shared or doubtful, without a name to give: nothing is known.
        if (others.Count == 0)
            return null;
        var used = new HashSet<int>();
        foreach (var other in others)
            used.UnionWith((await inventory.GetGuestsAsync(other, ct)).Select(g => g.VmId));
        return used;
    }

    /// <summary>The backups of these numbers that a prune may take (not the protected ones), read again: a list kept may be old.</summary>
    private async Task<IReadOnlyList<(int VmId, string VolId)>> ReadAsync(DatacenterRecord datacenter, string storage, HashSet<int> vmIds, CancellationToken ct)
    {
        if (vmIds.Count == 0)
            return [];
        var seen = (await inventory.GetStoragesAsync(datacenter, ct)).Where(s => s.Storage == storage && s.Active).ToList();
        if (seen.Count == 0)
            throw ApiException.InvalidState($"{storage}: not active on any node");
        // The same content from each node, except for a folder that is only declared on each of them.
        var nodes = seen.Any(s => s.Shared) ? [seen[0].Node] : seen.Select(s => s.Node).Distinct(StringComparer.Ordinal).ToList();
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(OperationsSettings.BackupListingSeconds)));
        var reader = clients.CreateReader(datacenter);
        var contents = await Task.WhenAll(nodes.Select(node => reader.GetAsync<List<PveStorageContent>>(
            $"nodes/{Uri.EscapeDataString(node)}/storage/{Uri.EscapeDataString(storage)}/content", new Dictionary<string, string?> { ["content"] = "backup" }, timeout, ct)));
        return [.. contents.SelectMany(c => c).Where(b => b.Protected != 1).Select(b => (VmId: b.VmId ?? GuestRemainsRules.VmIdOf(b.VolId), b.VolId))
            .Where(b => b.VmId is { } id && vmIds.Contains(id)).Select(b => (b.VmId!.Value, b.VolId)).Distinct()];
    }
}
