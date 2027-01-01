using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     "Restore" from PBS › Content: a backup of a PBS datastore, read again on the server, restored by a datacenter that
///     writes to this datastore (PBS storage of Proxmox) to a new machine; the "in place" restore goes through the one of the
///     VM page (GuestOperationsService.RestoreAsync), which checks the name, the stop and the rights.
/// </summary>
public interface IPbsRestoreService
{
    /// <summary>Storage of the datacenter, volume, free number, nodes and machine that still holds the backup number.</summary>
    Task<PbsRestoreOptionsDto> GetOptionsAsync(string datacenterId, string serverId, string store, string? ns, string backupType, string backupId,
        DateTimeOffset time, CancellationToken ct);

    /// <summary>Restores to a new machine (free number, online node out of maintenance), audited, task followed.</summary>
    Task<OperationResult> RestoreAsync(string datacenterId, string serverId, string store, string? ns, PbsRestoreRequest request, AppUser user,
        CancellationToken ct);

    /// <summary>Same choices for a backup of a file storage (directory, NAS: vzdump file), restored to a new machine.</summary>
    Task<PbsRestoreOptionsDto> GetFileOptionsAsync(string datacenterId, string storage, string volId, CancellationToken ct);

    /// <summary>Restores the vzdump archive <c>request.VolId</c> to a new machine (same checks as from PBS).</summary>
    Task<OperationResult> RestoreFileAsync(string datacenterId, PbsRestoreRequest request, AppUser user, CancellationToken ct);
}

