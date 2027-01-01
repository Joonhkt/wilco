using System.Diagnostics;
using System.Globalization;
using System.Net;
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

public interface IStorageEditService
{
    /// <summary>
    ///     What a node lists to fill an add field (read-only): "lvm" (groups), "lvmthin" (thin pools of a group), "zfs"
    ///     (pools, state), "dir" (directories mounted by Proxmox), "iscsi" (targets of a portal), "cephfs", "rbd" (Ceph pools).
    /// </summary>
    Task<IReadOnlyList<StorageScanItemDto>> ScanAsync(string datacenterId, string kind, string? node, string? volumeGroup, string? portal, CancellationToken ct);

    /// <summary>Shares of an SMB server with the typed credentials (read-only; the password is neither kept nor logged).</summary>
    Task<IReadOnlyList<StorageScanItemDto>> CifsSharesAsync(string datacenterId, CifsSharesRequest request, CancellationToken ct);

    /// <summary>"Edit": configuration read, cluster nodes and VMs that have a disk or an ISO on it.</summary>
    Task<StorageEditFormDto> GetEditAsync(string datacenterId, string storage, CancellationToken ct);

    /// <summary>"Edit": armed, revalidated against the configuration read again (refused if VM disks are on it), PUT /storage/{id}, audited.</summary>
    Task<OperationResult> EditAsync(string datacenterId, string storage, StorageEditRequest request, AppUser user, CancellationToken ct);

    /// <summary>Disabled storages, absent from /cluster/resources: the "Storage" tab shows them to re-enable them (read-only).</summary>
    Task<IReadOnlyList<StorageSummary>> DisabledAsync(string datacenterId, CancellationToken ct);

    /// <summary>"Remove from Proxmox": what will no longer be visible and what prevents the removal (read-only).</summary>
    Task<StorageRemovalDto> GetRemovalAsync(string datacenterId, string storage, CancellationToken ct);

    /// <summary>"Remove from Proxmox": armed, refused while a VM has a disk or an ISO on it, DELETE /storage/{id} (data kept), audited.</summary>
    Task<OperationResult> RemoveAsync(string datacenterId, string storage, AppUser user, CancellationToken ct);
}

