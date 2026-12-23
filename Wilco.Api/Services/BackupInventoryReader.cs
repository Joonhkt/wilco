using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>A backup read from a storage of a node (known VM; date and size as Proxmox gives them).</summary>
internal sealed record BackupInventoryEntry(int VmId, long? CTime, long? Size, string Storage, string VolId, string? Notes = null);

/// <summary>
///     Reading of the backups of all online nodes of a datacenter, shared by Health ("VM without a backup") and the client
///     status: backup storages in one call per node (each shared storage only once), then their content with bounded parallelism.
/// </summary>
internal interface IBackupInventoryReader
{
    /// <summary>
    ///     All backups of the active storages of the online nodes, ordered by node then storage; without those of an earlier VM with the same
    ///     no. (made before the creation of the current VM, <see cref="GuestCreationReader.ReadAllAsync" />), which are not its own. A no.
    ///     absent from <paramref name="living" /> (deleted VM) keeps the backups of its last VM: that is "what is left of it".
    /// </summary>
    Task<IReadOnlyList<BackupInventoryEntry>> ReadAsync(ProxmoxClient reader, string datacenterId, IEnumerable<NodeSummary> nodes, IReadOnlyCollection<int> living,
        CancellationToken ct);
}

internal sealed class BackupInventoryReader(ISettingsService settings, Data.IAuditRepository audit, ILogger<BackupInventoryReader> logger)
    : IBackupInventoryReader
{
    /// <summary>Storage contents read at the same time (fixed bound: there is no parallel reading parameter for backups).</summary>
    internal const int MaxParallelReads = 4;

    public async Task<IReadOnlyList<BackupInventoryEntry>> ReadAsync(ProxmoxClient reader, string datacenterId, IEnumerable<NodeSummary> nodes,
        IReadOnlyCollection<int> living, CancellationToken ct)
    {
        var seenShared = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<(string Node, string Storage)>();
        foreach (var node in nodes.Where(n => n.Online))
        {
            var storages = await reader.GetAsync<List<PveNodeStorage>>($"nodes/{node.Name}/storage",
                new Dictionary<string, string?> { ["content"] = "backup", ["enabled"] = "1" }, ct);
            targets.AddRange(BackupInventoryRules.SelectStorages(storages, seenShared).Select(s => (node.Name, s)));
        }

        // Listing a backup storage (especially a PBS, queried by Proxmox) can take much longer than the usual timeout.
        var listingTimeout = TimeSpan.FromSeconds(settings.GetInteger(HealthSettings.BackupListingSeconds));
        var contents = new IReadOnlyList<PveStorageContent>[targets.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, targets.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelReads, CancellationToken = ct },
            async (index, token) =>
            {
                var (node, storage) = targets[index];
                try
                {
                    contents[index] = await reader.GetAsync<List<PveStorageContent>>($"nodes/{node}/storage/{Uri.EscapeDataString(storage)}/content",
                        new Dictionary<string, string?> { ["content"] = "backup" }, listingTimeout, token);
                }
                catch (Exceptions.ApiException ex) when (ex.StatusCode == 504 && !token.IsCancellationRequested)
                {
                    // The silent storage is named in the log.
                    logger.LogWarning("Sauvegardes de {Datacenter} : le stockage {Storage} du nœud {Node} n'a pas répondu en {Seconds} s",
                        datacenterId, storage, node, listingTimeout.TotalSeconds);
                    throw;
                }
            });

        var created = await GuestCreationReader.ReadAllAsync(reader, datacenterId, audit, settings, ct, living);
        var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
        return BackupInventoryRules.WithoutEarlierGuests(BackupInventoryRules.Flatten(targets.Select(t => t.Storage).ToList(), contents), created, margin);
    }
}

/// <summary>Pure core of the backup reading: storages to read, flattening, latest backup per VM.</summary>
internal static class BackupInventoryRules
{
    /// <summary>Active storages to read; a shared storage already seen (<paramref name="seenShared" />) is not read again.</summary>
    internal static IReadOnlyList<string> SelectStorages(IEnumerable<PveNodeStorage> storages, ISet<string> seenShared)
    {
        var selected = new List<string>();
        foreach (var storage in storages.Where(s => s.Active != 0))
        {
            if (storage.Shared == 1 && !seenShared.Add(storage.Storage))
                continue;
            selected.Add(storage.Storage);
        }

        return selected;
    }

    /// <summary>Flattens the contents (one per storage, same order as <paramref name="storages" />): only the lines of a VM are kept.</summary>
    internal static IReadOnlyList<BackupInventoryEntry> Flatten(IReadOnlyList<string> storages, IReadOnlyList<IReadOnlyList<PveStorageContent>> contents)
    {
        var entries = new List<BackupInventoryEntry>();
        for (var i = 0; i < storages.Count; i++)
        {
            // Failed PBS verification: the copy does not count as a backup of the VM.
            entries.AddRange(contents[i].Where(c => c.VmId is not null && BackupProtectionRules.Protects(VerificationState(c.Verification)))
                .Select(c => new BackupInventoryEntry(c.VmId!.Value, c.CTime, c.Size, storages[i], c.VolId, c.Notes)));
        }

        return entries;
    }

    /// <summary>
    ///     Without the backups of an earlier VM with the same no. (made before <paramref name="created" />, a birth date certain from the log and tasks: no margin): the latest backup
    ///     of a VM with a reused no. is not that of the old one. A no. without a creation date keeps everything.
    /// </summary>
    internal static IReadOnlyList<BackupInventoryEntry> WithoutEarlierGuests(IReadOnlyList<BackupInventoryEntry> entries,
        IReadOnlyDictionary<int, DateTimeOffset> created, TimeSpan margin) =>
        [.. entries.Where(e => e.CTime is not { } at || !created.TryGetValue(e.VmId, out var since)
                               || GuestCreationRules.Ownership(DateTimeOffset.FromUnixTimeSeconds(at), new GuestCreation(since, null), margin) != BackupOwnership.Earlier)];

    /// <summary>State of the last PBS verification ("ok", "failed"); null without verification.</summary>
    internal static string? VerificationState(System.Text.Json.JsonElement? verification) =>
        verification is { ValueKind: System.Text.Json.JsonValueKind.Object } v && v.TryGetProperty("state", out var state)
                                                                               && state.ValueKind == System.Text.Json.JsonValueKind.String
            ? state.GetString()
            : null;

    /// <summary>Date (Unix seconds) of the latest backup of each VM; a backup without a date counts as 0.</summary>
    internal static Dictionary<int, long> LatestByVm(IEnumerable<BackupInventoryEntry> entries)
    {
        var latest = new Dictionary<int, long>();
        foreach (var entry in entries)
            latest[entry.VmId] = Math.Max(latest.GetValueOrDefault(entry.VmId), entry.CTime ?? 0);
        return latest;
    }
}
