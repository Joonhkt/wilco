using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Pure core of "Restore" from PBS › Content: volume of the backup seen from a Proxmox PBS storage, storage of the
///     datacenter that writes into the group (same datastore, same namespace), and check of the request.
/// </summary>
public static class PbsRestoreRules
{
    /// <summary>Line of a restore test: the date, then ":" and the message only if there is one (a running test has none).</summary>
    public static string TestLine(string when, string? message) => string.IsNullOrWhiteSpace(message) ? when : $"{when} : {message}";

    /// <summary>The refusal is "number already taken" for this number (conflict whose message names the number: "N° 104 déjà pris"), so another
    /// free number is to be offered.</summary>
    public static bool IsVmIdTaken(ErrorDetail? error, int vmId) =>
        error is { Code: ApiErrorCodes.Conflict } && vmId > 0
        && error.Message.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(word => word.Trim('.', ',', ':', '«', '»', '"') == vmId.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    ///     Restore to a new machine: creation on the datacenter, and the Backups function on the origin, otherwise the data of a
    ///     machine one does not see could be copied. <paramref name="sameMachine" />: the VM of the datacenter that carries the number and name of the
    ///     backup (<see cref="IsSameMachine" />), right on it; without it, the backup may come from another datacenter when the
    ///     datastore is shared (<paramref name="shared" />): Backups on everything (the whole PBS); otherwise Backups on this datacenter.
    /// </summary>
    public static bool CanRestoreToNew(AccessScope create, AccessScope backups, string datacenterId, GuestSummary? sameMachine, bool shared)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(backups);
        return create.CoversDatacenter(datacenterId)
               && (sameMachine is not null ? backups.CoversGuest(datacenterId, sameMachine.VmId, sameMachine.Pool)
                   : shared ? backups.IsEverything : backups.CoversDatacenter(datacenterId));
    }

    /// <summary>
    ///     "Restore to a new VM" from the Backups tab of the VM page: the group of a declared PBS that carries
    ///     this backup (same PVE storage, same group, read without error) and the snapshot it refers to; null: vzdump file, or PBS
    ///     not declared (the window of PBS › Content needs it).
    /// </summary>
    public static (GuestPbsGroupDto Group, PbsSnapshotDto Snapshot)? FromVmBackup(BackupDto backup, IEnumerable<GuestPbsGroupDto>? groups)
    {
        ArgumentNullException.ThrowIfNull(backup);
        if (GuestRemainsRules.PbsSnapshot(backup.VolId) is not { } snapshot)
            return null;
        var group = (groups ?? []).FirstOrDefault(g => g is { ServerId: not null, Error: null } && g.Storage == backup.Storage
                                                       && g.Group == $"{snapshot.BackupType}/{snapshot.BackupId}");
        return group is null
            ? null
            : (group, new PbsSnapshotDto
            {
                BackupType = snapshot.BackupType, BackupId = snapshot.BackupId, Time = snapshot.Time, Size = backup.Size, Namespace = group.Namespace,
                Comment = backup.Notes, Protected = backup.Protected
            });
    }

    /// <summary>
    ///     "Restore to a new VM" of a NAS archive (vzdump of a file storage) from the Backups tab of the VM page:
    ///     the machine it describes (type, number, time, size), like a PBS snapshot; null for a PBS backup.
    /// </summary>
    public static PbsSnapshotDto? FromFileBackup(BackupDto backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return FileArchive(backup.Storage, backup.VolId) is not { } file
            ? null
            : new PbsSnapshotDto
            {
                BackupType = file.Type == GuestType.Lxc ? "ct" : "vm", BackupId = file.BackupId, Time = backup.Created, Size = backup.Size, Namespace = "",
                Comment = backup.Notes, Protected = backup.Protected
            };
    }

    /// <summary>Proxmox volume of a PBS backup: "stockage:backup/vm/104/2026-10-17T20:00:00Z" (UTC time, without fraction).</summary>
    public static string VolId(string storage, string backupType, string backupId, DateTimeOffset time) =>
        $"{storage}:backup/{backupType}/{backupId}/{time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";

