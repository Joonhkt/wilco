using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Resilience of the fake cluster: QDevice, pvesr replication, disks (ZFS, SMART, LVM-thin), installed
///     kernels, HA groups, two-step migration of a VM under HA, privileges removed from the token. In the real Proxmox format, with
///     deliberate anomalies for the Health page of the demo.
/// </summary>
public sealed partial class FakePveState
{
    private const long Gib = 1L << 30;

    /// <summary>
    ///     Migration of a VM under HA, like Proxmox: POST .../migrate only passes the request on to the HA manager
    ///     ("hamigrate" task, short); the local agent of the source node then starts the real migration ("qmigrate" task, longer) which
    ///     moves the VM at the end, or fails (PCI device, storage absent from the target) leaving it on its source.
    /// </summary>
    private string HaMigrate(FakeGuest g, string target, FakeHaResource ha)
    {
        var source = g.Node;
        var vmid = g.VmId.ToString(CultureInfo.InvariantCulture);
        string? request = null;
        return request = NewTask(source, "hamigrate", vmid, () =>
        {
            // Service in error: refusal by ha-manager, in the real format (log of a hamigrate task).
            if (ha.CrmState == "error")
            {
                _Tasks.First(t => t.Upid == request).Log.Add($"service '{ha.Sid}' in error state, must be disabled and fixed first");
                throw new FakePveException(500, $"command 'ha-manager migrate {ha.Sid} {target}' failed: exit code 255");
            }

            // Strict affinity rule (PVE 9) that does not allow the target: request refused by the HA manager (approximate text).
            if (StrictRuleRefusing(ha, target) is { } strict)
            {
                _Tasks.First(t => t.Upid == request).Log.Add($"service '{ha.Sid}' is not allowed on node '{target}' (HA rule '{strict}')");
                throw new FakePveException(500, $"command 'ha-manager migrate {ha.Sid} {target}' failed: exit code 255");
            }

            ha.CrmState = "migrate";
            g.Lock = "migrate";
            string? migration = null;
            migration = NewTask(source, g.Type == "lxc" ? "vzmigrate" : "qmigrate", vmid, () =>
            {
                ha.CrmState = null;
                g.Lock = null;
                if (g.Config.Keys.Any(k => k.StartsWith("hostpci", StringComparison.Ordinal)))
                    throw new FakePveException(500, "can't migrate VM which uses local devices: hostpci0");
                var missing = g.Disks().Select(d => d.Storage).Distinct().Where(id => !_Storages.First(s => s.Id == id).IsOn(target)).ToList();
                if (missing.Count > 0)
                    throw new FakePveException(500, $"storage '{missing[0]}' is not available on node '{target}'");
                FinishMigration(g, migration!, target, new Dictionary<string, string>(StringComparer.Ordinal));
                AfterHaMove(g, ha, source, target);
            }, MigrationFirstLine(g, target), Options.CopyDuration ?? Options.TaskDuration * 2);
            var task = _Tasks.First(t => t.Upid == migration);
            task.Live = MigrationLog(g, task.Start);
        }, $"Requesting HA migration for VM {g.VmId} to node {target}", Options.TaskDuration / 3);
    }

    /// <summary>HA resources to move once after their next HA migration (FAKEPVE_HA_BOUNCE, or <see cref="ArmHaBounce" />).</summary>
    private HashSet<string>? _HaBounce;

    /// <summary>The next HA migration of <paramref name="sid" /> ("vm:101") will be followed by a move by the HA manager, once.</summary>
    public void ArmHaBounce(string sid)
    {
        lock (_Lock)
            (_HaBounce ??= new HashSet<string>(Options.HaBounceSids, StringComparer.Ordinal)).Add(sid);
    }

