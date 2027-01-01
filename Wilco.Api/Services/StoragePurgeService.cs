using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>"Prune according to the rule" of a storage ("Storage" tab of the datacenter, no. 3335).</summary>
public interface IStoragePurgeService
{
    /// <summary>Proxmox dry run (GET …/prunebackups) on each relevant node, counted: nothing is deleted.</summary>
    Task<StoragePurgePreviewDto> PreviewAsync(string datacenterId, string storage, CancellationToken ct);

    /// <summary>
    ///     Prune confirmed by the name typed again and the preview shown (mandatory): armed, only one at a time per storage, then a job that deletes
    ///     one by one the shown backups still removed by the rule (DELETE …/content/{volid}), audited.
    /// </summary>
    Task<JobDto> PurgeAsync(string datacenterId, string storage, StoragePurgeRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Prune of a storage according to its own retention rule ("prune-backups"), like the Proxmox button but with the preview first:
///     the protected backups and the last one of each VM remain (<see cref="StoragePurgeRules" />). A shared storage is pruned from
///     one node, a local storage on each node that carries it. Every write goes through the armed client (veto) and is audited on success as on failure.
/// </summary>
internal sealed class StoragePurgeService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    IPbsWriterService writers,
    TimeProvider time,
    ILogger<StoragePurgeService> logger) : IStoragePurgeService
{
    /// <summary>Previews shown (dialog and MCP tool), by identifier: the backups they showed, until they expire.</summary>
    private readonly ConcurrentDictionary<string, ShownPreview> _Shown = new(StringComparer.Ordinal);

    /// <summary>Running prune per storage ("datacenter|storage"): its job, or null while it is being launched. Only one at a time.</summary>
    private readonly Dictionary<string, string?> _Running = new(StringComparer.Ordinal);

    private readonly Lock _Gate = new();

    public async Task<StoragePurgePreviewDto> PreviewAsync(string datacenterId, string storage, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (await SharedAsync(datacenter, Id(storage), ct) is { } shared)
            return new StoragePurgePreviewDto { Storage = storage, Refusal = shared };
        var preview = await ReadAsync(datacenter, Id(storage), ct);
        if (preview.Refusal is not null)
            return preview;
        // Kept server side: the prune will only delete these backups (same identifier for the same preview, delay refreshed).
        var now = time.GetUtcNow();
        foreach (var old in _Shown.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToList())
            _Shown.TryRemove(old, out _);
        var id = StoragePurgeRules.PreviewId(datacenter.Id, preview);
        _Shown[id] = new ShownPreview(datacenter.Id, preview.Storage, preview.Rule, preview.RemoveVolumes,
            now.AddMinutes(Math.Max(1, settings.GetInteger(StorageSettings.PurgePreviewMinutes))));
        return preview with { PreviewId = id };
    }

    public async Task<JobDto> PurgeAsync(string datacenterId, string storage, StoragePurgeRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var id = Id(storage);
        var title = F(Messages.StoragePurge_Title, id);
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(AuditActions.StoragePurge, null), ct);
        }
        catch (ApiException ex)
        {
            await FailedAsync(datacenter, user, id, title, ex.Message);
            throw;
        }

        // Mandatory preview: the prune only deletes what the dialog (or the MCP tool) showed.
        if (string.IsNullOrWhiteSpace(request.PreviewId))
        {
            var missing = F(Messages.StoragePurge_NoPreview, id);
            await FailedAsync(datacenter, user, id, title, missing);
            throw ApiException.Validation(missing);
        }

        var key = $"{datacenter.Id}|{id}";
        bool busy;
        lock (_Gate)
        {
            busy = _Running.TryGetValue(key, out var running) && (running is null || jobs.Get(running) is { IsFinished: false });
            if (!busy)
                _Running[key] = null;
        }

        if (busy)
        {
            await FailedAsync(datacenter, user, id, title, Messages.StoragePurge_Busy);
            throw ApiException.Conflict(Messages.StoragePurge_Busy);
        }