    /// <summary>
    ///     Are the options read those of the displayed backup? (window reopened on another backup during the read: never
    ///     restore the volume of the previous one under the title of the next one.) <paramref name="fileVolId" />: volume of an archive of a file
    ///     storage, empty for a PBS snapshot.
    /// </summary>
    public static bool Matches(PbsRestoreOptionsDto options, PbsSnapshotDto snapshot, string fileVolId)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        var expected = string.IsNullOrEmpty(fileVolId) ? VolId(options.Storage, snapshot.BackupType, snapshot.BackupId, snapshot.Time) : fileVolId;
        return string.Equals(options.VolId, expected, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Type and number of the machine of a vzdump archive of a file storage ("nas:backup/vzdump-qemu-104-2026_10_17-02_00_00.vma.zst");
    ///     null if the volume is not an archive of this storage.
    /// </summary>
    public static (GuestType Type, string BackupId)? FileArchive(string storage, string volId)
    {
        var prefix = $"{storage}:backup/vzdump-";
        if (volId is null || !volId.StartsWith(prefix, StringComparison.Ordinal) || volId.IndexOf('/', prefix.Length) >= 0)
            return null;
        var rest = volId[prefix.Length..];
        var type = rest.StartsWith("qemu-", StringComparison.Ordinal) ? GuestType.Qemu : rest.StartsWith("lxc-", StringComparison.Ordinal) ? GuestType.Lxc : (GuestType?)null;
        if (type is null)
            return null;
        var digits = rest[(rest.IndexOf('-', StringComparison.Ordinal) + 1)..];
        var end = digits.IndexOf('-', StringComparison.Ordinal);
        return end > 0 && digits[..end].All(char.IsAsciiDigit) ? (type.Value, digits[..end]) : null;
    }

    /// <summary>Machine the backup restores: VM for "vm", container for "ct"; null for a host backup ("host").</summary>
    public static GuestType? GuestTypeOf(string? backupType) => backupType switch
    {
        "vm" => GuestType.Qemu,
        "ct" => GuestType.Lxc,
        _ => null
    };

    /// <summary>
    ///     PBS storages of the datacenters that write into this datastore and this namespace, active, one per datacenter (that of the machine
    ///     first, if it is known).
    /// </summary>
    public static IReadOnlyList<PbsWriterDto> Writers(IEnumerable<PbsWriterDto> writers, string datastore, string? ns, string? preferredDatacenterId)
    {
        ArgumentNullException.ThrowIfNull(writers);
        return
        [
            .. writers.Where(w => !w.Disabled && w.Datastore == datastore && (w.Namespace ?? "") == (ns ?? ""))
                .GroupBy(w => w.DatacenterId, StringComparer.Ordinal).Select(g => g.First())
                .OrderBy(w => w.DatacenterId == preferredDatacenterId ? 0 : 1).ThenBy(w => w.DatacenterName, StringComparer.CurrentCulture)
        ];
    }

    /// <summary>
    ///     Name of the machine in the configuration of a backup (vzdump/extractconfig text): "name:" of a VM, "hostname:" of a
    ///     container, before the first "[snapshot]" section; empty if it is not there.
    /// </summary>
    public static string BackupName(string? config)
    {
        foreach (var line in BackupConfigLines.Head(config))
        {
            foreach (var key in (ReadOnlySpan<string>)["name:", "hostname:"])
            {
                if (line.StartsWith(key, StringComparison.Ordinal))
                    return line[key.Length..].Trim();
            }
        }

        return "";
    }

    /// <summary>
    ///     vCPU ("cores" × "sockets", 1 by default) and RAM in MB ("memory") read from the configuration of a backup, before the first
    ///     "[snapshot]" section; null for an absent or unreadable value (the window then does not show the line).
    /// </summary>
    public static (int? Cores, long? MemoryMb) BackupSize(string? config)
    {
        int? cores = null;
        var sockets = 1;
        long? memory = null;
        foreach (var line in BackupConfigLines.Head(config))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || !int.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                continue;
            switch (line[..colon])
            {
                case "cores": cores = value; break;
                case "sockets": sockets = value; break;
                case "memory": memory = value; break;
            }
        }

        return (cores is { } c ? c * sockets : null, memory);
    }

    /// <summary>Summary of the closed "Location" section of the window: "node · storage" (empty storage: that of the backup, said by <paramref
    /// name="originLabel" />).</summary>
    public static string LocationSummary(string node, string storage, string originLabel) =>
        $"{(node.Length > 0 ? node : "—")} · {(storage.Length > 0 ? storage : originLabel)}";

