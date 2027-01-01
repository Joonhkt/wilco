using System.Globalization;

namespace Wilco.FakePve;

/// <summary>Last run of a replication job, as pvesr keeps it on the source node; <c>Running</c>: a run is in progress (it holds the migration lock).</summary>
public sealed record FakeReplicationRun(DateTimeOffset? LastSync, DateTimeOffset? LastTry, int FailCount = 0, string? Error = null, bool Running = false);

/// <summary>Replication job of a VM (pvesr): its source follows the VM, its target is swapped when the VM moves to it.</summary>
internal sealed class FakeReplicationJob
{
    public required string Id { get; init; }
    public required int VmId { get; init; }
    public required string Source { get; set; }
    public required string Target { get; set; }
    public required string Schedule { get; init; }
}

/// <summary>Disk copy that no configuration of its node uses: replicated copy (<c>Synced</c>), or leftover of an interrupted migration (null).</summary>
internal sealed record FakeCopy(int VmId, string Node, string Storage, string Volume, long Size, DateTimeOffset? Synced);

/// <summary>
///     Migration of a VM or container with disks local to its node, with the rules read in the Proxmox sources (qemu-server 9.2.26:
///     API2/Qemu.pm migrate_vm, QemuMigrate.pm; pve-container 6.1.30: LXC/Migrate.pm; pve-storage 9.1.26: storage_migrate; pve-guest-common
///     6.0.16: replication): what the request refuses at once, what only the task finds, and where disks, snapshots and replication end up.
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, FakeReplicationRun> _ReplicationRuns = new(StringComparer.Ordinal);
    private readonly List<FakeCopy> _Copies = [];

    /// <summary>Tests: VMs whose next disk copy is cut half way (the volume being received stays on the target, the VM stays on its node).</summary>
    internal HashSet<int> MigrationCuts { get; } = [];

    /// <summary>Tests: privileges taken from the token while it runs, on top of FAKEPVE_DENY.</summary>
    internal HashSet<string> DeniedNow { get; } = new(StringComparer.Ordinal);

    private IEnumerable<string> Denied => Options.DeniedPrivileges.Concat(DeniedNow);

    /// <summary>Tests: called once a snapshot is deleted (VMID, name), to change the cluster between two deletions.</summary>
    internal Action<int, string>? SnapshotDeleted { get; set; }

    /// <summary>Tests: a ZFS storage, on the given nodes (null: all).</summary>
    public void AddZfsStorage(string id, IReadOnlyList<string>? nodes = null, long totalGib = 1000, long usedGib = 100) =>
        AddLocalStorage("zfspool", id, nodes, totalGib, usedGib);

    /// <summary>Tests: a local storage of this type (zfspool, lvmthin…).</summary>
    public void AddLocalStorage(string type, string id, IReadOnlyList<string>? nodes = null, long totalGib = 1000, long usedGib = 100)
    {
        lock (_Lock)
            _Storages.Add(new FakeStorage { Id = id, Type = type, Content = "images,rootdir", Total = totalGib << 30, Used = usedGib << 30, Nodes = nodes });
    }

    /// <summary>Tests: the VM under HA, asked to be started.</summary>
    public void PutUnderHa(string sid)
    {
        lock (_Lock)
        {
            _Ha.RemoveAll(h => h.Sid == sid);
            _Ha.Add(new FakeHaResource { Sid = sid });
        }
    }

    /// <summary>Tests: the VM out of HA.</summary>
    public void TakeOutOfHa(string sid)
    {
        lock (_Lock)
            _Ha.RemoveAll(h => h.Sid == sid);
    }

    /// <summary>Tests: all the disks of the VM on one storage, on its node; without snapshot, replication nor copy.</summary>
    public void PutDisksOn(int vmId, string storage)
    {
        lock (_Lock)
        {
            var g = _Guests.First(x => x.VmId == vmId);
            foreach (var disk in g.Disks().ToList())
                g.Config[disk.Key] = storage + g.Config[disk.Key][disk.Storage.Length..];
            g.Snapshots.Clear();
            g.Config.Remove("parent");
        }
    }

    /// <summary>Tests: replication of the VM to <paramref name="target" />, in this state; a job that has synced leaves its copies on the target.</summary>
    public string SetReplication(int vmId, string target, FakeReplicationRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_Lock)
        {
            var g = _Guests.First(x => x.VmId == vmId);
            if (_ReplicationsAdded.FirstOrDefault(j => j.VmId == vmId && j.Target == target) is not { } job)
            {
                var number = _ReplicationsAdded.Count(j => j.VmId == vmId);
                job = new FakeReplicationJob
                {
                    Id = string.Create(CultureInfo.InvariantCulture, $"{vmId}-{number}"), VmId = vmId, Source = g.Node, Target = target, Schedule = "*/15"
                };
                _ReplicationsAdded.Add(job);
            }

            _ReplicationRuns[job.Id] = run;
            _Copies.RemoveAll(c => c.VmId == vmId && c.Node == target);
            if (run.LastSync is { } sync)
                _Copies.AddRange(ReplicatedDisks(g).Select(d => new FakeCopy(vmId, target, d.Storage, d.Volume, g.SizeOf(d.Key), sync)));
            return job.Id;
        }
    }

    /// <summary>Tests: where the volumes of the VM are, "node/storage:volume", copies included (replicated or left by a cut).</summary>
    public IReadOnlyList<string> VolumesOf(int vmId)
    {
        lock (_Lock)
        {
            Tick();
            var live = _Guests.Where(g => g.VmId == vmId)
                .SelectMany(g => g.Disks().Where(d => !SharedStorage(d.Storage)).Select(d => $"{g.Node}/{d.Storage}:{d.Volume}"));
            return [.. live.Concat(_Copies.Where(c => c.VmId == vmId).Select(c => $"{c.Node}/{c.Storage}:{c.Volume}")).Order(StringComparer.Ordinal)];
        }
    }

    private bool SharedStorage(string id) => _Storages.First(s => s.Id == id).Shared;

    private string StorageType(string id) => _Storages.First(s => s.Id == id).Type;

    /// <summary>Disks that pvesr copies: local ZFS disks attached to the VM, unless "replicate=0".</summary>
    private IEnumerable<(string Key, string Storage, string Volume)> ReplicatedDisks(FakeGuest g) =>
        g.Disks().Where(d => StorageType(d.Storage) == "zfspool" && !g.Config[d.Key].Contains("replicate=0", StringComparison.Ordinal));

    /// <summary>Replication jobs of a VM: the seeded one (second demo cluster) and those created.</summary>
    private List<FakeReplicationJob> JobsOf(int vmId) =>
    [
        .. Replications().Where(r => r.Guest.VmId == vmId).Select(r => new FakeReplicationJob
        {
            Id = string.Create(CultureInfo.InvariantCulture, $"{vmId}-0"), VmId = vmId, Source = r.Guest.Node, Target = r.Target, Schedule = "*/15"
        }),
        .. _ReplicationsAdded.Where(j => j.VmId == vmId && !_ReplicationsDeleted.Contains(j.Id))
    ];

    /// <summary>
    ///     What POST .../migrate refuses at once, in the order of API2/Qemu.pm and API2/LXC.pm: right to migrate, replicated VM running and leaving for a
    ///     node that is not a target (only root@pam may force), rights and content of the arrival storages, storages missing on the target.
    /// </summary>
    private void EnsureMigrationRequest(FakeGuest g, string target, string? targetStorage, IReadOnlyDictionary<string, string> map)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"/vms/{g.VmId}");
        EnsureAllowed(path, "VM.Migrate");
        if (g is { Status: "running", Type: "qemu" } && JobsOf(g.VmId) is { Count: > 0 } jobs && jobs.All(j => j.Target != target))
            throw new FakePveException(500, $"Cannot live-migrate replicated VM to node '{target}' - not a replication target. Use 'force' to override.");
        if (string.IsNullOrEmpty(targetStorage))
            return;
        EnsureAllowed(path, "VM.Config.Disk");
        foreach (var id in map.Values.Distinct(StringComparer.Ordinal))
        {
            var storage = _Storages.FirstOrDefault(s => s.Id == id && s.IsOn(target))
                          ?? throw new FakePveException(500, $"storage '{id}' is not available on node '{target}'");
            EnsureAllowed($"/storage/{id}", "Datastore.AllocateSpace");
            if (!storage.Accepts(g.Type == "lxc" ? "rootdir" : "images"))
                throw new FakePveException(500, $"storage '{id}' does not support content-type 'images'");
        }
    }

    /// <summary>GET .../lxc/{vmid}/migrate (pve-container 6.1): running, allowed nodes; the storages of the container are not checked.</summary>
    internal Dictionary<string, object?> ContainerMigratePrecondition(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g.Lock is not null)
                throw new FakePveException(500, $"CT is locked ({g.Lock})");
            return new Dictionary<string, object?>
            {
                ["running"] = g.Status == "running" ? 1 : 0, ["allowed-nodes"] = _Nodes.Where(n => n.Name != g.Node).Select(n => n.Name).ToList(),
                ["not-allowed-nodes"] = new Dictionary<string, object?>()
            };
        }
    }

    /// <summary>
    ///     End of a migration task: the scan of the disks, the replication, the copies one after the other, then the move of the configuration. A refusal
    ///     leaves the VM whole on its node: the copies already made are removed (VM), named and left (container), and the reason is in the log.
    /// </summary>
    private void FinishMigration(FakeGuest g, string upid, string target, IReadOnlyDictionary<string, string> map)
    {
        var log = _Tasks.First(t => t.Upid == upid).Log;
        var running = g is { Status: "running", Type: "qemu" };
        var source = g.Node;
        var jobs = JobsOf(g.VmId);
        var job = jobs.FirstOrDefault(j => j.Target == target);
        if (jobs.Any(j => _ReplicationRuns.GetValueOrDefault(j.Id) is { Running: true }))
            throw new FakePveException(500, string.Create(CultureInfo.InvariantCulture, $"can't lock file '/var/lock/pve-manager/pve-migrate-{g.VmId}' - got timeout"));

        var replicated = job is null ? [] : ReplicatedDisks(g).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        var disks = g.Disks().Where(d => !SharedStorage(d.Storage)).ToList();
        string To(string storage) => map.GetValueOrDefault(storage) ?? map.GetValueOrDefault("*") ?? storage;

        // Scan (scan_local_volumes): snapshots follow a stopped VM on ZFS or in a qcow2 file, a running one only if they are replicated.
        if (g.Snapshots.Count > 0)
        {
            var refused = disks.Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal)).Select(d => (Volume: $"{d.Storage}:{d.Volume}", Reason:
                    running && !replicated.Contains(d.Key) ? "online storage migration not possible if non-replicated snapshot exists"
                    : StorageType(d.Storage) != "zfspool" && !d.Volume.EndsWith(".qcow2", StringComparison.Ordinal) ? "non-migratable snapshot exists" : null))
                .Where(r => r.Reason is not null).ToList();
            if (refused.Count > 0)
            {
                log.AddRange(refused.Select(r => $"can't migrate local {(g.Type == "lxc" ? "volume" : "disk")} '{r.Volume}': {r.Reason}"));
                Abort(g.Type == "lxc" ? "can't migrate CT - check log" : "Problem found while scanning volumes - can't migrate VM - check log");
            }
        }

        // A replicated disk is not copied again: one last run of the job, always to the storage of the same name.
        foreach (var disk in disks.Where(d => replicated.Contains(d.Key)))
        {
            if (!_Storages.First(s => s.Id == disk.Storage).IsOn(target))
                Abort($"storage '{disk.Storage}' is not available on node '{target}'");
        }

        var room = _Storages.Where(s => s.IsOn(target)).GroupBy(s => s.Id, StringComparer.Ordinal).ToDictionary(s => s.Key, s => s.First().Total - s.First().Used, StringComparer.Ordinal);
        var copied = new List<FakeCopy>();
        foreach (var disk in disks.Where(d => !replicated.Contains(d.Key)))
        {
            var (volume, to, size) = ($"{disk.Storage}:{disk.Volume}", To(disk.Storage), g.SizeOf(disk.Key));
            // Only the attached disks of a running VM are mirrored; TPM state, cloud-init and detached disks go through "pvesm export", like a stopped VM.
            var mirrored = running && !disk.Key.StartsWith("unused", StringComparison.Ordinal) && !disk.Key.StartsWith("tpmstate", StringComparison.Ordinal);
            var (from, into) = (StorageType(disk.Storage), StorageType(to));
            // ZFS only sends to and receives from ZFS (volume_export_formats: "zfs"), the others exchange "raw+size".
            if (!mirrored && from != into && (from == "zfspool" || into == "zfspool"))
                Undo($"storage migration for '{volume}' to storage '{to}' failed - cannot migrate from storage type '{from}' to '{into}'");
            if (size > room.GetValueOrDefault(to))
            {
                log.Add("cannot receive new filesystem stream: out of space");
                Undo($"storage migration for '{volume}' to storage '{to}' failed - command 'pvesm import {to}:{disk.Volume}' failed: exit code 1");
            }

            if (MigrationCuts.Remove(g.VmId))
            {
                _Copies.Add(new FakeCopy(g.VmId, target, to, disk.Volume, size, null));
                Undo($"storage migration for '{volume}' to storage '{to}' failed - command 'pvesm import {to}:{disk.Volume}' failed: exit code 255");
            }

            room[to] -= size;
            copied.Add(new FakeCopy(g.VmId, target, to, disk.Volume, size, null));
        }

        // Moved: the configuration changes node, each disk takes its arrival storage, its source is removed (a replicated one becomes the copy).
        var now = DateTimeOffset.UtcNow;
        foreach (var disk in disks.Where(d => !replicated.Contains(d.Key)))
            g.Config[disk.Key] = To(disk.Storage) + g.Config[disk.Key][disk.Storage.Length..];
        g.Node = target;
        Relaunched(g);
        _Copies.RemoveAll(c => c.VmId == g.VmId && c.Node == target);
        if (job is not null)
        {
            _Copies.AddRange(disks.Where(d => replicated.Contains(d.Key)).Select(d => new FakeCopy(g.VmId, source, d.Storage, d.Volume, g.SizeOf(d.Key), now)));
            _ReplicationRuns[job.Id] = new FakeReplicationRun(now, now);
        }

        // VM: every job of the VM changes source, the one to the target node is swapped. Container: only if it was replicated there.
        if (g.Type == "lxc" && job is null)
            return;
        RepairReplicationJobs(target, g.VmId, source);
        // ZFS copied in full without its replication snapshots (no snapshot of its own to start again from): the next run finds no common base.
        if (job is null && g.Snapshots.Count == 0)
            BreakReplication(g);
        return;

        void Undo(string reason)
        {
            // Container: "fixme: try to remove ?" in LXC/Migrate.pm, the copies stay on the target.
            if (g.Type == "lxc")
            {
                _Copies.AddRange(copied);
                log.AddRange(copied.Select(c => $"found stale volume copy '{c.Storage}:{c.Volume}' on node '{target}'"));
            }

            Abort(reason);
        }

        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        void Abort(string reason)
        {
            log.Add($"ERROR: migration aborted (duration 00:00:02): {reason}");
            throw new FakePveException(500, "migration aborted");
        }
    }

    /// <summary>switch_replication_job_target: jobs of the VMs now on <paramref name="node" />, source changed, target swapped if it was this node.</summary>
    private void RepairReplicationJobs(string node, int? vmId = null, string? from = null)
    {
        foreach (var job in _ReplicationsAdded.Where(j => (vmId ?? j.VmId) == j.VmId && j.Source != node && _Guests.Any(g => g.VmId == j.VmId && g.Node == node)))
        {
            if (job.Target == node)
                job.Target = from ?? job.Source;
            job.Source = node;
        }
    }

    private void BreakReplication(FakeGuest g)
    {
        foreach (var job in _ReplicationsAdded.Where(j => j.VmId == g.VmId && _Copies.Any(c => c.VmId == g.VmId && c.Node == j.Target)))
        {
            var volumes = string.Join(',', ReplicatedDisks(g).Select(d => $"{d.Storage}:{d.Volume}"));
            var last = _ReplicationRuns.GetValueOrDefault(job.Id);
            _ReplicationRuns[job.Id] = new FakeReplicationRun(last?.LastSync, DateTimeOffset.UtcNow, 1,
                $"No common base snapshot on volume(s) {volumes}\nPlease remove the problematic volume(s) from the replication target or delete and re-create the whole job {job.Id}");
        }
    }

    /// <summary>Disk copies of a storage that no configuration of the node uses (GET .../storage/{storage}/content lists them like the others).</summary>
    private IEnumerable<Dictionary<string, object?>> CopiesContent(FakeStorage storage, string node, string content, int? vmId) =>
        _Copies.Where(c => c.Node == node && c.Storage == storage.Id && (vmId is null || c.VmId == vmId)
                           && (content == "rootdir") == _Guests.Any(g => g.VmId == c.VmId && g.Type == "lxc"))
            .Select(c => new Dictionary<string, object?>
            {
                ["volid"] = $"{c.Storage}:{c.Volume}", ["size"] = c.Size, ["vmid"] = c.VmId, ["content"] = content, ["format"] = "raw"
            });
}