/// <summary>
///     Helper reads for adding, editing and removing a storage ("Storage" tab of the datacenter). Rules:
///     <see cref="StorageEditRules" />. Every write goes through the armed client (veto) and is audited on success as on failure.
/// </summary>
internal sealed class StorageEditService(
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IProxmoxClientFactory clients,
    IAuditService audit,
    ISettingsService settings,
    ILogger<StorageEditService> logger) : IStorageEditService
{
    public async Task<IReadOnlyList<StorageScanItemDto>> ScanAsync(string datacenterId, string kind, string? node, string? volumeGroup, string? portal,
        CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var on = await NodeAsync(datacenter, node, ct);
        var reader = clients.CreateReader(datacenter);
        switch (kind)
        {
            case "lvm":
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/scan/lvm", ct: ct), "vg",
                    e => F(Messages.StorageScan_Free, DisplayFormat.Bytes(Long(e, "free"))));
            case "lvmthin" when string.IsNullOrWhiteSpace(volumeGroup):
                // Without a group: the thin pools of each group of the node, "group/pool" (a single list to tick).
                var thin = new List<StorageScanItemDto>();
                foreach (var group in Items(await reader.GetAsync<JsonElement>($"nodes/{on}/scan/lvm", ct: ct), "vg", _ => null).Select(i => i.Value)
                             .Where(ProxmoxValidator.IsLvmName))
                {
                    thin.AddRange(Items(await reader.GetAsync<JsonElement>($"nodes/{on}/scan/lvmthin", new Dictionary<string, string?> { ["vg"] = group }, ct), "lv",
                            e => F(Messages.StorageScan_Used, DisplayFormat.Bytes(Long(e, "lv_size")),
                                (Long(e, "lv_size") == 0 ? 0 : 100 * Long(e, "used") / Long(e, "lv_size")).ToString(CultureInfo.CurrentCulture)))
                        .Select(i => i with { Value = $"{group}/{i.Value}" }));
                }

                return thin;
            case "lvmthin":
                if (!ProxmoxValidator.IsLvmName(volumeGroup))
                    throw ApiException.Validation(Messages.StorageAdd_VolumeGroup);
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/scan/lvmthin", new Dictionary<string, string?> { ["vg"] = volumeGroup }, ct), "lv",
                    e => F(Messages.StorageScan_Used, DisplayFormat.Bytes(Long(e, "lv_size")),
                        (Long(e, "lv_size") == 0 ? 0 : 100 * Long(e, "used") / Long(e, "lv_size")).ToString(CultureInfo.CurrentCulture)));
            case "zfs":
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/disks/zfs", ct: ct), "name",
                    e => F(Messages.StorageScan_Free, DisplayFormat.Bytes(Long(e, "free"))),
                    e => JsonRead.Str(e, "health") is { } health && !health.Equals("ONLINE", StringComparison.OrdinalIgnoreCase)
                        ? F(Messages.StorageScan_Degraded, JsonRead.Str(e, "name") ?? "", health) : null);
            case "dir":
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/disks/directory", ct: ct), "path", e => JsonRead.Str(e, "type"));
            case "iscsi":
                if (ProxmoxValidator.IscsiPortal(portal) is { } error)
                    throw ApiException.Validation(error);
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/scan/iscsi", new Dictionary<string, string?> { ["portal"] = portal!.Trim() }, ct),
                    "target", e => JsonRead.Str(e, "portal"));
            case "cephfs":
                return Items(await reader.GetAsync<JsonElement>($"nodes/{on}/ceph/fs", ct: ct), "name", e => JsonRead.Str(e, "data_pool"));
            case "rbd":
                return (await reader.GetAsync<List<PveCephPool>>($"nodes/{on}/ceph/pool", ct: ct) ?? [])
                    .Where(p => !string.IsNullOrEmpty(p.Name) && !p.Name.StartsWith('.')).DistinctBy(p => p.Name, StringComparer.Ordinal)
                    .OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new StorageScanItemDto { Value = p.Name, Detail = StoredText(p) }).ToList();
            default:
                throw ApiException.Validation(Messages.StorageScan_Kind);
        }
    }

    public async Task<IReadOnlyList<StorageScanItemDto>> CifsSharesAsync(string datacenterId, CifsSharesRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((StorageAddRules.Server(request.Server) ?? ProxmoxValidator.CifsUser(request.Username) ?? ProxmoxValidator.CifsDomain(request.Domain)) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var node = await NodeAsync(datacenter, null, ct);
        var query = new Dictionary<string, string?> { ["server"] = request.Server.Trim() };
        if (!string.IsNullOrWhiteSpace(request.Username))
            query["username"] = request.Username.Trim();
        if (!string.IsNullOrEmpty(request.Password))
            query["password"] = request.Password;
        if (!string.IsNullOrWhiteSpace(request.Domain))
            query["domain"] = request.Domain.Trim();
        try
        {
            // GET imposed by Proxmox (scan/cifs): the password only goes to Proxmox; an error is returned without it.
            return Items(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/scan/cifs", query, ct), "share", e => JsonRead.Str(e, "description"));
        }
        catch (ApiException ex)
        {
            var message = ex.Message;
            // The error may quote the request: the password hidden as entered and as written in a URL.
            foreach (var form in string.IsNullOrEmpty(request.Password) ? [] : new[] { request.Password, Uri.EscapeDataString(request.Password), WebUtility.UrlEncode(request.Password) })
                message = message.Replace(form, "***", StringComparison.OrdinalIgnoreCase);
            throw ApiException.Validation(message);
        }
    }

    public async Task<StorageEditFormDto> GetEditAsync(string datacenterId, string storage, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await ReadFormAsync(datacenter, storage, ct);
    }

    public async Task<OperationResult> EditAsync(string datacenterId, string storage, StorageEditRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var id = Id(storage);
        // Edit, enable and disable are three actions: what is stored says which one is asked, and signed.
        var current = await ReadFormAsync(datacenter, id, ct);
        var action = StorageEditRules.AuditAction(current, request);
        await EnsureArmedAsync(datacenter, user, action, id, ct);
        var label = $"{id} : {string.Join(',', request.Content)} ; {(request.Nodes.Count == 0 ? "*" : string.Join(',', request.Nodes))} ; "
                    + (request.Enabled ? "on" : "off");
        if (StorageEditRules.Validate(current, request) is { } error)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(label, error)
            });
            throw ApiException.Validation(error);
        }

        var result = await WriteAsync(datacenter, user, action, id, label,
            writer => writer.PutAsync($"storage/{Uri.EscapeDataString(id)}", StorageEditRules.Form(current, request), ct));
        return StorageEditRules.BackupJobsWarning(current, request) is { } warning ? result with { Warning = warning } : result;
    }

    public async Task<IReadOnlyList<StorageSummary>> DisabledAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var listed = await clients.CreateReader(datacenter).GetAsync<JsonElement>("storage", ct: ct);
        return listed.ValueKind != JsonValueKind.Array ? [] : StorageEditRules.Disabled(datacenter.Id, [.. listed.EnumerateArray().Select(PveJson.TextMap)]);
    }

    public async Task<StorageRemovalDto> GetRemovalAsync(string datacenterId, string storage, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var form = await ReadFormAsync(datacenter, Id(storage), ct);
        // Storage content and "ISO: storage" setting (storages of the other datacenters) read at the same time: an ISO storage designated
        // by the setting made us wait for each datacenter one after the other, dialog empty during that time.
        var content = ContentAsync(datacenter, form, ct);
        var isoSetting = IsoSettingFollowsAsync(datacenter, form.Id, ct);
        var (isoCount, isoBytes, backupCount, backupBytes) = await content;
        return new StorageRemovalDto
        {
            Id = form.Id, Type = form.Type, Target = form.Target, NodeCount = form.Nodes.Count == 0 ? form.ClusterNodes.Count : form.Nodes.Count,
            IsoCount = isoCount, IsoBytes = isoBytes, BackupCount = backupCount, BackupBytes = backupBytes, Uses = form.Uses, BackupJobs = form.BackupJobs,
            IsoSetting = await isoSetting
        };
    }

    public async Task<OperationResult> RemoveAsync(string datacenterId, string storage, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var id = Id(storage);
        await EnsureArmedAsync(datacenter, user, AuditActions.StorageRemove, id, ct);
        var form = await ReadFormAsync(datacenter, id, ct);
        var label = $"{id} ({form.Type} {form.Target})";
        if (StorageEditRules.RemovalRefusal(id, form.Uses) is { } refusal)
        {
            await audit.LogAsync(user, AuditActions.StorageRemove, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(label, refusal)
            });
            throw ApiException.Conflict(refusal);
        }

        var result = await WriteAsync(datacenter, user, AuditActions.StorageRemove, id, label,
            writer => writer.DeleteAsync($"storage/{Uri.EscapeDataString(id)}", ct: ct));
        // The "ISO: storage" setting that designated it goes back to automatic (announced in the dialog), unless another datacenter has a
        // storage with the same name: the setting, global, still designates it.
        if (await IsoSettingFollowsAsync(datacenter, id, ct))
            await settings.ResetAsync(IsoSettings.Storage.Key, user, ct);
        return StorageEditRules.BackupJobsWarning(form, null) is { } warning ? result with { Warning = warning } : result;
    }

    /// <summary>The global "ISO: storage" setting designates this storage of this datacenter (no other datacenter has one with the same name).</summary>
    private async Task<bool> IsoSettingFollowsAsync(DatacenterRecord datacenter, string id, CancellationToken ct)
    {
        var configured = settings.GetText(IsoSettings.Storage);
        if (!string.Equals(configured?.Trim(), id, StringComparison.Ordinal))
            return false;
        // The other datacenters read at the same time (a slow or unreachable datacenter no longer makes the others wait).
        var others = await Task.WhenAll((await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id).Select(async other =>
        {
            try
            {
                return (IReadOnlyCollection<string>?)[.. (await inventory.GetStoragesAsync(other, ct)).Select(s => s.Storage).Distinct(StringComparer.Ordinal)];
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Stockages du datacenter {Datacenter} illisibles : réglage ISO gardé", other.Name);
                return null;
            }
        }));

        return StorageEditRules.IsoSettingFollows(configured, id, others);
    }

    /// <summary>Write through the armed client (veto), audited on success and failure; the form is never logged.</summary>
    private async Task<OperationResult> WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string id, string label,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = id, Datacenter = datacenter, Details = label };
        try
        {
            await write(clients.CreateWriter(datacenter, user));
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with
            {
                Success = false, Duration = stopwatch.Elapsed, Detail = AuditDetail.Failure(label, ex.Message)
            });
            throw;
        }

        var number = await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed });
        inventory.Invalidate(datacenter.Id);
        logger.LogInformation("Stockage {Storage} de {Datacenter} : {Action} par {User} ({Label})", id, datacenter.Name, action, user.Email, label);
        return new OperationResult { OperationNumber = number };
    }

    /// <summary>Arming checked before any write (veto read again): a refusal is audited.</summary>
    private async Task EnsureArmedAsync(DatacenterRecord datacenter, AppUser user, string action, string id, CancellationToken ct)
    {
        try
        {
            await clients.EnsureArmedAsync(datacenter, user, OperationCodes.ForAudit(action, null), ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
            {
                EntityName = id, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(id, ex.Message)
            });
            throw;
        }
    }

    /// <summary>GET /storage/{id}, cluster nodes, then the VMs that have a disk or an ISO on it.</summary>
    private async Task<StorageEditFormDto> ReadFormAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        var id = Id(storage);
        var reader = clients.CreateReader(datacenter);
        var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"storage/{Uri.EscapeDataString(id)}", ct: ct));
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var jobs = BackupJobsAsync(datacenter, reader, id, ct);
        return StorageEditRules.Read(id, config, nodes, await UsesAsync(datacenter, reader, id, ct)) with { BackupJobs = await jobs };
    }

    /// <summary>Scheduled backups of the datacenter that write to this storage; unreadable list: none (the action does not depend on it).</summary>
    private async Task<IReadOnlyList<string>> BackupJobsAsync(DatacenterRecord datacenter, ProxmoxClient reader, string storage, CancellationToken ct)
    {
        try
        {
            var jobs = await reader.GetAsync<List<PveBackupJob>>("cluster/backup", ct: ct);
            return [.. jobs.Where(j => j.Storage == storage).Select(j => j.Id).Order(StringComparer.Ordinal)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Sauvegardes programmées de {Datacenter} illisibles ({Message})", datacenter.Name, ex.Message);
            return [];
        }
    }

    /// <summary>
    ///     Configuration of each VM and container (templates included), a few at a time. An unreadable configuration counts as a
    ///     VM that could use it: the refusal says so rather than letting a VM break.
    /// </summary>
    private async Task<IReadOnlyList<StorageUseDto>> UsesAsync(DatacenterRecord datacenter, ProxmoxClient reader, string storage, CancellationToken ct)
    {
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        using var gate = new SemaphoreSlim(8);
        var read = await Task.WhenAll(guests.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var kind = g.Type == GuestType.Lxc ? "lxc" : "qemu";
                var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"nodes/{g.Node}/{kind}/{g.VmId}/config", ct: ct));
                return (g.VmId, g.Name, g.Node, IsContainer: g.Type == GuestType.Lxc, Running: g.IsRunning,
                    Disks: (IEnumerable<GuestDisk>)GuestConfigParser.Parse(g.Type, config).Disks);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Stockage {Storage} : configuration de {Guest} illisible ({Message})", storage, g.Name, ex.Message);
                return (g.VmId, g.Name, g.Node, IsContainer: g.Type == GuestType.Lxc, Running: g.IsRunning,
                    Disks: (IEnumerable<GuestDisk>)[new GuestDisk { Key = "?", Storage = storage, Volume = "?" }]);
            }
            finally
            {
                gate.Release();
            }
        }));
        return StorageEditRules.Uses(storage, read);
    }

    /// <summary>ISOs and backups of the storage (number, size), read from an online node that sees it; unreadable: zero.</summary>
    private async Task<(int IsoCount, long IsoBytes, int BackupCount, long BackupBytes)> ContentAsync(DatacenterRecord datacenter, StorageEditFormDto form,
        CancellationToken ct)
    {
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var node = (form.Nodes.Count == 0 ? form.ClusterNodes : form.Nodes).FirstOrDefault(online.Contains);
        if (node is null || !form.Enabled)
            return default;
        try
        {
            var volumes = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{node}/storage/{Uri.EscapeDataString(form.Id)}/content", ct: ct);
            var list = volumes.ValueKind == JsonValueKind.Array ? volumes.EnumerateArray().ToList() : [];
            var isos = list.Where(v => JsonRead.Str(v, "content") == "iso").ToList();
            var backups = list.Where(v => JsonRead.Str(v, "content") == "backup").ToList();
            return (isos.Count, isos.Sum(v => Long(v, "size")), backups.Count, backups.Sum(v => Long(v, "size")));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Stockage {Storage} : contenu illisible depuis {Node} ({Message})", form.Id, node, ex.Message);
            return default;
        }
    }

    /// <summary>The requested node (if it belongs to the cluster and is online), otherwise the first online one.</summary>
    private async Task<string> NodeAsync(DatacenterRecord datacenter, string? node, CancellationToken ct)
    {
        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(node))
            return online.Contains(node, StringComparer.Ordinal) ? node : throw ApiException.InvalidState(F(Messages.StorageAdd_Offline, node));
        return online.FirstOrDefault() ?? throw ApiException.InvalidState(Messages.StorageAdd_NoNode);
    }

    /// <summary>Used useful size of a pool (ceph df "stored", failing that raw ÷ replication factor, like Ceph's "Pools" tab); null if empty or factor unknown (erasure).</summary>
    private static string? StoredText(PveCephPool pool) =>
        CephOverviewBuilder.StoredBytes(pool) is { } stored ? DisplayFormat.Bytes(stored)
        : pool.BytesUsed is > 0 and var used && CephOverviewBuilder.RawUsedRate(pool) is > 0 and var rate ? DisplayFormat.Bytes((long)(used / rate)) : null;

    private static string Id(string storage) =>
        ProxmoxValidator.StorageId(storage) is { } error ? throw ApiException.Validation(error) : storage;

    private static List<StorageScanItemDto> Items(JsonElement list, string key, Func<JsonElement, string?> detail, Func<JsonElement, string?>? warning = null) =>
        list.ValueKind != JsonValueKind.Array
            ? []
            : list.EnumerateArray()
                .Where(e => JsonRead.Str(e, key) is not null)
                .Select(e => new StorageScanItemDto { Value = JsonRead.Str(e, key)!, Detail = detail(e), Warning = warning?.Invoke(e) })
                .DistinctBy(i => i.Value, StringComparer.Ordinal)
                .OrderBy(i => i.Value, StringComparer.Ordinal)
                .ToList();

    private static long Long(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var value)
            ? value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n
            : value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : 0
            : 0;
}
