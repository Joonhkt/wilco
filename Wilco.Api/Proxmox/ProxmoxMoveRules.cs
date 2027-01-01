using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Proxmox;

/// <summary>What Proxmox says of a machine before it moves: its local disks, the storages, its replication jobs (null: unreadable), HA.</summary>
internal sealed record MoveFacts(GuestType Type, int VmId, string Node, bool Running, IReadOnlyList<PveLocalDisk> Disks, IReadOnlyList<StorageSummary> Storages,
    IReadOnlyList<PveReplicationJob>? Jobs, string? JobsError = null, bool Ha = false);

/// <summary>
///     The Proxmox part of the check before a move (<see cref="MoveCheck" />): replication jobs, ZFS, privileges. The rest of wilco only knows hosts,
///     storages, copies and the codes. Rules read in the sources of Proxmox 9.3: API2/Qemu.pm (migrate_vm), QemuMigrate.pm (scan_local_volumes),
///     Storage.pm (storage_migrate).
/// </summary>
internal static class ProxmoxMoveRules
{
    /// <param name="facts">What Proxmox says of the machine now.</param>
    /// <param name="target">Arrival node.</param>
    /// <param name="targetStorage"><c>targetstorage</c> sent (one storage, or "source:target,…"); null: each disk keeps the name of its storage.</param>
    /// <param name="deletes">Snapshots are deleted before the move: whatever cannot be told (unreadable, room) blocks; otherwise it is only said.</param>
    public static IEnumerable<MoveReason> Check(MoveFacts facts, string target, string? targetStorage, bool deletes)
    {
        ArgumentNullException.ThrowIfNull(facts);
        // Container: wilco never sends "target-storage". VM under HA: the HA manager launches the move itself, without it (PVE::HA::Resources::PVEVM, migrate).
        if ((facts.Ha || facts.Type == GuestType.Lxc)
            && MigrationStorageRules.Missing(target, MigrationStorageRules.LocalStorageIds(facts.Disks), facts.Storages) is { Count: > 0 } missing)
            yield return No(facts.Type == GuestType.Lxc ? MoveCodes.StorageMissing : MoveCodes.ManagedStorage, ("storage", string.Join(", ", missing)), ("host", target));
        if (facts.Jobs is null)
        {
            if (deletes || facts.Disks.Any(d => StorageOf(d) is { } storage && TypeOf(storage, facts.Storages) == Zfs))
                yield return No(MoveCodes.CopiesUnread, ("error", facts.JobsError ?? "")) with { Blocks = deletes };
        }
        else
        {
            foreach (var reason in Replication(facts, facts.Jobs, target))
                yield return reason;
        }

        var replicated = facts.Jobs?.Any(j => j.Target == target) == true;
        var copied = facts.Disks.Where(d => d.Cdrom != 1 && StorageOf(d) is not null && !(replicated && IsReplicated(d, facts.Storages)))
            .Select(d => (Disk: d, From: StorageOf(d)!, To: ArrivalOf(targetStorage, StorageOf(d)!))).ToList();

        // Mirrored: the attached disks of a running VM. The others go through "pvesm export": ZFS only exchanges with ZFS.
        foreach (var (from, to) in copied.Where(c => !Mirrored(c.Disk, facts)).Select(c => (c.From, c.To)).Distinct())
        {
            var (source, arrival) = (TypeOf(from, facts.Storages), TypeOf(to, facts.Storages));
            if (source.Length > 0 && arrival.Length > 0 && source != arrival && (source == Zfs || arrival == Zfs))
                yield return No(MoveCodes.OtherKind, ("from", from), ("storage", to));
        }

        foreach (var arrival in copied.GroupBy(c => c.To, StringComparer.Ordinal))
        {
            var needed = arrival.Sum(c => c.Disk.Size ?? 0);
            if (facts.Storages.FirstOrDefault(s => s.Node == target && s.Storage == arrival.Key) is { } storage && !DiskMovePlanner.Fits(storage, needed))
            {
                yield return No(MoveCodes.NoRoom, ("storage", arrival.Key), ("host", target),
                    ("free", DiskMovePlanner.Free(storage).ToString(CultureInfo.InvariantCulture)), ("needed", needed.ToString(CultureInfo.InvariantCulture))) with { Blocks = deletes };
            }
        }
    }