internal sealed class PbsRestoreService(
    IPbsServerRepository servers,
    IPbsService pbs,
    IPbsWriterService writers,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    IAccessContext access,
    MaintenanceRegistry maintenances,
    TimeProvider time,
    ILogger<PbsRestoreService> logger,
    PbsKeylessRestore keyless) : IPbsRestoreService
{
    public async Task<PbsRestoreOptionsDto> GetOptionsAsync(string datacenterId, string serverId, string store, string? ns, string backupType,
        string backupId, DateTimeOffset time, CancellationToken ct)
    {
        var create = access.Scope(Capabilities.VmCreate);
        var backups = access.Scope(Capabilities.VmBackups);
        // Datacenter outside any scope: unknown to the person (same answer as for a datacenter that does not exist).
        if (!create.TouchesDatacenter(datacenterId) && !backups.TouchesDatacenter(datacenterId)
            && !access.Scope(Capabilities.Infrastructure).TouchesDatacenter(datacenterId))
            throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));
        var (datacenter, writer, shared, server) = await WriterAsync(datacenterId, serverId, store, ns, ct);
        var canCreate = create.CoversDatacenter(datacenter.Id);
        if (!canCreate && !backups.TouchesDatacenter(datacenter.Id))
            throw ApiException.Forbidden(Denied(Capabilities.VmCreate, datacenter.Name));

        var snapshot = await SnapshotAsync(serverId, store, ns, backupType, backupId, time, ct);
        var volId = PbsRestoreRules.VolId(writer.Storage, snapshot.BackupType, snapshot.BackupId, snapshot.Time);
        var (keyRefused, keylessRefusal, _) = await KeyStateAsync(datacenter, server, writer.Storage, snapshot, store, ns, ct);
        return await OptionsAsync(datacenter, writer.Storage, shared, PbsRestoreRules.GuestTypeOf(snapshot.BackupType)!.Value, snapshot.BackupId, volId,
            create, backups, canCreate, ct) with { KeyRefused = keyRefused, KeylessRefusal = keylessRefusal };
    }

    public async Task<PbsRestoreOptionsDto> GetFileOptionsAsync(string datacenterId, string storage, string volId, CancellationToken ct)
    {
        var create = access.Scope(Capabilities.VmCreate);
        var backups = access.Scope(Capabilities.VmBackups);
        if (!create.TouchesDatacenter(datacenterId) && !backups.TouchesDatacenter(datacenterId)
            && !access.Scope(Capabilities.Infrastructure).TouchesDatacenter(datacenterId))
            throw ApiException.NotFound(F(Messages.Error_Datacenter_NotFound, datacenterId));
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var canCreate = create.CoversDatacenter(datacenter.Id);
        if (!canCreate && !backups.TouchesDatacenter(datacenter.Id))
            throw ApiException.Forbidden(Denied(Capabilities.VmCreate, datacenter.Name));
        var (type, backupId) = FileArchive(storage, volId);
        var shared = await writers.IsFileStorageSharedAsync(datacenter, storage, ct);
        return await OptionsAsync(datacenter, storage, shared, type, backupId, volId, create, backups, canCreate, ct);
    }

    /// <summary>Type and number of the machine of a vzdump archive "storage:backup/vzdump-qemu-104-…"; 400 otherwise.</summary>
    private static (GuestType Type, string BackupId) FileArchive(string storage, string volId)
    {
        if (ProxmoxValidator.StorageId(storage) is { } error)
            throw ApiException.Validation(error);
        return PbsRestoreRules.FileArchive(storage, volId) ?? throw ApiException.Validation(Messages.PbsRestore_FileArchive);
    }

    private async Task<PbsRestoreOptionsDto> OptionsAsync(DatacenterRecord datacenter, string storage, bool shared, GuestType type, string backupId, string volId,
        AccessScope create, AccessScope backups, bool canCreate, CancellationToken ct)
    {
        var next = await VmIds.NextAsync(clients.CreateReader(datacenter), ct);
        // The backup groups of the datacenter's PBS count as taken (cached reading of PBS Content).
        var groups = await pbs.GetBackupGroupIdsAsync(datacenter.Id, ct);
        var guestsTask = inventory.GetGuestsAsync(datacenter, ct);
        var holder = int.TryParse(backupId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
            ? (await guestsTask).FirstOrDefault(g => g.VmId == vmId && g.Type == type && !g.IsTemplate)
            : null;
        // The original host first (the machine that still holds the number), then the most free RAM.
        var loads = PbsRestoreRules.OrderNodes(await NodeLoadsAsync(datacenter, type, ct), holder?.Node);
        var nodes = loads.Select(n => n.Name).ToList();
        var (name, origins, size) = await BackupConfigAsync(datacenter, holder?.Node ?? (nodes.Count > 0 ? nodes[0] : null), volId, ct);
        // "In place" only on the same machine: a VM that has taken over the number (other name) is never offered, so never overwritten.
        var existing = PbsRestoreRules.IsSameMachine(holder, name) ? holder : null;
        var canInPlace = existing is not null && backups.CoversGuest(datacenter.Id, existing.VmId, existing.Pool);
        canCreate = PbsRestoreRules.CanRestoreToNew(create, backups, datacenter.Id, existing, shared);
        if (!canCreate && !canInPlace)
            throw ApiException.Forbidden(Denied(Capabilities.VmCreate, datacenter.Name));
        // "In place" only: nothing of the rest of the datacenter (names, nodes, storages, numbers taken), which only serves the new VM.
        if (!canCreate)
            return new PbsRestoreOptionsDto
            {
                DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, Storage = storage, VolId = volId, BackupName = name, Cores = size.Cores,
                MemoryMb = size.MemoryMb, Existing = existing, CanCreate = false, CanRestoreInPlace = canInPlace
            };

        var storages = await DiskStoragesAsync(datacenter, type, nodes, ct);
        var usedNames = (await guestsTask).Select(g => g.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
        return new PbsRestoreOptionsDto
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, Storage = storage, VolId = volId,
            // The deleted VM gets its number back if it is free, otherwise the next free one.
            NextVmId = PbsRestoreRules.SuggestedVmId(backupId, (await guestsTask).Select(g => g.VmId), next, groups),
            FirstFreeVmId = PbsRestoreRules.FirstFreeVmId(next, (await guestsTask).Select(g => g.VmId), groups), PbsGroupIds = [.. groups.Order()], BackupName = name, Cores = size.Cores, MemoryMb = size.MemoryMb, NewName = PbsRestoreRules.ProposedName(name, existing?.Name, backupId, type), UsedNames = usedNames,
            Nodes = nodes, NodeLoads = loads, OriginNode = existing is not null && nodes.Contains(existing.Node, StringComparer.Ordinal) ? existing.Node : null,
            Storages = storages, OriginStorages = origins, Existing = existing, CanCreate = canCreate, CanRestoreInPlace = canInPlace
        };
    }

    /// <summary>Active storages of the given nodes that accept the machine disks (the freest first).</summary>
    private async Task<List<StorageSummary>> DiskStoragesAsync(DatacenterRecord datacenter, GuestType type, IReadOnlyList<string> nodes, CancellationToken ct)
    {
        var content = type == GuestType.Lxc ? "rootdir" : "images";
        return (await inventory.GetStoragesAsync(datacenter, ct))
            .Where(s => s.Active && nodes.Contains(s.Node, StringComparer.Ordinal) && s.Accepts(content))
            .OrderByDescending(s => s.Total - s.Used).ToList();
    }

    public async Task<OperationResult> RestoreAsync(string datacenterId, string serverId, string store, string? ns, PbsRestoreRequest request,
        AppUser user, CancellationToken ct)
    {
        if (PbsRestoreRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var (datacenter, writer, shared, server) = await WriterAsync(datacenterId, serverId, store, ns, ct);
        if (writer.Storage != request.Storage)
            throw ApiException.Validation(F(Messages.PbsRestore_NoWriter, datacenter.Name, store));
        var snapshot = await SnapshotAsync(serverId, store, ns, request.BackupType, request.BackupId, request.Time, ct);
        var volume = PbsRestoreRules.VolId(writer.Storage, snapshot.BackupType, snapshot.BackupId, snapshot.Time);
        // Storage with a key, plaintext backup: Proxmox would refuse and leave a half-made VM; never launched as is. Only the
        // chosen keyless path, if possible, goes (temporary storage set then always removed). Otherwise: as before.
        var (keyRefused, keylessRefusal, source) = await KeyStateAsync(datacenter, server, writer.Storage, snapshot, store, ns, ct);
        PbsKeylessPlan? plan = null;
        if (keyRefused)
        {
            if (!request.Keyless)
                throw ApiException.InvalidState(Messages.PbsRestore_KeyRefused);
            if (keylessRefusal is not null)
                throw ApiException.InvalidState($"{Messages.PbsRestore_KeyRefused} {keylessRefusal}");
            var temp = PbsRestoreRules.TempStorageId(request.NewVmId);
            plan = new PbsKeylessPlan(source!, temp, request.Node, PbsOperationRules.Label(request.BackupType, request.BackupId), server.TokenId,
                server.TokenSecret);
            volume = PbsRestoreRules.OnStorage(volume, temp);
        }

        return await RestoreCoreAsync(datacenter, shared, request, volume, snapshot.Time, user, ct, plan);
    }

    public async Task<OperationResult> RestoreFileAsync(string datacenterId, PbsRestoreRequest request, AppUser user, CancellationToken ct)
    {
        if (PbsRestoreRules.Validate(request) is { } error)
            throw ApiException.Validation(error);
        var (type, backupId) = FileArchive(request.Storage, request.VolId);
        if (backupId != request.BackupId || PbsRestoreRules.GuestTypeOf(request.BackupType) != type)
            throw ApiException.Validation(Messages.PbsRestore_FileArchive);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var shared = await writers.IsFileStorageSharedAsync(datacenter, request.Storage, ct);
        return await RestoreCoreAsync(datacenter, shared, request, request.VolId, request.Time, user, ct);
    }

    private async Task<OperationResult> RestoreCoreAsync(DatacenterRecord datacenter, bool shared, PbsRestoreRequest request, string volId, DateTimeOffset at,
        AppUser user, CancellationToken ct, PbsKeylessPlan? keylessPlan = null)
    {
        var type = PbsRestoreRules.GuestTypeOf(request.BackupType)!.Value;
        if (!(await NodesAsync(datacenter, type, ct)).Contains(request.Node, StringComparer.Ordinal))
            throw ApiException.InvalidState(F(Messages.PbsRestore_NodeUnavailable, request.Node));

        // Free number in the cluster (GET /cluster/nextid?vmid=N: 400 if it is taken).
        await VmIds.EnsureFreeAsync(clients.CreateReader(datacenter), request.NewVmId, ct);

        var label = PbsOperationRules.Label(request.BackupType, request.BackupId);
        // Right on the original machine: the data of a machine one does not see is not copied. A VM that holds the same number is only
        // the original if it has the backed-up name (shared datastore: the backup may come from another datacenter).
        var holder = int.TryParse(request.BackupId, NumberStyles.None, CultureInfo.InvariantCulture, out var originId)
            ? (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == originId && g.Type == type && !g.IsTemplate)
            : null;
        var (backupName, origins, _) = await BackupConfigAsync(datacenter, holder?.Node ?? request.Node, volId, ct);
        var origin = PbsRestoreRules.IsSameMachine(holder, backupName) ? holder : null;
        if (!PbsRestoreRules.CanRestoreToNew(access.Scope(Capabilities.VmCreate), access.Scope(Capabilities.VmBackups), datacenter.Id, origin, shared))
            throw ApiException.Forbidden(F(Messages.PbsRestore_OriginDenied, label));
        // Copy started next to the original: same fixed IP, two machines on the same address; refused (the window greys out the box).
        // Without a key: the backup configuration cannot be read before the temporary storage, the cards cannot be disconnected.
        if ((request.StartAfter || request.LiveRestore) && PbsRestoreRules.StartAfterRefusal(origin, request.LinkDown && keylessPlan is null) is { } startRefusal)
            throw ApiException.Validation(startRefusal);
        // "Original storages" on a node that does not have them: Proxmox would fail in the middle of the task; short refusal before.
        if (request.TargetStorage.Length == 0
            && PbsRestoreRules.MissingOrigins(origins, await DiskStoragesAsync(datacenter, type, [request.Node], ct), request.Node) is { Count: > 0 } missing)
        {
            throw ApiException.Validation(F(Messages.PbsRestore_OriginStorageMissing, ObjectList.Block(missing),
                request.Node));
        }
        // The task names the source and its date ("compta (21/10 02:55)"), not the copy about to be created.
        var source = PbsRestoreRules.Source(backupName, label, TimeZoneInfo.ConvertTime(at, time.LocalTimeZone));
        // Number free at launch (EnsureFreeAsync above): a VM left half-made after the failure is that of this restore.
        var extras = new RestoreExtras(keylessPlan is null ? [] : [keyless.CreateStep(datacenter, user, keylessPlan)],
            keylessPlan is null ? [] : [keyless.RemoveStep(datacenter, user, keylessPlan)], CleanHalf: true);
        return await guests.RestoreToNewAsync(datacenter.Id, request.Node, type, request.NewVmId, volId, label, source, request.StartAfter,
            request.Name, request.TargetStorage, request.LinkDown, user, ct, isCopy: origin is not null, regenerateMac: request.RegenerateMac,
            liveRestore: request.LiveRestore, bwlimitMbps: request.BwlimitMbps, extras: extras);
    }

    /// <summary>
    ///     Name of the backed-up machine and storages of its disks, read in the backup configuration (vzdump/extractconfig);
    ///     empty if unreadable; plus vCPU and RAM of the machine (null if absent).
    /// </summary>
    private async Task<(string Name, IReadOnlyList<string> Storages, (int? Cores, long? MemoryMb) Size)> BackupConfigAsync(DatacenterRecord datacenter, string? node, string volId,
        CancellationToken ct)
    {
        if (node is null)
            return ("", [], (null, null));
        try
        {
            var text = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volId }, ct);
            var config = text.ValueKind == JsonValueKind.String ? text.GetString() : null;
            return (PbsRestoreRules.BackupName(config), RestoreAccessRules.ParseConfig(config).Storages, PbsRestoreRules.BackupSize(config));
        }
        catch (ProxmoxApiException ex)
        {
            // Configuration unreadable: "in place" is not offered (a machine is not overwritten without knowing it is the same one).
            logger.LogInformation("Configuration de {VolId} illisible sur {Datacenter} : {Message}", volId, datacenter.Name, ex.Message);
            return ("", [], (null, null));
        }
    }

    private static string Denied(string function, string datacenter) =>
        F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(function)?.Label ?? function,
            F(Messages.Roles_Scope_Datacenter, datacenter));

    /// <summary>Datacenter and its PBS storage that writes to this datastore and this namespace of the server; 404 / 409 otherwise.</summary>
    private async Task<(DatacenterRecord Datacenter, PbsWriterDto Writer, bool Shared, DatacenterRecord Server)> WriterAsync(string datacenterId, string serverId, string store, string? ns,
        CancellationToken ct)
    {
        if ((PbsValidator.Datastore(store) ?? PbsValidator.Namespace(ns)) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var server = await servers.GetAsync(serverId, ct)
                     ?? throw ApiException.NotFound(F(Messages.Error_Pbs_NotFound, serverId));
        var set = await writers.GetWritersAsync(false, ct);
        var all = PbsRestoreRules.Writers(set.For(server), store, PbsContentRules.Namespace(ns), null);
        var found = all.Where(w => w.DatacenterId == datacenter.Id).ToList();
        var writer = (found.Count > 0 ? found[0] : null)
                     ?? throw ApiException.InvalidState(F(Messages.PbsRestore_NoWriter, datacenter.Name, store));
        // Shared datastore: another datacenter writes to it (or may, when it was never read), a backup may come from it.
        return (datacenter, writer, all.Any(w => w.DatacenterId != datacenter.Id) || set.PbsSharing(datacenter.Id, writer.Storage) is not { Alone: true }, server);
    }

    /// <summary>
    ///     Key of the PBS storage (encryption-key of its configuration) against the backup: will Proxmox refuse, is the keyless path
    ///     possible (otherwise why), and the storage configuration (without password) used for the temporary storage. Configuration
    ///     unreadable: as before (nothing refused).
    /// </summary>
    private async Task<(bool Refused, string? KeylessRefusal, IReadOnlyDictionary<string, string?>? Source)> KeyStateAsync(DatacenterRecord datacenter,
        DatacenterRecord server, string storage, PbsSnapshotDto snapshot, string store, string? ns, CancellationToken ct)
    {
        var config = await keyless.StorageConfigAsync(datacenter, storage, ct);
        if (config is null || config.GetValueOrDefault("type") != "pbs" || !PbsRestoreRules.KeyRefuses(config.GetValueOrDefault("encryption-key"), snapshot.Encrypted))
            return (false, null, null);
        return (true, await keyless.RefusalAsync(server, store, ns, ct), config);
    }

    /// <summary>The backup read again on the PBS server (VM or container machine, to the second); 404 if it is no longer there.</summary>
    private async Task<PbsSnapshotDto> SnapshotAsync(string serverId, string store, string? ns, string backupType, string backupId, DateTimeOffset time,
        CancellationToken ct)
    {
        if (PbsRestoreRules.GuestTypeOf(backupType) is null)
            throw ApiException.Validation(Messages.Pbs_Validation_BackupType);
        var label = PbsOperationRules.Label(backupType, backupId);
        PbsSnapshotDto? At(IReadOnlyList<PbsSnapshotDto> all) => all.FirstOrDefault(s => s.Time.ToUnixTimeSeconds() == time.ToUnixTimeSeconds());
        return At(await pbs.GetSnapshotsAsync(serverId, store, ns, backupType, backupId, ct))
               // Only gone from a list where nothing is missing.
               ?? At(await pbs.GetAllSnapshotsAsync(serverId, store, ns, backupType, backupId, ct))
               ?? throw ApiException.NotFound(F(Messages.PbsRestore_NotFound, store, label));
    }

    /// <summary>Online nodes out of maintenance, the most free RAM first.</summary>
    private async Task<IReadOnlyList<string>> NodesAsync(DatacenterRecord datacenter, GuestType type, CancellationToken ct) =>
        [.. (await NodeLoadsAsync(datacenter, type, ct)).Select(n => n.Name)];

    /// <summary>
    ///     Online nodes out of maintenance with their RAM, the most free RAM first. A node without KVM does not receive VMs, but does receive a
    ///     container (like the creation, clone and NAS restore of a container).
    /// </summary>
    private async Task<IReadOnlyList<PbsRestoreNodeDto>> NodeLoadsAsync(DatacenterRecord datacenter, GuestType type, CancellationToken ct)
    {
        var unavailable = await maintenances.UnavailableTargetsAsync(datacenter, "", ct, needsKvm: type != GuestType.Lxc);
        return PbsRestoreRules.OrderNodes(
            (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online && !unavailable.ContainsKey(n.Name))
            .Select(n => new PbsRestoreNodeDto(n.Name, n.MemTotal, n.MemUsed)), null);
    }
}