    /// <summary>
    ///     The HA manager after a migration, like PVE 9: it sends the VM back to the preferred node of its node
    ///     affinity rule (FAKEPVE_HA_FAILBACK), or moves it once to a third node, neither source nor target (FAKEPVE_HA_BOUNCE); "qmigrate" task of root@pam,
    ///     "migrate" lock during the trip.
    /// </summary>
    private void AfterHaMove(FakeGuest g, FakeHaResource ha, string source, string node)
    {
        var next = (_HaBounce ??= new HashSet<string>(Options.HaBounceSids, StringComparer.Ordinal)).Remove(ha.Sid)
            ? _Nodes.Select(n => n.Name).Where(n => n != node && n != source).Order(StringComparer.Ordinal).FirstOrDefault()
            : Options.HaFailback ? RulePreferred(ha, node) : null;
        if (next is null)
            return;
        ha.CrmState = "migrate";
        g.Lock = "migrate";
        NewTask(node, g.Type == "lxc" ? "vzmigrate" : "qmigrate", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
        {
            ha.CrmState = null;
            g.Lock = null;
            g.Node = next;
        }, MigrationFirstLine(g, next), Options.TaskDuration);
    }

    /// <summary>Name of the strict, active node affinity rule that lists the resource without allowing <paramref name="node" />; null otherwise.</summary>
    private string? StrictRuleRefusing(FakeHaResource ha, string node) =>
        _HaRules.Values.Where(r => Equals(r.GetValueOrDefault("type"), "node-affinity") && !Equals(r.GetValueOrDefault("disable"), 1)
                && Equals(r.GetValueOrDefault("strict"), 1)
                && (r.GetValueOrDefault("resources") as string ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(ha.Sid, StringComparer.Ordinal)
                && !(r.GetValueOrDefault("nodes") as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(e => e.Split(':', 2)[0] == node))
            .Select(r => r.GetValueOrDefault("rule") as string).FirstOrDefault();

    /// <summary>Preferred node of the active node affinity rule that lists the resource, if it does not accept <paramref name="node" />; null otherwise.</summary>
    private string? RulePreferred(FakeHaResource ha, string node)
    {
        var rule = _HaRules.Values.FirstOrDefault(r => Equals(r.GetValueOrDefault("type"), "node-affinity") && !Equals(r.GetValueOrDefault("disable"), 1)
            && (r.GetValueOrDefault("resources") as string ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(ha.Sid, StringComparer.Ordinal));
        if (rule is null)
            return null;
        var priorities = (rule.GetValueOrDefault("nodes") as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.Split(':', 2)).ToDictionary(p => p[0], p => p.Length == 2 && int.TryParse(p[1], CultureInfo.InvariantCulture, out var v) ? v : 0, StringComparer.Ordinal);
        if (priorities.Count == 0)
            return null;
        var best = priorities.Values.Max();
        var preferred = priorities.Where(p => p.Value == best).Select(p => p.Key).Order(StringComparer.Ordinal).First();
        var strict = Equals(rule.GetValueOrDefault("strict"), 1);
        if (strict && !priorities.ContainsKey(node))
            return preferred;
        return ha.Failback != 0 && (!priorities.TryGetValue(node, out var here) || here < best) ? preferred : null;
    }

    /// <summary>Privilege removed from the simulated token (FAKEPVE_DENY): 403 "Permission check failed", like Proxmox.</summary>
    private void EnsureAllowed(string path, string privilege)
    {
        if (Denied.Contains(privilege, StringComparer.Ordinal))
            throw new FakePveException(403, $"Permission check failed ({path}, {privilege})");
    }

    /// <summary>
    ///     Read that requires <c>Sys.Audit</c> in Proxmox (node status, apt, certificates, network, services, disks: on
    ///     <c>/nodes/{node}</c>; Ceph: on <c>/</c>): refused (403) if the simulated token does not have this privilege. Checked at the API endpoint, not
    ///     in the internal reads of the fake Proxmox.
    /// </summary>
    internal T Audited<T>(string path, Func<T> read)
    {
        EnsureAllowed(path, "Sys.Audit");
        return read();
    }

    /// <summary>GET /cluster/config/qdevice: empty object without a QDevice, otherwise the corosync-qdevice status.</summary>
    internal Dictionary<string, object?> QDevice() => (_QDeviceSet ?? Options.QDeviceHost) is { } host
        ? new Dictionary<string, object?>
        {
            ["Algorithm"] = "Fifty-Fifty split", ["Echo reply"] = "OK", ["Last poll call"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["Model"] = "Net", ["QNetd host"] = $"{host}:5403", ["State"] = "Connected", ["Tie-breaker"] = "Node with lowest node ID"
        }
        : new Dictionary<string, object?>();

    /// <summary>
    ///     GET /cluster/config/nodes: nodes of corosync.conf, text values like Proxmox, one address per link (ring0_addr, ring1_addr…);
    ///     a standalone node is not in a cluster (500, like Proxmox).
    /// </summary>
    internal List<Dictionary<string, object?>> CorosyncNodes()
    {
        lock (_Lock)
            return CorosyncNodesUnlocked();
    }

    private List<Dictionary<string, object?>> CorosyncNodesUnlocked()
    {
        {
            if (_Nodes.Count < 2)
                throw new FakePveException(500, "Corosync config '/etc/pve/corosync.conf' does not exist - is this node part of a cluster?");
            return _Nodes.Select((n, i) =>
            {
                var node = new Dictionary<string, object?>
                {
                    ["name"] = n.Name, ["node"] = n.Name, ["nodeid"] = (i + 1).ToString(CultureInfo.InvariantCulture), ["quorum_votes"] = "1",
                    ["ring0_addr"] = n.Ip
                };
                // Next links: dedicated networks (172.27.<graine + 10 × (lien - 1)>.<n>).
                for (var link = 1; link < CorosyncLinkCount; link++)
                    node[$"ring{link}_addr"] = $"172.27.{Options.Seed + 10 * (link - 1)}.{i + 1}";
                ApplyCorosyncEdits(node, n.Name);
                return node;
            }).ToList();
        }
    }

    /// <summary>
    ///     Replication of VM 100 (disk on zfs-fast) to the second node, on the second fake cluster only: it fails,
    ///     as zfs-fast only exists on the first node (case of a storage absent from the target).
    /// </summary>
    private IEnumerable<(FakeGuest Guest, string Target)> Replications() =>
        Options.Seed == 1 || _Nodes.Count < 2 || Options.LiveDemo
            ? []
            : _Guests.Where(g => g.VmId == 100 && !_ReplicationsDeleted.Contains("100-0")).Select(g => (g, _Nodes.First(n => n.Name != g.Node).Name));

    /// <summary>Jobs created by POST /cluster/replication (id, VM, target, schedule), kept until the fake Proxmox stops.</summary>
    private readonly List<FakeReplicationJob> _ReplicationsAdded = [];

    /// <summary>POST /cluster/replication: creates a local job (free "vm-n" id, known VM, target other than its node); otherwise 500 like the real one.</summary>
    internal void AddReplication(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            var id = form.GetValueOrDefault("id") ?? "";
            var target = form.GetValueOrDefault("target") ?? "";
            var dash = id.IndexOf('-', StringComparison.Ordinal);
            if (dash <= 0 || !int.TryParse(id.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                throw new FakePveException(400, "invalid format - value does not look like a valid replication job ID");
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId) ?? throw new FakePveException(500, $"unable to find VM {vmId}");
            if (target == guest.Node || _Nodes.All(n => n.Name != target))
                throw new FakePveException(500, $"invalid replication target '{target}'");
            if (_ReplicationsAdded.Any(r => r.Id == id) || Replications().Any(r => string.Create(CultureInfo.InvariantCulture, $"{r.Guest.VmId}-0") == id))
                throw new FakePveException(500, $"replication job '{id}' already exists");
            _ReplicationsAdded.Add(new FakeReplicationJob
            {
                Id = id, VmId = vmId, Source = guest.Node, Target = target, Schedule = form.GetValueOrDefault("schedule") ?? "*/15"
            });
        }
    }

    /// <summary>Settings written by PUT /cluster/replication/{id} (schedule, rate, comment, disable), per job.</summary>
    private readonly Dictionary<string, Dictionary<string, object?>> _ReplicationEdits = new(StringComparer.Ordinal);

    /// <summary>Identifiers of all the known jobs (seeded and created).</summary>
    private IEnumerable<string> ReplicationIds() =>
        Replications().Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Guest.VmId}-0")).Concat(_ReplicationsAdded.Select(a => a.Id));

    /// <summary>A job with the written settings on top.</summary>
    private Dictionary<string, object?> WithEdits(Dictionary<string, object?> job)
    {
        if (_ReplicationEdits.TryGetValue((string)job["id"]!, out var edits))
            foreach (var (key, value) in edits)
            {
                if (value is null)
                    job.Remove(key);
                else
                    job[key] = value;
            }

        return job;
    }

    /// <summary>
    ///     PUT /cluster/replication/{id}: schedule, rate (MB/s), comment, disable, remove_job; "delete" removes keys. 500 like the real one for an unknown
    ///     job; the target cannot be changed ("target" refused, like Proxmox).
    /// </summary>
    internal void UpdateReplication(string id, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            if (!ReplicationIds().Contains(id, StringComparer.Ordinal))
                throw new FakePveException(500, $"replication job '{id}' does not exist");
            if (form.ContainsKey("target"))
                throw FakePveException.Param("target", "property is not defined in schema and the schema does not allow additional properties");
            var edits = _ReplicationEdits.TryGetValue(id, out var known) ? known : _ReplicationEdits[id] = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var key in new[] { "schedule", "comment", "remove_job" })
                if (form.GetValueOrDefault(key) is { } text)
                    edits[key] = text;
            if (form.GetValueOrDefault("rate") is { } rate)
                edits["rate"] = double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) && mb >= 1
                    ? mb
                    : throw FakePveException.Param("rate", "value must have a minimum value of 1");
            if (Flag01(form, "disable") is { } disable)
                edits["disable"] = disable;
            foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                edits[key] = null;
        }
    }