        try
        {
            var job = await StartAsync(datacenter, id, title, request, user, ct);
            lock (_Gate)
                _Running[key] = job.Id;
            return job;
        }
        catch
        {
            lock (_Gate)
                _Running.Remove(key);
            throw;
        }
    }

    /// <summary>
    ///     Shown preview read again, storage read again right now: deletes one by one the shown backups still removed by the rule (never
    ///     another one), reports the shown ones that are absent and the new ones not touched. Every refusal is audited.
    /// </summary>
    private async Task<JobDto> StartAsync(DatacenterRecord datacenter, string id, string title, StoragePurgeRequest request, AppUser user, CancellationToken ct)
    {
        if (!_Shown.TryGetValue(request.PreviewId!.Trim(), out var shown) || shown.Expires <= time.GetUtcNow() || shown.DatacenterId != datacenter.Id
            || shown.Storage != id)
        {
            var expired = F(Messages.StoragePurge_PreviewExpired, id);
            await FailedAsync(datacenter, user, id, title, expired);
            throw ApiException.Conflict(expired);
        }

        if (await SharedAsync(datacenter, id, ct) is { } shared)
        {
            await FailedAsync(datacenter, user, id, title, shared);
            throw ApiException.InvalidState(shared);
        }

        var preview = await ReadAsync(datacenter, id, ct);
        if (StoragePurgeRules.Refusal(preview, request.Confirm) is { } refusal)
        {
            await FailedAsync(datacenter, user, id, title, refusal);
            throw ApiException.Validation(refusal);
        }

        var selection = StoragePurgeRules.Select(shown.Volumes, preview);
        if (StoragePurgeRules.Changed(preview, shown.Rule) || selection.Delete.Count == 0)
        {
            var changed = F(Messages.StoragePurge_Changed, id);
            await FailedAsync(datacenter, user, id, title, changed);
            throw ApiException.Conflict(changed);
        }

        _Shown.TryRemove(request.PreviewId.Trim(), out _);
        var details = StoragePurgeRules.AuditText(preview, selection);
        var steps = selection.Delete.Select(v => new JobStep(F(Messages.StoragePurge_StepVolume, v.VolId, v.Node), async token =>
        {
            if (await SharedAsync(datacenter, id, token) is { } since)
            {
                await FailedAsync(datacenter, user, id, title, since);
                throw ApiException.InvalidState(since);
            }

            // Rule and backups read again right before: protected since, or kept by a changed rule, the backup stays.
            var now = await ReadAsync(datacenter, id, token);
            if (StoragePurgeRules.Changed(now, shown.Rule) || StoragePurgeRules.Select([v], now).Delete.Count == 0)
                throw new JobStepSkippedException(F(Messages.StoragePurge_KeptNow, v.VolId));
            return await WriteAsync(datacenter, user, id, v.Node, $"{details}{Words.Semicolon}{v.VolId}",
                w => w.DeleteAsync($"nodes/{Uri.EscapeDataString(v.Node)}/storage/{Uri.EscapeDataString(id)}/content/{Uri.EscapeDataString(v.VolId)}", ct: token));
        })).ToList();
        // Shown ones absent, new ones left: reported at the end of the job, without touching anything.
        steps.AddRange(StoragePurgeRules.Notes(selection).Select(note => new JobStep(note, _ => throw new JobStepSkippedException(note))));
        return await jobs.StartAsync(ToolIds.StoragePurge, title, datacenter, user, steps, 1, $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}?tab=storage");
    }

    /// <summary>
    ///     Reason to delete nothing: the rule of a storage that another datacenter also writes on would remove its backups too. A datacenter that
    ///     may write there but cannot be read counts as one. Null: this datacenter is alone there.
    /// </summary>
    private async Task<string?> SharedAsync(DatacenterRecord datacenter, string id, CancellationToken ct) =>
        (await writers.BackupStorageSharingAsync(datacenter, id, ct)).Refusal(id);

    /// <summary>Storage rule, relevant nodes, dry run and sizes ("backup" content) of each, names of the VMs.</summary>
    private async Task<StoragePurgePreviewDto> ReadAsync(DatacenterRecord datacenter, string id, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"storage/{Uri.EscapeDataString(id)}", ct: ct));
        if (!(config.GetValueOrDefault("content") ?? "").Split(',').Contains("backup", StringComparer.Ordinal) && config.GetValueOrDefault("type") != "pbs")
            throw ApiException.InvalidState(F(Messages.StoragePurge_NoBackup, id));
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var rows = (await inventory.GetStoragesAsync(datacenter, ct)).Where(s => s.Storage == id && s.Active && online.Contains(s.Node)).ToList();
        var shared = rows.Any(r => r.Shared) || config.GetValueOrDefault("shared") == "1" || config.GetValueOrDefault("type") is "pbs" or "nfs" or "cifs" or "cephfs";
        var nodes = rows.Select(r => r.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
            throw ApiException.InvalidState(F(Messages.StoragePurge_NoNode, id));
        if (shared)
            nodes = [nodes[0]];
        // Without a retention rule, Proxmox answers with a raw error in English ("no prune-backups options configured"): refusal in French
        // before reading it.
        if (!StoragePurgeRules.HasRule(config.GetValueOrDefault("prune-backups")))
            return StoragePurgeRules.Preview(id, null, nodes, [], new Dictionary<string, long>(), new Dictionary<int, string>());
        var entries = new List<StoragePruneEntry>();
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            var path = $"nodes/{node}/storage/{Uri.EscapeDataString(id)}";
            entries.AddRange(StoragePurgeRules.Parse(node, await reader.GetAsync<JsonElement>($"{path}/prunebackups", ct: ct)));
            var content = await reader.GetAsync<JsonElement>($"{path}/content", new Dictionary<string, string?> { ["content"] = "backup" }, ct);
            if (content.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var volume in content.EnumerateArray())
            {
                if (volume.TryGetProperty("volid", out var volid) && volid.ValueKind == JsonValueKind.String
                                                                 && volume.TryGetProperty("size", out var size) && size.TryGetInt64(out var bytes))
                    sizes[$"{node}/{volid.GetString()}"] = bytes;
            }
        }

        var names = (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        return StoragePurgeRules.Preview(id, config.GetValueOrDefault("prune-backups"), nodes, entries, sizes, names);
    }

    /// <summary>DELETE …/prunebackups through the armed client (veto): the Proxmox task followed, the write audited on success as on failure.</summary>
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string id, string node, string details, Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = id, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, AuditActions.StoragePurge, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, $"{node} : {details}", user);
            inventory.Invalidate(datacenter.Id);
            logger.LogInformation("Stockage {Storage} de {Datacenter} purgé selon sa règle sur {Node} par {User}", id, datacenter.Name, node, user.Email);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.StoragePurge, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message));
            throw;
        }
    }

    private async Task FailedAsync(DatacenterRecord datacenter, AppUser user, string id, string asked, string reason) =>
        await audit.LogAsync(user, AuditActions.StoragePurge, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(asked, reason) });

    /// <summary>Shown preview kept server side: datacenter, storage, rule and backups it removed, expiry.</summary>
    private sealed record ShownPreview(string DatacenterId, string Storage, string Rule, IReadOnlyList<StoragePurgeVolumeDto> Volumes, DateTimeOffset Expires);

    private static string Id(string storage) =>
        ProxmoxValidator.StorageId(storage) is { } error ? throw ApiException.Validation(error) : storage;
}