    /// <summary>
    ///     What Proxmox does not say of a container before it moves (its GET …/migrate only answers for the nodes): its volumes on non-shared storages (detached ones included, they leave too), and the
    ///     folders or devices of the node mounted in it, which hold it there unless marked "shared=1" (PVE::LXC::Migrate, check_mountpoints).
    /// </summary>
    public static (IReadOnlyList<PveLocalDisk> Disks, IReadOnlyList<string> Mounts) Container(IReadOnlyDictionary<string, string> config, string node,
        IReadOnlyList<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(config);
        var disks = new List<PveLocalDisk>();
        var mounts = new List<string>();
        foreach (var (key, value) in config.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            if (ProxmoxValidator.DiskKey(key) is not null || GuestConfigParser.ParseDisk(key, value) is not { } disk)
                continue;
            var options = value.Split(',');
            if (disk.Storage is null)
            {
                if (disk.Volume.StartsWith('/') && !options.Contains("shared=1"))
                    mounts.Add(string.Format(CultureInfo.CurrentCulture, Messages.N3_Local_HostMount, key, disk.Volume));
            }
            else if (storages.FirstOrDefault(s => s.Node == node && s.Storage == disk.Storage) is not { Shared: true })
            {
                disks.Add(new PveLocalDisk
                {
                    VolId = $"{disk.Storage}:{disk.Volume}", DriveName = key, Size = disk.SizeBytes,
                    Replicate = options.Contains("replicate=0") ? 0 : 1
                });
            }
        }

        return (disks, mounts);
    }