    /// <summary>GET /nodes/{node}/replication/{id}/log: { n, t } lines of the last run, as pvesr writes them.</summary>
    internal List<Dictionary<string, object?>> ReplicationLog(string node, string id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var job = ReplicationJobs().FirstOrDefault(j => (string?)j["id"] == id && (string?)j["source"] == node)
                      ?? throw new FakePveException(500, $"replication job '{id}' does not exist");
            var stamp = DateTimeOffset.UtcNow.AddMinutes(-6).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            var vm = job["guest"];
            string[] lines =
            [
                $"{stamp} {id}: start replication job", $"{stamp} {id}: guest => VM {vm}, running => 1",
                $"{stamp} {id}: volumes => local-zfs:vm-{vm}-disk-0", $"{stamp} {id}: create snapshot '__replicate_{id}__' on local-zfs:vm-{vm}-disk-0",
                $"{stamp} {id}: incremental sync 'local-zfs:vm-{vm}-disk-0'", $"{stamp} {id}: end replication job"
            ];
            return [.. lines.Select((t, n) => new Dictionary<string, object?> { ["n"] = n + 1, ["t"] = t })];
        }
    }

    /// <summary>GET /cluster/replication: configuration of the jobs.</summary>
    internal List<Dictionary<string, object?>> ReplicationJobs()
    {
        lock (_Lock)
        {
            return Replications().Select(r => new Dictionary<string, object?>
            {
                ["id"] = $"{r.Guest.VmId}-0", ["type"] = "local", ["guest"] = r.Guest.VmId, ["jobnum"] = 0, ["target"] = r.Target, ["schedule"] = "*/15",
                ["source"] = r.Guest.Node
            }).Concat(_ReplicationsAdded.Select(a => new Dictionary<string, object?>
            {
                ["id"] = a.Id, ["type"] = "local", ["guest"] = a.VmId, ["jobnum"] = int.Parse(a.Id[(a.Id.IndexOf('-', StringComparison.Ordinal) + 1)..], CultureInfo.InvariantCulture),
                ["target"] = a.Target, ["schedule"] = a.Schedule, ["source"] = a.Source
            })).Select(WithEdits).Where(j => j["id"] is string id && !_ReplicationsDeleted.Contains(id)).ToList();
        }
    }

    /// <summary>GET /nodes/{node}/replication: state of the jobs whose VM is on this node.</summary>
    internal List<Dictionary<string, object?>> ReplicationStatus(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var now = DateTimeOffset.UtcNow;
            // "fix jobs for stolen guest" (ReplicationState.pm, job_status): reading the state puts right the jobs of a VM that arrived otherwise.
            RepairReplicationJobs(node);
            return Replications().Where(r => r.Guest.Node == node).Select(r => new Dictionary<string, object?>
            {
                ["id"] = $"{r.Guest.VmId}-0", ["type"] = "local", ["guest"] = r.Guest.VmId, ["jobnum"] = 0, ["target"] = r.Target, ["schedule"] = "*/15",
                ["source"] = node, ["vmtype"] = "qemu", ["last_sync"] = 0, ["last_try"] = now.AddMinutes(-10).ToUnixTimeSeconds(),
                ["next_sync"] = now.AddMinutes(5).ToUnixTimeSeconds(), ["duration"] = 0.85, ["fail_count"] = 3,
                ["error"] = $"storage 'zfs-fast' is not available on node '{r.Target}'"
            }).Concat(_ReplicationsAdded.Where(a => _Guests.FirstOrDefault(g => g.VmId == a.VmId)?.Node == node && !_ReplicationsDeleted.Contains(a.Id)).Select(a =>
            {
                var run = _ReplicationRuns.GetValueOrDefault(a.Id) ?? new FakeReplicationRun(now.AddMinutes(-6), now.AddMinutes(-6));
                var state = new Dictionary<string, object?>
                {
                    ["id"] = a.Id, ["type"] = "local", ["guest"] = a.VmId, ["target"] = a.Target, ["schedule"] = a.Schedule, ["source"] = node,
                    ["vmtype"] = _Guests.First(g => g.VmId == a.VmId).Type, ["last_sync"] = run.LastSync?.ToUnixTimeSeconds() ?? 0,
                    ["last_try"] = run.LastTry?.ToUnixTimeSeconds() ?? 0, ["next_sync"] = now.AddMinutes(9).ToUnixTimeSeconds(), ["duration"] = 4.2,
                    ["fail_count"] = run.FailCount
                };
                if (run.Error is { } error)
                    state["error"] = error;
                if (run.Running)
                    state["pid"] = 4242;
                return state;
            })).Select(WithEdits).ToList();
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/replication/{id}/schedule_now: accepted for a job whose VM is on this node (Proxmox answers without a UPID, the
    ///     job starts at the next pvesr pass); otherwise 500 like the real one.
    /// </summary>
    internal void ScheduleReplicationNow(string node, string id)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (Replications().All(r => r.Guest.Node != node || string.Create(CultureInfo.InvariantCulture, $"{r.Guest.VmId}-0") != id)
                && _ReplicationsAdded.All(a => a.Id != id || _Guests.FirstOrDefault(g => g.VmId == a.VmId)?.Node != node))
                throw new FakePveException(500, $"replication job '{id}' does not exist");
        }
    }

    /// <summary>GET /nodes/{node}/disks/zfs: rpool everywhere, and zfs-fast on the first node (degraded on the first fake cluster).</summary>
    internal List<Dictionary<string, object?>> ZfsPools(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var pools = new List<Dictionary<string, object?>> { Pool("rpool", 476 * Gib, 22 * Gib, "ONLINE") };
            if (_Nodes[0].Name == node)
                pools.Add(Pool("zfs-fast", 1800 * Gib, 420 * Gib, Options is { Seed: 1, LiveDemo: false } ? "DEGRADED" : "ONLINE"));
            return pools;
        }

        static Dictionary<string, object?> Pool(string name, long size, long alloc, string health) => new()
        {
            ["name"] = name, ["size"] = size, ["alloc"] = alloc, ["free"] = size - alloc, ["frag"] = 4, ["dedup"] = 1.0, ["health"] = health
        };
    }

    /// <summary>Disque du miroir zfs-fast : 2 To.</summary>
    private const long ZfsFastDiskSize = 2000398934016;

    /// <summary>
    ///     GET /nodes/{node}/disks/list: two SSDs (rpool) and one NVMe (LVM) per node, two zfs-fast SSDs on the first; on the first fake
    ///     cluster, the NVMe of the 2nd node is worn. Ceph disks (<see cref="CephDisks" />): the NVMes of its OSDs (osdid and osdid-list) in the
    ///     scenario, two free SSDs per node on a cluster without Ceph at the start.
    /// </summary>
    internal List<Dictionary<string, object?>> Disks(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            FailDiskListIfDue();
            var index = _Nodes.FindIndex(n => n.Name == node);
            var worn =Options is { Seed: 1, LiveDemo: false } && index == 1;
            return
            [
                Disk("/dev/sda", "ATA", "SAMSUNG MZ7LH480HAHQ-00005", "ssd", 480 * Gib, 97 - index, "ZFS"),
                Disk("/dev/sdb", "ATA", "SAMSUNG MZ7LH480HAHQ-00005", "ssd", 480 * Gib, 96 - index, "ZFS"),
                Disk("/dev/nvme0n1", "Micron", "Micron_7450_MTFDKBA960TFR", "nvme", 960 * Gib, worn ? 14 : 99, "LVM"),
                // zfs-fast mirror (1.8 TiB), on the first node only, like the pool.
                .. index == 0
                    ? new[] { Disk("/dev/sde", "ATA", "SAMSUNG MZ7L32T0HBLT-00A07", "ssd", ZfsFastDiskSize, 98, "ZFS"), Disk("/dev/sdf", "ATA", "SAMSUNG MZ7L32T0HBLT-00A07", "ssd", ZfsFastDiskSize, 98, "ZFS") }
                    : [],
                // Free disks of the first node (tests of replacing a zfs-fast disk): one large enough, the other too small.
                .. index == 0 && SpareDisks
                    ? new[] { Disk("/dev/sdg", "ATA", "SAMSUNG MZ7L32T0HBLT-00A07", "ssd", ZfsFastDiskSize, 100, ""), Disk("/dev/sdh", "ATA", "SAMSUNG MZ7LH480HAHQ-00005", "ssd", 480 * Gib, 100, "") }
                    : [],
                .. CephDisks(node).Select(d =>
                {
                    var nvme = d.Dev.StartsWith("/dev/nvme", StringComparison.Ordinal);
                    var disk = Disk(d.Dev, nvme ? "KIOXIA" : "ATA", d.Model, nvme ? "nvme" : "ssd", d.Size, 100, d.OsdId is null ? "" : "LVM");
                    // OSD disk: numbers as text ("\"osdid\": \"4\", \"osdid-list\": [\"4\"]"), like Proxmox VE 9; otherwise -1 as a number.
                    if (d.OsdId is { } osd)
                    {
                        (disk["osdid"], disk["osdid-list"]) = (osd.ToString(CultureInfo.InvariantCulture),
                            CephDiskOsds(osd).Select(o => o.ToString(CultureInfo.InvariantCulture)).ToArray());
                        // Encrypted by Ceph (dm-crypt): 1 for an OSD created "encrypted" (FakePveState.Sed), 0 otherwise, like Proxmox.
                        disk["osdencrypted"] = _CephEncryptedDisks.Contains((node, d.Dev)) ? 1 : 0;
                    }
                    else
                        disk.Remove("used");
                    return disk;
                })
            ];

            Dictionary<string, object?> Disk(string path, string vendor, string model, string type, long size, int wearout, string used)
            {
                var serial = string.Create(CultureInfo.InvariantCulture, $"S4{Options.Seed}{index}{path.Replace("/dev/", "", StringComparison.Ordinal).ToUpperInvariant()}{index:000}");
                return new Dictionary<string, object?>
                {
                    ["devpath"] = path, ["model"] = model, ["serial"] = serial,
                    ["type"] = type, ["size"] = size, ["health"] = "PASSED", ["wearout"] = WornDisk == $"{node}{path}" ? 6 : wearout, ["used"] = used, ["gpt"] = 1, ["rpm"] = 0,
                    ["vendor"] = vendor, ["wwn"] = "unknown", ["osdid"] = -1, ["osdid-list"] = null,
                    ["by_id_link"] = $"/dev/disk/by-id/{(type == "nvme" ? "nvme" : "ata")}-{model.Replace(' ', '_')}_{serial}"
                };
            }
        }
    }

    /// <summary>GET /nodes/{node}/disks/lvmthin: pve/data pool; on the first fake cluster, its metadata is 82% full on the last node.</summary>
    internal List<Dictionary<string, object?>> LvmThinPools(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var metadataSize = (long)(9.3 * Gib);
            var full = Options is { Seed: 1, LiveDemo: false } && _Nodes.Count > 1 && _Nodes[^1].Name == node;
            return
            [
                new()
                {
                    ["lv"] = "data", ["vg"] = "pve", ["lv_size"] = 900 * Gib, ["used"] = 310 * Gib, ["metadata_size"] = metadataSize,
                    ["metadata_used"] = (long)(metadataSize * (full ? 0.82 : 0.11))
                }
            ];
        }
    }

    /// <summary>
    ///     GET /nodes/{node}/apt/versions: installed Proxmox packages. All nodes run 6.14.8-2-pve; the last one (updated,
    ///     nothing left pending) has already installed 6.14.11-2: it must reboot, while the first one is still waiting for that kernel in apt.
    /// </summary>
    internal List<Dictionary<string, object?>> AptVersions(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            // New kernel installed: the last node (scenario), and any node updated through the console (FakePveState.Maintenance).
            var upgraded = NewKernelInstalled(node);
            var manager = upgraded || IsUpgraded(node) ? "9.0.11" : "9.0.10";
            var list = new List<Dictionary<string, object?>>
            {
                Package("proxmox-ve", manager, "Proxmox Virtual Environment", ("RunningKernel", RunningKernel(node)), ("ManagerVersion", manager)),
                Package("pve-manager", manager, "Proxmox Virtual Environment Management Tools"),
                Package("proxmox-kernel-helper", "9.0.3", "Function for various kernel maintenance tasks."),
                Package("proxmox-kernel-6.14", upgraded ? "6.14.11-2" : "6.14.8-2", "Latest Proxmox Kernel Image"),
                Package("proxmox-kernel-6.14.8-2-pve-signed", "6.14.8-2", "Proxmox Kernel Image (signed)"),
                Package("pve-qemu-kvm", InstalledQemu, "Full virtualization on x86 hardware")
            };
            if (upgraded)
                list.Add(Package("proxmox-kernel-6.14.11-2-pve-signed", "6.14.11-2", "Proxmox Kernel Image (signed)"));
            return list;
        }

        static Dictionary<string, object?> Package(string name, string version, string title, params (string Key, string Value)[] extra)
        {
            var package = new Dictionary<string, object?>
            {
                ["Package"] = name, ["Title"] = title, ["Version"] = version, ["OldVersion"] = version, ["CurrentState"] = "Installed", ["Origin"] = "Proxmox",
                ["Priority"] = "optional", ["Section"] = "admin", ["Arch"] = "amd64"
            };
            foreach (var (key, value) in extra)
                package[key] = value;
            return package;
        }
    }

    /// <summary>
    ///     GET /cluster/ha/groups (PVE 8): "prod" group, which prefers the last node and brings its VMs back there (no nofailback); without the
    ///     nodes that left it.
    /// </summary>
    internal List<Dictionary<string, object?>> HaGroups()
    {
        lock (_Lock)
            return HaGroupList();
    }
}