    /// <summary>The "Location" section opens by default: no node, or the original storages absent from the chosen node (the button would be greyed
    /// out).</summary>
    public static bool LocationNeedsAttention(int nodeCount, string targetStorage, int missingOrigins) =>
        nodeCount == 0 || (targetStorage.Length == 0 && missingOrigins > 0);

    /// <summary>
    ///     "In its place" only on the same machine: the VM that carries the number of the backup has the backed up name (a VM that has reused the
    ///     number is never overwritten); unreadable name: refused.
    /// </summary>
    public static bool IsSameMachine(GuestSummary? existing, string backupName) =>
        existing is not null && backupName.Length > 0 && string.Equals(existing.Name, backupName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     "Start after the restore" of a copy (new machine): refused as long as the original (<see cref="IsSameMachine" />)
    ///     exists, the copy keeping its fixed IP (net0 of an LXC, cloud-init ipconfig0): two machines on the same address. Null: permitted.
    /// </summary>
    public static string? StartAfterRefusal(GuestSummary? original, bool linkDown = false) =>
        original is null || linkDown ? null : string.Format(CultureInfo.CurrentCulture, Messages.PbsRestore_StartWithOriginal, original.Name);

    /// <summary>
    ///     Network cards of a restored copy, unplugged ("Network card unplugged", ticked by default): each
    ///     <c>netN</c> of the backed up configuration (main section, before the snapshots), with <c>link_down=1</c>. The original
    ///     MAC address is kept (<paramref name="keepMac" />, normal case: otherwise Proxmox draws a new one for the card). The copy thus
    ///     starts next to the original without taking its IP.
    /// </summary>
    public static IReadOnlyDictionary<string, string> LinkDownNets(string? config, bool qemu, bool keepMac = false)
    {
        var nets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in BackupConfigLines.Head(config))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 3 || !line.StartsWith("net", StringComparison.Ordinal) || !int.TryParse(line.AsSpan(3, colon - 3), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;
            var parts = line[(colon + 1)..].Trim().Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.StartsWith("link_down=", StringComparison.Ordinal) && !(!qemu && !keepMac && p.StartsWith("hwaddr=", StringComparison.Ordinal)))
                .ToList();
            if (parts.Count == 0)
                continue;
            if (qemu && !keepMac && parts[0].IndexOf('=', StringComparison.Ordinal) is > 0 and var equals)
                parts[0] = parts[0][..equals];
            parts.Add("link_down=1");
            nets[line[..colon]] = string.Join(',', parts);
        }