    /// <summary>
    ///     The same volumes with the snapshots that cover them, which Proxmox does not say of a container either: on a storage that cannot send
    ///     its snapshots it stops the container, refuses to copy it, then starts it again. <paramref name="snapshots" />: configuration kept by each snapshot.
    /// </summary>
    public static IReadOnlyList<PveLocalDisk> WithSnapshots(IReadOnlyList<PveLocalDisk> disks, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> snapshots)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var mark = JsonSerializer.SerializeToElement(1);
        return [.. disks.Select(d => d with
        {
            ReferencedInSnapshot = snapshots
                .Where(s => s.Value.Any(c => GuestConfigParser.ParseDisk(c.Key, c.Value) is { Storage: not null } disk && $"{disk.Storage}:{disk.Volume}" == d.VolId))
                .ToDictionary(s => s.Key, _ => mark, StringComparer.Ordinal)
        })];
    }

    /// <summary>A container as it can move: its local volumes, with the snapshots that keep them on the node, and the folders of the node mounted in it.</summary>
    public static async Task<(IReadOnlyList<PveLocalDisk> Disks, IReadOnlyList<string> Mounts)> ReadContainerAsync(ProxmoxClient reader, string path, string node,
        IReadOnlyList<StorageSummary> storages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var (disks, mounts) = Container(PveJson.TextMap(await reader.GetAsync<JsonElement>($"{path}/config", ct: ct)), node, storages);
        if (!disks.Any(d => MigrationStorageRules.KeepsSnapshotsHere(d, node, storages)))
            return (disks, mounts);
        var snapshots = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var name in (await reader.GetAsync<List<PveSnapshot>>($"{path}/snapshot", ct: ct)).Select(s => s.Name).Where(n => n != "current"))
            snapshots[name] = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{path}/config", new Dictionary<string, string?> { ["snapshot"] = name }, ct));
        return (WithSnapshots(disks, snapshots), mounts);
    }

    /// <summary>
    ///     What closes a node to the machine as long as nothing changes (its only copy is elsewhere, HA without its storage): said under the node, which is then
    ///     never advised nor taken by a plan. A copy being made is not in it: it ends by itself.
    /// </summary>
    public static IEnumerable<MoveReason> Closed(MoveFacts facts, string target) =>
        Check(facts, target, null, deletes: false).Where(r => r.Code is MoveCodes.CopyElsewhere or MoveCodes.CopyEnding or MoveCodes.ManagedStorage or MoveCodes.StorageMissing);

    /// <summary>
    ///     The snapshots of the local disks go with the replication to this node: Proxmox then takes the VM even running, none has to be deleted. A single
    ///     disk with a snapshot left out of the replication: no.
    /// </summary>
    public static bool KeepsSnapshots(MoveFacts facts, string target)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Jobs?.Any(j => j.Target == target && string.IsNullOrEmpty(j.RemoveJob)) == true
               && facts.Disks.Where(d => d.Cdrom != 1 && d.IsVmState != 1 && d.ReferencedInSnapshot is { Count: > 0 })
                   .All(d => StorageOf(d) is not null && IsReplicated(d, facts.Storages));
    }

    /// <summary>
    ///     Privileges Proxmox asks for: <c>VM.Migrate</c>; with a chosen arrival storage, <c>VM.Config.Disk</c> on the machine and
    ///     <c>Datastore.AllocateSpace</c> on the storage; <c>VM.Snapshot</c> to delete a snapshot.
    /// </summary>
    public static IReadOnlyList<RestoreRight> Rights(int vmId, string? targetStorage, IEnumerable<string> localStorages, bool deletes)
    {
        var guest = "/vms/" + vmId.ToString(CultureInfo.InvariantCulture);
        var rights = new List<RestoreRight> { new(guest, "VM.Migrate") };
        if (deletes)
            rights.Add(new RestoreRight(guest, "VM.Snapshot"));
        if (!string.IsNullOrWhiteSpace(targetStorage))
        {
            rights.Add(new RestoreRight(guest, "VM.Config.Disk"));
            rights.AddRange(localStorages.Select(s => ArrivalOf(targetStorage, s)).Distinct(StringComparer.Ordinal)
                .Select(s => new RestoreRight("/storage/" + s, RestoreAccessRules.AllocateSpace)));
        }

        return rights;
    }

    /// <summary>
    ///     Takeover of a machine whose node is dead, on the copies that pvesr left: a reason per node that holds one, whole or doubtful; none: there is no copy.
    ///     The takeover itself is that of the Proxmox documentation (pvesr, "Migrating a guest in case of Error").
    /// </summary>
    /// <param name="type">VM or container.</param>
    /// <param name="vmId">Its number.</param>
    /// <param name="node">Dead node.</param>
    /// <param name="volumes">Its local disks ("storage:volume").</param>
    /// <param name="targets">Targets of its replications, and its volumes there by storage (storage missing: unreadable, or the target is off).</param>
    public static IReadOnlyList<MoveReason> Copies(GuestType type, int vmId, string node, IReadOnlyCollection<string> volumes,
        IEnumerable<(string Node, IReadOnlyDictionary<string, IReadOnlyList<string>> Present)> targets)
    {
        var folder = type == GuestType.Lxc ? "lxc" : "qemu-server";
        var number = vmId.ToString(CultureInfo.InvariantCulture);
        var storages = volumes.Select(v => v.Split(':')[0]).Distinct(StringComparer.Ordinal).ToList();
        return
        [
            .. targets.OrderBy(t => t.Node, StringComparer.Ordinal)
                .Select(t => NodeRemovalRules.HasReplica(volumes, t.Present)
                    ? No(MoveCodes.CopyByHand, ("host", t.Node), ("source", node), ("age", $"zfs list -t snapshot -o name,creation | grep -- -{number}-"),
                        ("command", $"mv /etc/pve/nodes/{node}/{folder}/{number}.conf /etc/pve/nodes/{t.Node}/{folder}/"))
                    : storages.Exists(s => !t.Present.ContainsKey(s)) || t.Present.Values.Any(v => v.Count > 0) ? No(MoveCodes.CopyDoubtful, ("host", t.Node), ("source", node)) : null)
                .OfType<MoveReason>()
        ];
    }

    public static MoveReason No(string code, params (string Name, string Value)[] values) =>
        new(code, true, values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal));

    private const string Zfs = "zfspool";

    private static IEnumerable<MoveReason> Replication(MoveFacts facts, IReadOnlyList<PveReplicationJob> jobs, string target)
    {
        // A running job holds the migration lock: the move would wait, then fail ("can't lock file … got timeout").
        foreach (var job in jobs.Where(j => j.Pid is > 0))
            yield return No(MoveCodes.CopyRunning, ("host", job.Target ?? ""));
        foreach (var job in jobs.Where(j => j.Target == target && !string.IsNullOrEmpty(j.RemoveJob)))
            yield return No(MoveCodes.CopyEnding, ("host", target));
        // Only root@pam may force it, wilco never does.
        if (facts is { Type: GuestType.Qemu, Running: true } && jobs.Count > 0 && jobs.All(j => j.Target != target))
            yield return No(MoveCodes.CopyElsewhere, ("host", Targets(jobs)));
        else if (jobs.Count > 0 && jobs.All(j => j.Target != target))
            yield return But(MoveCodes.CopyLeft, ("host", Targets(jobs)));
        foreach (var job in jobs.Where(j => j.Target == target && string.IsNullOrEmpty(j.RemoveJob)))
        {
            (string, string)[] values = [("host", target), ("source", facts.Node), ("last", (job.LastSync ?? 0).ToString(CultureInfo.InvariantCulture))];
            yield return job.FailCount > 0 ? But(MoveCodes.CopyFailed, [.. values, ("error", FirstLine(job.Error))])
                : But(job.LastSync is > 0 ? MoveCodes.CopyThere : MoveCodes.CopyFirst, values);
        }
    }

    private static string Targets(IEnumerable<PveReplicationJob> jobs) =>
        string.Join(", ", jobs.Select(j => j.Target).OfType<string>().Distinct(StringComparer.Ordinal));

    private static string FirstLine(string? text)
    {
        var line = text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "?";
        return line.Length <= 160 ? line : line[..160] + "…";
    }

    private static MoveReason But(string code, params (string Name, string Value)[] values) => No(code, values) with { Blocks = false };

    /// <summary>Disk that a replication job of the VM copies: on ZFS, attached, without "replicate=0".</summary>
    private static bool IsReplicated(PveLocalDisk disk, IReadOnlyList<StorageSummary> storages) =>
        disk.IsUnused != 1 && disk.Replicate != 0 && TypeOf(StorageOf(disk)!, storages) == Zfs;

    private static bool Mirrored(PveLocalDisk disk, MoveFacts facts) =>
        facts is { Type: GuestType.Qemu, Running: true } && disk.IsUnused != 1 && disk.IsVmState != 1
        && disk.DriveName?.StartsWith("tpmstate", StringComparison.Ordinal) != true;

    private static string? StorageOf(PveLocalDisk disk) =>
        disk.VolId is { } volId && volId.IndexOf(':', StringComparison.Ordinal) is > 0 and var at ? volId[..at] : null;

    private static string ArrivalOf(string? targetStorage, string source)
    {
        if (string.IsNullOrWhiteSpace(targetStorage))
            return source;
        foreach (var part in targetStorage.Split(','))
        {
            var at = part.IndexOf(':', StringComparison.Ordinal);
            if (at < 0)
                return part;
            if (part[..at] == source)
                return part[(at + 1)..];
        }

        return source;
    }

    private static string TypeOf(string id, IReadOnlyList<StorageSummary> storages) =>
        storages.FirstOrDefault(s => s.Storage == id && !string.IsNullOrEmpty(s.Type))?.Type ?? "";
}