/// <summary>Resilience routes of the fake Proxmox (FakePveState.Resilience).</summary>
internal static class FakePveResilienceApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/cluster/config/qdevice", () => FakePveApp.Data(state.QDevice()));
        api.MapGet("/cluster/config/nodes", () => FakePveApp.Data(state.Audited("/", state.CorosyncNodes)));
        api.MapGet("/cluster/config/totem", () => FakePveApp.Data(state.Audited("/", state.CorosyncTotem)));
        api.MapGet("/cluster/replication", () => FakePveApp.Data(state.ReplicationJobs()));
        api.MapPost("/cluster/replication", async (HttpRequest request) =>
        {
            state.AddReplication(await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapGet("/cluster/ha/groups", () => FakePveApp.Data(state.HaGroups()));
        api.MapGet("/nodes/{node}/replication", (string node) => FakePveApp.Data(state.ReplicationStatus(node)));
        api.MapPut("/cluster/replication/{id}", async (string id, HttpRequest request) =>
        {
            state.UpdateReplication(id, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapGet("/nodes/{node}/replication/{id}/log", (string node, string id) => FakePveApp.Data(state.ReplicationLog(node, id)));
        api.MapPost("/nodes/{node}/replication/{id}/schedule_now", (string node, string id) =>
        {
            state.ScheduleReplicationNow(node, id);
            return FakePveApp.Data(null);
        });
        api.MapGet("/nodes/{node}/disks/zfs/{pool}", (string node, string pool) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.ZfsDetail(node, pool))));
        api.MapGet("/nodes/{node}/disks/smart", (string node, string disk) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.DiskSmart(node, disk))));
        api.MapGet("/nodes/{node}/disks/zfs", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.ZfsPools(node))));
        api.MapGet("/nodes/{node}/disks/list", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.Disks(node))));
        api.MapGet("/nodes/{node}/disks/lvmthin", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.LvmThinPools(node))));
        api.MapGet("/nodes/{node}/apt/versions", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.AptVersions(node))));
    }
}