        return nets;
    }

    /// <summary>
    ///     Name offered for the restored machine (it takes its name back): that of the backup, otherwise the one wilco knows
    ///     for this number (deleted VM, machine that carries it), otherwise "vm-104" ("ct-104" for a container). Never a suffix: the
    ///     "restauration" tag and the note say it is the copy.
    /// </summary>
    public static string ProposedName(string? backupName, string? knownName, string backupId, GuestType type)
    {
        foreach (var candidate in (string?[])[backupName, knownName])
        {
            if (!string.IsNullOrWhiteSpace(candidate) && ProxmoxValidator.GuestName(candidate.Trim()) is null)
                return candidate.Trim();
        }

        return (type == GuestType.Lxc ? "ct-" : "vm-") + backupId;
    }

    /// <summary>
    ///     Proxmox will refuse the restore ("manifest has no signature, but an encryption key is set"): the PBS storage has a key
    ///     (<c>encryption-key</c> of its configuration: the fingerprint, or "1") and the backup is not encrypted. Unreadable key or state: no.
    /// </summary>
    public static bool KeyRefuses(string? storageKey, string? snapshotEncrypted) =>
        PbsEncryptionRules.IsEncrypted(storageKey) && !PbsEncryptionRules.IsEncrypted(snapshotEncrypted);

    /// <summary>Start of the name of a temporary PBS storage without key set by wilco for the time of a restore.</summary>
    public const string TempStoragePrefix = "wilco-tmp-";

    /// <summary>Temporary storage without key for the restore to machine <paramref name="vmId" />: "wilco-tmp-6470302".</summary>
    public static string TempStorageId(int vmId) => TempStoragePrefix + vmId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Number of the machine of a temporary storage ("wilco-tmp-104": 104); null for any other storage.</summary>
    public static int? TempStorageVmId(string? storage) =>
        storage is not null && storage.StartsWith(TempStoragePrefix, StringComparison.Ordinal)
        && int.TryParse(storage.AsSpan(TempStoragePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) && vmId > 0
            ? vmId
            : null;

    /// <summary>The same volume seen from another storage: "pbs:backup/vm/104/…" becomes "wilco-tmp-104:backup/vm/104/…".</summary>
    public static string OnStorage(string volId, string storage)
    {
        ArgumentNullException.ThrowIfNull(volId);
        var colon = volId.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? storage + volId[colon..] : volId;
    }

    /// <summary>Keys of the source storage configuration taken over by the temporary storage (never the key, the master key or the retention).</summary>
    private static readonly string[] _TempStorageKeys = ["server", "port", "datastore", "namespace", "fingerprint"];

    /// <summary>
    ///     Fields of POST /storage for the temporary storage: same server, port, datastore, namespace and fingerprint as the source storage, WITHOUT
    ///     <c>encryption-key</c> or <c>master-pubkey</c>, content "backup", reserved to the node of the restore; identifier and secret: the
    ///     PBS token wilco holds for this server. The secret is only written in this form (never a text, a log, the audit).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> TempStorageForm(IReadOnlyDictionary<string, string?> source, string storage, string node,
        string tokenId, string secret)
    {
        ArgumentNullException.ThrowIfNull(source);
        var form = new List<KeyValuePair<string, string?>> { new("storage", storage), new("type", "pbs") };
        form.AddRange(_TempStorageKeys.Where(k => source.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)).Select(k => new KeyValuePair<string, string?>(k, source[k]!.Trim())));
        form.Add(new("username", tokenId));
        form.Add(new("password", secret));
        form.Add(new("content", "backup"));
        form.Add(new("nodes", node));
        return form;
    }

    /// <summary>
    ///     Machine left half done after the failure of ITS restore ("VM … state is NOT cleaned up"): number free before the launch, task
    ///     failed, and configuration still locked "create". A machine that existed before, or a restore in its place, never.
    /// </summary>
    public static bool IsHalfRestored(bool wasFree, bool restoreFailed, string? configLock) => wasFree && restoreFailed && configLock == "create";

    /// <summary>
    ///     Is the machine under the number the one started by this restore? No without a Proxmox task (<paramref name="restoreUpid" />: refused
    ///     before anything was created), nor when another task created, restored or deleted this number after it, whatever its outcome: Proxmox
    ///     then gave the number to another machine. Null: task list unreadable (<paramref name="tasks" /> null), nothing is proven.
    /// </summary>
    public static bool? IsOwnRestore(string? restoreUpid, IEnumerable<(string? Type, string? Id, string? Upid)>? tasks, int vmId)
    {
        if (StartOf(restoreUpid) is not { } started)
            return false;
        if (tasks is null)
            return null;
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return !tasks.Any(t => t.Id == id && t.Upid != restoreUpid && GuestIdentityRules.IsReplacingTask(t.Type) && !(StartOf(t.Upid) < started));
    }

    /// <summary>Start of a Proxmox task, read in its UPID ("UPID:node:pid:pstart:starttime:type:id:user:", hexadecimal seconds); null if malformed.</summary>
    private static long? StartOf(string? upid) =>
        upid?.Split(':') is { Length: > 6 } parts && long.TryParse(parts[4], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var start) ? start : null;

    /// <summary>Proxmox tag of the restored copy: it replaces those of the original ("client acme wilco").</summary>
    public const string CopyTag = "restauration";

    /// <summary>
    ///     Settings imposed on a copy restored to a new VM: no auto start (it does not start next to
    ///     the original when the node reboots), tag <see cref="CopyTag" /> only, note that says it is a copy. The new MACs come from "unique",
    ///     and no pool is given: the copy enters no client.
    /// </summary>
    public static IReadOnlyDictionary<string, string> CopyOverrides(string note) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["onboot"] = "0",
        ["tags"] = CopyTag,
        ["description"] = note
    };

    /// <summary>
    ///     Source of a restore, as the task names it: "compta"; the label of the group ("VM 104") if the backed up
    ///     name is unreadable.
    /// </summary>
    public static string Source(string? backupName, string label, DateTimeOffset localTime) =>
        $"{(string.IsNullOrWhiteSpace(backupName) ? label : backupName.Trim())} ({localTime.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)})";

    /// <summary>
    ///     Number offered to restore to a new machine: that of the backup (the deleted VM gets its number back) if it is
    ///     free in the cluster and valid, otherwise the next free one; the window lets it be changed.
    /// </summary>
    public static int SuggestedVmId(string? backupId, IEnumerable<int> taken, int next, IReadOnlySet<int>? pbsGroups = null)
    {
        ArgumentNullException.ThrowIfNull(taken);
        return int.TryParse(backupId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var original)
               && original is >= NewVmRules.MinVmId and <= NewVmRules.MaxVmId && !taken.Contains(original)
            ? original
            : FirstFreeVmId(next, taken, pbsGroups);
    }

    /// <summary>
    ///     First free number from the one Proxmox offers (<paramref name="next" />): neither a machine of the cluster nor a "vm/N"
    ///     or "ct/N" group that the PBS still keeps (backups of a deleted machine that would mix with those of the new one).
    /// </summary>
    public static int FirstFreeVmId(int next, IEnumerable<int> taken, IReadOnlySet<int>? pbsGroups)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (pbsGroups is not { Count: > 0 })
            return next;
        var used = taken.ToHashSet();
        var id = next;
        while ((used.Contains(id) || pbsGroups.Contains(id)) && id < NewVmRules.MaxVmId)
            id++;
        return id;
    }

    /// <summary>Warning (non blocking) when the number entered still has a backup group on the PBS; null otherwise.</summary>
    public static string? VmIdWarning(int vmId, GuestType type, IReadOnlySet<int>? pbsGroups) =>
        pbsGroups is not null && pbsGroups.Contains(vmId)
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.PbsRestore_GroupExists, $"{(type == GuestType.Lxc ? "ct" : "vm")}/{vmId}")
            : null;

    /// <summary>
    ///     Original storages of the disks of the backup absent from the chosen node (among the active storages that accept disks):
    ///     restored "on the original storages", Proxmox would fail ("storage … is not available on node …"). Empty: everything is there, or
    ///     origin unknown (unreadable configuration).
    /// </summary>
    public static IReadOnlyList<string> MissingOrigins(IEnumerable<string> origins, IEnumerable<StorageSummary> storages, string node)
    {
        var onNode = storages.Where(s => s.Node == node).Select(s => s.Storage).ToHashSet(StringComparer.Ordinal);
        return [.. origins.Where(o => !onNode.Contains(o)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Order of the offered nodes: the original host of the machine first (if it is among them), then the most free RAM, ties
    ///     broken by name.
    /// </summary>
    public static IReadOnlyList<PbsRestoreNodeDto> OrderNodes(IEnumerable<PbsRestoreNodeDto> nodes, string? origin)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return
        [
            .. nodes.OrderBy(n => origin is not null && n.Name == origin ? 0 : 1).ThenByDescending(n => n.MemFree)
                .ThenBy(n => n.Name, StringComparer.Ordinal)
        ];
    }

    /// <summary>Recommended node: the one with the most free RAM; null without a node.</summary>
    public static string? RecommendedNode(IEnumerable<PbsRestoreNodeDto> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return nodes.OrderByDescending(n => n.MemFree).ThenBy(n => n.Name, StringComparer.Ordinal).FirstOrDefault()?.Name;
    }

    /// <summary>Input error (short message) or null: storage, group (vm or ct), node, name and target storage (optional), VM number.</summary>
    public static string? Validate(PbsRestoreRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ProxmoxValidator.StorageId(request.Storage) is { } storage)
            return storage;
        if (GuestTypeOf(request.BackupType) is null)
            return Messages.Pbs_Validation_BackupType;
        if (PbsValidator.BackupId(request.BackupId) is { } id)
            return id;
        if (ProxmoxValidator.NodeName(request.Node) is { } node)
            return node;
        if (request.Name.Length > 0 && ProxmoxValidator.GuestName(request.Name) is { } name)
            return name;
        if (request.TargetStorage.Length > 0 && ProxmoxValidator.StorageId(request.TargetStorage) is { } target)
            return target;
        return request.NewVmId is < NewVmRules.MinVmId or > NewVmRules.MaxVmId ? Messages.Clone_VmIdRange : null;
    }
}
