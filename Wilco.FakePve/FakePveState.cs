using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     In-memory state of a fake Proxmox VE cluster. All the methods take the lock: concurrent
///     requests see a consistent state, and tasks apply their effect only once.
/// </summary>
public sealed partial class FakePveState
{
    private static readonly string[] _VmNames =
    [
        "dev-sql-01", "dev-web-01", "staging-app-01", "ci-runner-01", "ci-runner-02", "monitoring", "backup-srv", "test-migration",
        "dev-api-02", "ldap-test", "dev-docker-01", "old-crm", "dev-front-01", "sandbox-qa", "win-test-01"
    ];

    private static readonly string[] _CtNames = ["dns-01", "reverse-proxy", "grafana"];

    private readonly Lock _Lock = new();
    private readonly List<FakeNode> _Nodes = [];
    private readonly List<FakeGuest> _Guests = [];
    private readonly List<FakeStorage> _Storages = [];
    private readonly List<FakeBackup> _Backups = [];
    private readonly List<FakeTask> _Tasks = [];
    private readonly List<FakeHaResource> _Ha = [];
    private int _Pid = 0x1000;

    /// <summary>Origin instant of the seeded VMs ("meta: ctime"), 400 days before startup: older than any seeded backup.</summary>
    private readonly DateTimeOffset _Origin = DateTimeOffset.UtcNow.AddDays(-400);

    /// <summary>Night of a seeded backup: "2026-11-04T02:00:07Z", 02:00:00 plus the namespace offset.</summary>
    private static string NightStamp(DateTimeOffset day, int skewSeconds) =>
        new DateTimeOffset(day.UtcDateTime.Date.AddHours(2), TimeSpan.Zero).AddSeconds(skewSeconds).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public FakePveState(FakePveOptions options)
    {
        Options = options;
        Latency = options.Latency;
        foreach (var node in options.Pve8Nodes)
            NodesOnPve8[node] = true;
        Seed();
        SeedPbs();
        SeedLiveDemo();
        SeedPendingConfig();
        SeedOutdatedQemu();
        SeedCephZones();
    }

    public FakePveOptions Options { get; }

    /// <summary>Delay of each request (FAKEPVE_LATENCY_MS at the start); a test changes it along the way (slowed-down datacenter).</summary>
    public TimeSpan Latency { get; set; }

    private TaskCompletionSource? _Held;

    /// <summary>Silent datacenter (tests): each request waits for <see cref="Release" />, without a clock.</summary>
    public void Hold() => Interlocked.CompareExchange(ref _Held, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), null);

    /// <summary>End of the silence: the waiting requests and the following ones answer.</summary>
    public void Release() => Interlocked.Exchange(ref _Held, null)?.TrySetResult();

    /// <summary>Tests: VM that the list of the cluster still gives as stopped, whatever its own status says (list late, as after a live copy).</summary>
    internal int? ListedStopped { get; set; }

    /// <summary>Wait of a request as long as the datacenter is silent; null otherwise.</summary>
    internal Task? Held => Volatile.Read(ref _Held)?.Task;

    // ------------------------------------------------------------------ lecture

    internal static object Version() => new Dictionary<string, object?> { ["version"] = "9.0.10", ["release"] = "9.0", ["repoid"] = "fake1234" };

    internal List<Dictionary<string, object?>> ClusterStatus()
    {
        lock (_Lock)
        {
            TickNodes();
            var list = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["type"] = "cluster", ["id"] = "cluster", ["name"] = Options.ClusterName, ["nodes"] = _Nodes.Count,
                    ["quorate"] = _Nodes.Count(n => n.Online) * 2 > _Nodes.Count ? 1 : 0, ["version"] = 5
                }
            };
            list.AddRange(_Nodes.Select((n, i) => new Dictionary<string, object?>
            {
                ["type"] = "node", ["id"] = "node/" + n.Name, ["name"] = n.Name, ["ip"] = n.Ip, ["online"] = n.Online ? 1 : 0,
                ["local"] = i == 0 ? 1 : 0, ["nodeid"] = i + 1, ["level"] = ""
            }));
            return list;
        }
    }

    /// <summary>GET /nodes: one node per row, "online" or "offline" like Proxmox (connection log, Health; certificates).</summary>
    internal List<Dictionary<string, object?>> NodeList()
    {
        lock (_Lock)
        {
            TickNodes();
            return [.. _Nodes.Select(n => new Dictionary<string, object?>
            {
                ["type"] = "node", ["id"] = "node/" + n.Name, ["node"] = n.Name, ["status"] = n.Online ? "online" : "offline", ["level"] = ""
            })];
        }
    }

    /// <summary>
    ///     VMs that the token has no right on: left out of GET /cluster/resources, without an error, while their number stays taken
    ///     (GET /cluster/nextid), like Proxmox.
    /// </summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<int, byte> HiddenGuests { get; } = new();

    internal List<Dictionary<string, object?>> Resources()
    {
        lock (_Lock)
        {
            Tick();
            var now = DateTimeOffset.UtcNow;
            var list = new List<Dictionary<string, object?>>();

            // Like Proxmox (Cluster.pm, extract_node_stats): without Sys.Audit on /nodes/{nœud}, the node only has its identity and state.
            var nodeStats = !Options.DeniedPrivileges.Contains("Sys.Audit", StringComparer.Ordinal);
            foreach (var node in _Nodes)
            {
                if (!nodeStats)
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["id"] = "node/" + node.Name, ["type"] = "node", ["node"] = node.Name, ["status"] = node.Online ? "online" : "offline", ["level"] = ""
                    });
                    continue;
                }

                var guests = _Guests.Where(g => g.Node == node.Name).ToList();
                list.Add(new Dictionary<string, object?>
                {
                    ["id"] = "node/" + node.Name, ["type"] = "node", ["node"] = node.Name, ["status"] = node.Online ? "online" : "offline",
                    ["cpu"] = node.Online ? Math.Round(0.05 + guests.Where(g => g.Status == "running").Sum(g => LiveCpu(g) * g.Cores) / node.Cores, 4) : 0,
                    ["maxcpu"] = node.Cores, ["mem"] = node.Online ? node.BaseMem + guests.Sum(g => g.Mem) : 0, ["maxmem"] = node.MaxMem,
                    ["disk"] = node.Disk, ["maxdisk"] = node.MaxDisk, ["uptime"] = node.Online ? (long)(now - node.StartedAt).TotalSeconds : 0,
                    ["level"] = ""
                });
            }

            // One HA allocation per identifier, the first one as before (a lookup per guest and per read cost guests × allocations).
            var haBySid = new Dictionary<string, FakeHaResource>(StringComparer.Ordinal);
            foreach (var h in _Ha)
                haBySid.TryAdd(h.Sid, h);
            foreach (var g in _Guests.Where(g => !_Unlisted.Contains(g.VmId)))
            {
                var entry = new Dictionary<string, object?>
                {
                    ["id"] = $"{g.Type}/{g.VmId}", ["type"] = g.Type, ["vmid"] = g.VmId, ["name"] = g.Name, ["node"] = g.Node, ["status"] = g.VmId == ListedStopped ? "stopped" : g.Status == "inmigrate" ? "running" : g.Status,
                    ["cpu"] = g.Status == "running" ? LiveCpu(g) : 0, ["maxcpu"] = g.Cores, ["mem"] = g.Status == "running" ? LiveMem(g) : g.Mem, ["maxmem"] = g.MaxMem, ["disk"] = 0,
                    ["maxdisk"] = g.BootDiskSize, ["uptime"] = g.Status == "running" ? (long)(now - g.StartedAt).TotalSeconds : 0,
                    ["template"] = g.Template ? 1 : 0, ["tags"] = g.Config.GetValueOrDefault("tags")
                };
                if (g.Status == "running")
                    AddResourceCounters(g, entry);
                if (g.Lock is not null)
                    entry["lock"] = g.Lock;
                if (haBySid.TryGetValue(g.Sid, out var ha))
                    entry["hastate"] = ha.CrmState ?? ha.State;
                // Like Proxmox (Cluster.pm): without Pool.Audit on /pool/{pool}, the pool field is removed, without an error.
                if (g.Pool is not null && PoolVisible())
                    entry["pool"] = g.Pool;
                list.Add(entry);
            }

            foreach (var node in _Nodes)
            {
                foreach (var s in _Storages.Where(s => s.IsOn(node.Name)))
                {
                    list.Add(new Dictionary<string, object?>
                    {
                        ["id"] = $"storage/{node.Name}/{s.Id}", ["type"] = "storage", ["storage"] = s.Id, ["node"] = node.Name,
                        ["status"] = node.Online ? "available" : "unknown", ["plugintype"] = s.Type, ["shared"] = s.Shared ? 1 : 0,
                        ["content"] = s.Content, ["disk"] = UsedOn(s, node.Name), ["maxdisk"] = s.Total
                    });
                }
            }

            return list;
        }
    }

    /// <summary>The number is taken by a VM or a container, the tasks that came due being ended.</summary>
    internal bool HasGuest(int vmId)
    {
        lock (_Lock)
        {
            Tick();
            return _Guests.Any(g => g.VmId == vmId);
        }
    }

    /// <summary>The storage has room again for the backups of this VM.</summary>
    internal void ForgetBackups(int vmId)
    {
        lock (_Lock)
            _Backups.RemoveAll(b => b.VmId == vmId);
    }

    internal FakeGuest Guest(string node, string type, int vmId)
    {
        lock (_Lock)
        {
            Tick();
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId && g.Type == type);
            return guest is not null && guest.Node == node
                ? guest
                : throw new FakePveException(500,
                    $"Configuration file 'nodes/{node}/{(type == "lxc" ? "lxc" : "qemu-server")}/{vmId}.conf' does not exist");
        }
    }

    /// <summary>
    ///     POST …/qemu/{id}/monitor: only the "balloon &lt;Mo&gt;" command is known (the balloon is set right away); response
    ///     <c>{ data: "" }</c> like Proxmox. VM stopped or unknown command: 500 error with an HTTP reason.
    /// </summary>
    internal void Monitor(FakeGuest g, string command)
    {
        lock (_Lock)
        {
            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (g.Status == "stopped" || g.Type != "qemu")
                throw new FakePveException(500, $"VM {g.VmId} not running");
            if (parts is not ["balloon", var mb] || !long.TryParse(mb, out var value) || value <= 0 || value << 20 > g.MaxMem)
                throw new FakePveException(500, $"unknown monitor command '{command}'");
            // Like the host: pages given back by the balloon leave the node's RAM, and do not come back to it when it is deflated.
            g.HostMem = Math.Min(g.HostUsed, value << 20);
            g.BalloonActual = value << 20 >= g.MaxMem ? null : value << 20;
        }
    }

    internal Dictionary<string, object?> GuestStatus(FakeGuest g)
    {
        lock (_Lock)
        {
            var status = new Dictionary<string, object?>
            {
                ["status"] = g.Status is "paused" or "inmigrate" ? "running" : g.Status, ["vmid"] = g.VmId, ["name"] = g.Name, ["cpus"] = g.Cores,
                ["maxmem"] = g.MaxMem, ["mem"] = g.Mem, ["memhost"] = g.Status == "stopped" ? 0 : g.HostUsed, ["uptime"] = g.Status == "stopped" ? 0 : (long)(DateTimeOffset.UtcNow - g.StartedAt).TotalSeconds,
                ["ha"] = _Ha.FirstOrDefault(h => h.Sid == g.Sid) is { } ha
                    ? new Dictionary<string, object?> { ["managed"] = 1, ["state"] = ha.State }
                    : new Dictionary<string, object?> { ["managed"] = 0 }
            };
            if (g.Type == "qemu")
                status["qmpstatus"] = g.Status;
            // Like Proxmox: running-qemu and running-machine only for a running VM.
            if (g.Type == "qemu" && g.Status != "stopped")
            {
                var qemu = RunningQemu(g);
                status["running-qemu"] = qemu;
                status["running-machine"] = "pc-i440fx-" + string.Join('.', qemu.Split('.').Take(2)) + "+pve0";
            }
            if (g.Status != "stopped" && g.HasBalloonDriver)
            {
                // Like Proxmox: ballooninfo only if the guest driver responds; balloon = RAM currently given to the guest.
                status["balloon"] = g.BalloonActual ?? g.MaxMem;
                status["ballooninfo"] = new Dictionary<string, object?>
                {
                    ["actual"] = g.BalloonActual ?? g.MaxMem, ["max_mem"] = g.MaxMem, ["total_mem"] = g.MaxMem, ["free_mem"] = g.MaxMem - g.Mem,
                    ["last_update"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                };
            }
            if (g.Lock is not null)
                status["lock"] = g.Lock;
            if (g.Type == "qemu" && g.Status != "stopped")
                AddLiveCounters(g, status, Options.Showcase ? ShowcaseIops(g) : null);
            return status;
        }
    }

    /// <summary>
    ///     GET …/config like Proxmox: pending changes applied (a key with a pending removal is no longer there);
    ///     <paramref name="current" />: the running configuration only.
    /// </summary>
    internal Dictionary<string, string> Config(FakeGuest g, bool current = false)
    {
        lock (_Lock)
        {
            var config = Rendered(g, g.Config);
            if (current)
                return config;
            foreach (var (key, value) in g.Pending)
            {
                if (value is null)
                    config.Remove(key);
                else
                    config[key] = value;
            }

            return config;
        }
    }

    /// <summary>"digest" of the VM's file, like Proxmox: it changes with every line, the lock and the snapshot sections.</summary>
    internal string ConfigDigest(FakeGuest g)
    {
        lock (_Lock)
        {
            var lines = Config(g).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}: {c.Value}").Append($"lock: {g.Lock}").Concat(g.Snapshots.Select(s => $"[{s.Name}]"));
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..40];
        }
    }

    /// <summary>
    ///     Configuration of a snapshot (GET …/snapshot/{name}/config), like Proxmox: the snapshot section (markers of that time) with snaptime,
    ///     parent and description; an unknown snapshot: 500 "snapshot '…' does not exist".
    /// </summary>
    internal Dictionary<string, string> SnapshotConfig(FakeGuest g, string name)
    {
        lock (_Lock)
        {
            var snapshot = g.Snapshots.FirstOrDefault(s => s.Name == name) ?? throw new FakePveException(500, $"snapshot '{name}' does not exist");
            var config = Rendered(g, snapshot.Config ?? new Dictionary<string, string>(StringComparer.Ordinal));
            config["snaptime"] = snapshot.SnapTime.ToString(CultureInfo.InvariantCulture);
            if (snapshot.Parent is { } parent)
                config["parent"] = parent;
            if (snapshot.Description is { Length: > 0 } description)
                config["description"] = description;
            return config;
        }
    }

    private Dictionary<string, string> Rendered(FakeGuest g, IReadOnlyDictionary<string, string> source)
    {
        var config = new Dictionary<string, string>(source);
        // "meta: creation-qemu=9.0.2,ctime=…" as Proxmox sets it when creating a VM: without this date, the portal ownership rule
        // deems every backup "of unknown origin" and offers none. A seeded VM predates its backups, a VM created
        // through the API dates from its creation.
        if (g is { Type: "qemu", WithoutMeta: false } && !config.ContainsKey("meta"))
            config["meta"] = string.Create(CultureInfo.InvariantCulture, $"creation-qemu=9.0.2,ctime={(g.Created ?? _Origin).ToUnixTimeSeconds()}");
        // Network card of a container without "hwaddr": Proxmox generates a random one at creation; here, one per object (stable from one read to
        // the next, different for a container recreated under the same number), the identity fingerprint relies on it.
        if (g.Type == "lxc")
            foreach (var key in config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal) && !config[k].Contains("hwaddr=", StringComparison.Ordinal)).ToList())
                config[key] = string.Create(CultureInfo.InvariantCulture,
                    $"{config[key]},hwaddr=BC:24:11:{(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(g) >> 16) & 0xFF:X2}:{(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(g) >> 8) & 0xFF:X2}:{(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(g) + key[^1]) & 0xFF:X2}");
        return config;
    }

    internal List<Dictionary<string, object?>> Snapshots(FakeGuest g)
    {
        lock (_Lock)
        {
            var list = g.Snapshots.Select(s => new Dictionary<string, object?>
            {
                ["name"] = s.Name, ["description"] = s.Description ?? "", ["snaptime"] = s.SnapTime, ["vmstate"] = s.VmState ? 1 : 0, ["parent"] = s.Parent
            }).ToList();
            list.Add(new Dictionary<string, object?>
            {
                ["name"] = "current", ["description"] = "You are here!", ["parent"] = g.Snapshots.LastOrDefault()?.Name, ["running"] = g.Status == "running" ? 1 : 0
            });
            return list;
        }
    }

    internal List<Dictionary<string, object?>> NodeStorages(string node, string? content)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            return _Storages
                .Where(s => s.IsOn(node) && (content is null || s.Accepts(content)))
                .Select(s => new Dictionary<string, object?>
                {
                    ["storage"] = s.Id, ["type"] = s.Type, ["content"] = s.Content, ["active"] = s.Unreachable ? 0 : 1, ["enabled"] = 1, ["shared"] = s.Shared ? 1 : 0,
                    ["total"] = s.Total, ["used"] = UsedOn(s, node), ["avail"] = s.Total - UsedOn(s, node)
                })
                .ToList();
        }
    }

    internal List<Dictionary<string, object?>> StorageContent(string node, string storage, string? content, int? vmId, IReadOnlyList<FakeBackup>? pbs = null)
    {
        lock (_Lock)
        {
            Tick();
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node))
                    ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            if (content == "iso")
                return [.. IsoContent(s)];
            if (content == "import")
                return [.. ImportContent(s)];
            if (content == "vztmpl")
                return [.. TemplateContent(s, node)];
            if (content is "images" or "rootdir")
                return [.. VolumeContent(s, node, content, vmId)];
            if (content is not null && content != "backup")
                return [];
            // Linked "pbs" storage: the backups of the fake PBS, its verification included; otherwise its own list, verification as the fake
            // PBS gives it (the latest of each VM not verified yet); never on a vzdump file.
            var linked = pbs is not null && IsLinkedPbs(s);
            var backups = linked ? [.. pbs!] : _Backups.Where(b => b.Storage == s.Id).ToList();
            var items = backups
                .Where(b => vmId is null || b.VmId == vmId)
                .Select(b => new Dictionary<string, object?>
                {
                    ["volid"] = b.VolId, ["ctime"] = b.CTime, ["size"] = b.Size, ["format"] = b.Format, ["notes"] = b.Notes,
                    ["protected"] = b.Protected ? 1 : 0, ["vmid"] = b.VmId, ["content"] = "backup", ["subtype"] = b.Format == "pbs-ct" ? "lxc" : "qemu",
                    // Encrypted: the fingerprint of the PBS storage key, or "1", like Proxmox; absent otherwise.
                    ["encrypted"] = s.Type == "pbs" && s.Config?.GetValueOrDefault("encryption-key") is { } key ? key.ToString() : null,
                    ["verification"] = (linked ? b.Verification
                        : s.Type == "pbs" ? FakeBackupPlan.Verification(b.VmId.ToString(CultureInfo.InvariantCulture),
                            backups.Count(o => o.VmId == b.VmId && o.CTime > b.CTime))
                        : null) is { } state
                        ? new Dictionary<string, object?> { ["state"] = state }
                        : null
                })
                .ToList();
            // Without a filter, like Proxmox: all the content of the storage (ISOs and imported images too).
            if (content is null && vmId is null)
                items.AddRange(IsoContent(s).Concat(ImportContent(s)));
            return items;
        }
    }

    /// <summary>
    ///     VM disks on a storage (content=images: those of QEMU VMs; rootdir: those of containers), like Proxmox: one volume per
    ///     disk of the configuration, its size and VMID; on a local storage, only the VMs of the node being read. Called under the lock.
    /// </summary>
    private IEnumerable<Dictionary<string, object?>> VolumeContent(FakeStorage storage, string node, string content, int? vmId) =>
        _Guests.Where(g => (content == "rootdir") == (g.Type == "lxc") && (storage.Shared || g.Node == node) && (vmId is null || g.VmId == vmId))
            .SelectMany(g => g.Disks().Select(d => (d.Key, d.Storage, d.Volume))
                .Concat(g.SnapshotHeldVolumes.Select(v => v.Split(':', 2)).Where(v => v.Length == 2).Select(v => (Key: "", Storage: v[0], Volume: v[1])))
                .Where(d => d.Storage == storage.Id).Select(d => new Dictionary<string, object?>
            {
                ["volid"] = $"{d.Storage}:{d.Volume}", ["size"] = d.Key.Length > 0 ? g.SizeOf(d.Key) : 0, ["vmid"] = g.VmId, ["content"] = content,
                ["format"] = d.Volume.EndsWith(".qcow2", StringComparison.Ordinal) ? "qcow2" : "raw", ["ctime"] = g.StartedAt.ToUnixTimeSeconds()
            })).Concat(storage.Shared ? [] : CopiesContent(storage, node, content, vmId));

    internal Dictionary<string, object?> MigratePrecondition(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g is { Lock: not null, LockRefusesPlan: true })
                throw new FakePveException(500, $"VM is locked ({g.Lock})");
            var used = g.Disks().Select(d => d.Storage).Distinct().ToList();
            var allowed = new List<string>();
            var notAllowed = new Dictionary<string, object?>();
            // Like Proxmox 9: computed for a running VM too, and an allowed node also appears in not_allowed_nodes, empty.
            foreach (var node in _Nodes.Where(n => n.Name != g.Node && n.Online))
            {
                var missing = used.Where(id => _Storages.First(s => s.Id == id).IsOn(node.Name) is false).ToList();
                if (missing.Count == 0)
                    allowed.Add(node.Name);
                notAllowed[node.Name] = missing.Count == 0 ? [] : new Dictionary<string, object?> { ["unavailable_storages"] = missing };
            }

            // Like Proxmox: each snapshot covers the VM's disks ("referenced_in_snapshot": { name: 1 }, absent without a snapshot).
            var localDisks = g.Disks()
                .Where(d => !_Storages.First(s => s.Id == d.Storage).Shared)
                .Select(d =>
                {
                    var disk = new Dictionary<string, object?>
                    {
                        ["volid"] = $"{d.Storage}:{d.Volume}", ["drivename"] = d.Key, ["size"] = g.SizeOf(d.Key),
                        ["is_unused"] = d.Key.StartsWith("unused", StringComparison.Ordinal) ? 1 : 0,
                        ["is_tpmstate"] = d.Key.StartsWith("tpmstate", StringComparison.Ordinal) ? 1 : 0,
                        ["replicate"] = g.Config[d.Key].Contains("replicate=0", StringComparison.Ordinal) ? 0 : 1
                    };
                    if (g.Snapshots.Count > 0)
                        disk["referenced_in_snapshot"] = g.Snapshots.ToDictionary(s => s.Name, _ => (object?)1);
                    return disk;
                })
                .ToList();

            var localResources = g.Config.Keys.Where(k => k.StartsWith("hostpci", StringComparison.Ordinal) || k.StartsWith("usb", StringComparison.Ordinal))
                .ToList();

            return new Dictionary<string, object?>
            {
                ["running"] = g.Status == "running" ? 1 : 0, ["allowed_nodes"] = allowed, ["not_allowed_nodes"] = notAllowed,
                ["local_disks"] = localDisks, ["local_resources"] = localResources
            };
        }
    }

    internal List<Dictionary<string, object?>> HaResources()
    {
        lock (_Lock)
        {
            return _Ha.Select(h =>
            {
                var item = new Dictionary<string, object?>
                {
                    ["sid"] = h.Sid, ["state"] = h.State, ["comment"] = h.Comment, ["group"] = Options.HaRules ? null : h.Group,
                    ["type"] = h.Sid.StartsWith("ct", StringComparison.Ordinal) ? "ct" : "vm"
                };
                // Like Proxmox: listed only if they are set.
                if (h.MaxRestart is { } restart)
                    item["max_restart"] = restart;
                if (h.MaxRelocate is { } relocate)
                    item["max_relocate"] = relocate;
                if (h.Failback is { } failback)
                    item["failback"] = failback;
                return item;
            }).ToList();
        }
    }

    /// <summary>State of the HA manager (manager_status): each node "online", or "maintenance" if it is in HA maintenance.</summary>
    internal Dictionary<string, object?> HaManagerStatus()
    {
        lock (_Lock)
        {
            return new Dictionary<string, object?>
            {
                ["manager_status"] = new Dictionary<string, object?>
                {
                    ["master_node"] = _Nodes[0].Name,
                    ["node_status"] = _Nodes.ToDictionary(n => n.Name, n => (object?)(_HaMaintenance.Contains(n.Name) ? "maintenance" : "online")),
                    // Services known to the manager (a removed resource leaves it at once in the demo, at the next CRM round in Proxmox).
                    ["service_status"] = _Ha.ToDictionary(h => h.Sid, h => (object?)new Dictionary<string, object?>
                    {
                        ["node"] = _Guests.FirstOrDefault(g => g.Sid == h.Sid)?.Node, ["state"] = h.CrmState ?? h.State, ["uid"] = h.Sid
                    })
                },
                ["lrm_status"] = _Nodes.ToDictionary(n => n.Name, n => (object?)new Dictionary<string, object?>
                {
                    ["state"] = _HaMaintenance.Contains(n.Name) ? "maintenance" : HaActiveOn(n) ? "active" : "wait_for_agent_lock",
                    ["mode"] = _HaMaintenance.Contains(n.Name) ? "maintenance" : "active"
                })
            };
        }
    }

    /// <summary>HA arming state (PVE 9.1): "armed", or "disarmed" after disarm-ha until arm-ha.</summary>
    private string _HaArmedState = "armed";

    /// <summary>Mode of the resources during disarming (freeze or ignore), null: armed.</summary>
    private string? _HaResourceMode;

    /// <summary>POST /cluster/ha/status/disarm-ha and arm-ha (PVE 9.1); older Proxmox: 501 like an unknown method.</summary>
    internal void SetHaArmed(bool armed, string? mode)
    {
        if (!Options.HaFencing)
            throw new FakePveException(501, "Method 'POST /cluster/ha/status/" + (armed ? "arm-ha" : "disarm-ha") + "' not implemented");
        if (!armed && mode is not ("freeze" or "ignore"))
            throw new FakePveException(400, "resource-mode: value '" + mode + "' does not have a value in the enumeration 'freeze, ignore'");
        lock (_Lock)
            (_HaArmedState, _HaResourceMode) = armed ? ("armed", null) : ("disarmed", mode);
    }

    /// <summary>HA arming state, for the tests.</summary>
    public string HaArmedState
    {
        get
        {
            lock (_Lock)
                return _HaArmedState;
        }
    }

    internal List<Dictionary<string, object?>> HaStatus()
    {
        lock (_Lock)
        {
            var list = new List<Dictionary<string, object?>>
            {
                new() { ["id"] = "quorum", ["type"] = "quorum", ["status"] = "OK", ["quorate"] = 1 },
                new() { ["id"] = "master", ["type"] = "master", ["node"] = _Nodes[0].Name, ["status"] = $"{_Nodes[0].Name} (active, {Stamp()})" }
            };
            if (Options.HaFencing)
                list.Add(new Dictionary<string, object?>
                {
                    ["id"] = "fencing", ["type"] = "fencing", ["armed-state"] = _HaArmedState, ["resource_mode"] = _HaResourceMode,
                    ["status"] = _HaArmedState
                });
            // Local agent (LRM) of each node: active if it carries an HA resource requested as started (or still running), idle otherwise, "maintenance mode" for a node in
            // HA maintenance (real format "node (state, date)").
            foreach (var node in _Nodes)
            {
                list.Add(new Dictionary<string, object?>
                {
                    ["id"] = "lrm:" + node.Name, ["type"] = "lrm", ["node"] = node.Name,
                    ["status"] = $"{node.Name} ({(_HaMaintenance.Contains(node.Name) ? "maintenance mode" : HaActiveOn(node) ? "active" : "idle")}, {Stamp()})"
                });
            }

            foreach (var h in _Ha)
            {
                var guest = _Guests.FirstOrDefault(g => g.Sid == h.Sid);
                list.Add(new Dictionary<string, object?>
                {
                    ["id"] = "service:" + h.Sid, ["type"] = "service", ["sid"] = h.Sid, ["node"] = guest?.Node, ["state"] = h.State,
                    ["crm_state"] = h.CrmState ?? (guest?.Status == "running" ? "started" : "stopped"), ["request_state"] = h.State
                });
            }

            return list;
        }
    }

    /// <summary>The local agent works: the node carries an HA resource requested as started, or still running.</summary>
    private bool HaActiveOn(FakeNode node) =>
        _Ha.Any(h => _Guests.FirstOrDefault(g => g.Sid == h.Sid) is { } g && g.Node == node.Name && (h.State != "stopped" || g.Status == "running"));

    /// <summary>No VM under HA any more: the network of a node may change (tests).</summary>
    public void ClearHaForTest()
    {
        lock (_Lock)
            _Ha.Clear();
    }

    private static string Stamp() => DateTime.UtcNow.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture);

    /// <summary>
    ///     Tasks, most recent first; filters of GET /nodes/{node}/tasks (pve-manager Tasks.pm): vmid, typefilter, since and until
    ///     (start, Unix seconds, bounds included), source (archive: finished, the Proxmox default; active: running; all),
    ///     start/limit slice. On a node, the deep history of the presentable demo as well (/cluster/tasks: the recent ones only).
    /// </summary>
    internal List<Dictionary<string, object?>> Tasks(string? node, int? vmId, int limit, string? typeFilter = null, long? since = null, int start = 0,
        long? until = null, string source = "all", string? userFilter = null)
    {
        lock (_Lock)
        {
            Tick();
            var all = node is null || source == "active" ? _Tasks : _Tasks.Concat(_OldTasks);
            return all
                .Where(t => !t.Hidden && (node is null || t.Node == node) && (vmId is null || t.Id == vmId.Value.ToString(CultureInfo.InvariantCulture))
                            && (string.IsNullOrEmpty(typeFilter) || t.Type == typeFilter)
                            && t.User.Contains(userFilter ?? "", StringComparison.Ordinal) && (since is null || t.Start.ToUnixTimeSeconds() >= since)
                            && (until is null || t.Start.ToUnixTimeSeconds() <= until)
                            && (node is null || source == "all" || (source == "active") != t.Finished))
                .OrderByDescending(t => t.Start)
                .Skip(Math.Max(0, start))
                .Take(limit)
                .Select(t =>
                {
                    var entry = new Dictionary<string, object?>
                    {
                        ["upid"] = t.Upid, ["node"] = t.Node, ["type"] = t.Type, ["id"] = t.Id, ["user"] = t.User,
                        ["starttime"] = t.Start.ToUnixTimeSeconds()
                    };
                    if (t.Finished)
                    {
                        entry["endtime"] = t.End.ToUnixTimeSeconds();
                        entry["status"] = t.ExitStatus;
                    }
                    else if (node is not null)
                    {
                        // Like the real /nodes/{n}/tasks (pve-manager Tasks.pm): a running task carries "RUNNING" there and the current time as its end.
                        entry["endtime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        entry["status"] = "RUNNING";
                    }

                    return entry;
                })
                .ToList();
        }
    }

    internal Dictionary<string, object?> TaskStatus(string node, string upid)
    {
        lock (_Lock)
        {
            Tick();
            var t = FindTask(node, upid);
            if (_CopyTasksHidden && t.Type is "qmigrate" or "vzmigrate")
                throw new FakePveException(500, "no such task");
            var status = new Dictionary<string, object?>
            {
                ["upid"] = t.Upid, ["node"] = t.Node, ["type"] = t.Type, ["id"] = t.Id, ["user"] = t.User, ["starttime"] = t.Start.ToUnixTimeSeconds(),
                ["status"] = t.Finished ? "stopped" : "running", ["pid"] = 1234
            };
            if (t.Finished)
                status["exitstatus"] = t.ExitStatus;
            return status;
        }
    }

    /// <summary>GET …/tasks/{upid}/log: <paramref name="limit" /> lines from line <paramref name="start" /> (0: the first one).</summary>
    internal List<Dictionary<string, object?>> TaskLog(string node, string upid, int start, int limit)
    {
        lock (_Lock)
        {
            Tick();
            var t = FindTask(node, upid);
            var lines = new List<string>(t.Log);
            if (!t.Finished)
            {
                var elapsed = DateTimeOffset.UtcNow - t.Start;
                var total = t.End - t.Start;
                var pct = total.TotalMilliseconds <= 0 ? 100 : Math.Min(99, (int)(elapsed / total * 100));
                if (t.Live is { } live)
                    lines.AddRange(live(elapsed, total));
                else
                    lines.Add(ProgressLine(t.Type, pct, elapsed));
            }
            else
                lines.Add("TASK " + t.ExitStatus);

            return FakePveApp.LogPage(lines, start, limit);
        }
    }

    /// <summary>
    ///     Progress line of a running task, in the format Proxmox writes: vzdump backup, restore; "progress N%" for the
    ///     others (migration and disk move write their live log, FakePveState.Progress).
    /// </summary>
    private static string ProgressLine(string type, int pct, TimeSpan elapsed)
    {
        const double totalGib = 32;
        var done = totalGib * pct / 100;
        var seconds = (int)elapsed.TotalSeconds;
        var duration = seconds >= 60 ? $"{seconds / 60}m {seconds % 60}s" : $"{seconds}s";
        return type switch
        {
            "vzdump" => string.Create(CultureInfo.InvariantCulture,
                $"INFO: {pct,3}% ({done:0.0} GiB of {totalGib:0.0} GiB) in {duration}, read: 165.0 MiB/s, write: 98.0 MiB/s"),
            "qmrestore" or "vzrestore" => string.Create(CultureInfo.InvariantCulture,
                $"progress {pct}% (read {(long)(done * 1024 * 1024 * 1024)} bytes, duration {seconds} sec)"),
            _ => $"progress {pct}%"
        };
    }

    internal List<object> Rrd(FakeGuest g, string timeframe)
    {
        if (Options.Showcase)
            return ShowcaseRrd(g, timeframe);
        var step = RrdStep(timeframe);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / step * step;
        var points = new List<object>();
        for (var i = 69; i >= 0; i--)
        {
            var time = now - i * step;
            var wave = 0.5 + 0.5 * Math.Sin((time / (double)step + g.VmId) / 6.0);
            var running = g.Status != "stopped";
            points.Add(new Dictionary<string, object?>
            {
                ["time"] = time, ["cpu"] = running ? Math.Round(0.03 + CpuOf(g) * wave, 4) : 0, ["maxcpu"] = g.Cores,
                ["mem"] = running ? g.Mem * (0.85 + 0.15 * wave) : 0, ["maxmem"] = g.MaxMem, ["netin"] = running ? 20000 + 80000 * wave : 0,
                ["netout"] = running ? 10000 + 40000 * wave : 0, ["diskread"] = running ? 400000 + 1600000 * wave : 0,
                ["diskwrite"] = running ? 150000 + 600000 * (1 - wave) : 0
            });
        }

        return points;
    }

    internal List<Dictionary<string, object?>> AptUpdates(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            // Updated through the console (FakePveState.Maintenance): nothing pending any more.
            if (IsUpgraded(node))
                return [];
            var index = _Nodes.FindIndex(n => n.Name == node);
            if (Options.LiveDemo)
                return Left(LiveDemoUpdates(index));
            var list = new List<Dictionary<string, object?>>
            {
                Package("pve-manager", "9.0.10", "9.0.11", "Proxmox Virtual Environment Management Tools"),
                Package("libpve-common-perl", "9.0.6", "9.0.7", "Proxmox Project's Common Perl Code")
            };
            // The first node has a new kernel (reboot needed), the last one is up to date.
            if (index == 0)
                list.Add(Package("proxmox-kernel-6.14.11-2-pve-signed", "", "6.14.11-2", "Proxmox Kernel Image (signed)"));
            if (Options.Seed == 1 && index == 0 && !_CephUpgraded.Contains(node))
                list.Add(Package("ceph-common", "19.2.2-pve1", "19.2.3-pve1", "common utilities to mount and interact with a ceph storage cluster"));
            // Updates report of the demo: a security fix (trixie-security repository) on the second Paris node, many
            // Debian packages on the first node of the clients.
            if (Options.Seed == 1 && index == 1 && _Nodes.Count > 2)
                list.Add(Package("openssl", "3.5.1-1", "3.5.1-1+deb13u1", "Secure Sockets Layer toolkit - cryptographic utility", "trixie-security"));
            if (Options.Seed == 3 && index == 0)
            {
                foreach (var name in new[] { "bash", "curl", "libc6", "libcurl4t64", "libsystemd0", "libudev1", "systemd", "systemd-sysv", "tzdata", "udev" })
                    list.Add(Package(name, "1.0-1", "1.0-2", $"{name} (Debian)", "Debian"));
            }

            return index == _Nodes.Count - 1 && _Nodes.Count > 1 ? [] : Left(list);
        }

        // Without the packages updated alone ("upgrade-only").
        List<Dictionary<string, object?>> Left(List<Dictionary<string, object?>> updates) => [.. updates.Where(p => !_UpdatedAlone.Contains((node, (string)p["Package"]!)))];

        static Dictionary<string, object?> Package(string name, string old, string version, string title, string origin = "Proxmox") =>
            new() { ["Package"] = name, ["OldVersion"] = old, ["Version"] = version, ["Title"] = title, ["Origin"] = origin, ["Priority"] = "optional" };
    }

    internal Dictionary<string, object?> NodeStatus(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            TickNodes();
            var fake = _Nodes.First(n => n.Name == node);
            // Node shut down (reboot in progress): the request relayed by another node fails, like Proxmox (595).
            if (!fake.Online)
                throw new FakePveException(595, $"Connection refused (node '{node}' is offline)");
            var kernel = RunningKernel(node);
            var version = kernel.Replace("-pve", "", StringComparison.Ordinal);
            var status = new Dictionary<string, object?>
            {
                ["pveversion"] = $"pve-manager/{PveReleaseOf(node)}/deadbeef",
                ["kversion"] = $"Linux {kernel} #1 SMP PREEMPT_DYNAMIC PMX {version} x86_64",
                ["current-kernel"] = new Dictionary<string, object?> { ["release"] = kernel, ["sysname"] = "Linux" },
                ["uptime"] = (long)(DateTimeOffset.UtcNow - fake.StartedAt).TotalSeconds
            };
            AddStatusDetails(node, status);
            return status;
        }
    }

    internal List<Dictionary<string, object?>> Certificates(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            // Expiry, fingerprint, ACME and renewals: FakePveState.Certificats.
            return CertificateList(node);
        }
    }

    internal string AptRefresh(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed($"/nodes/{node}", "Sys.Modify");
            return NewTask(node, "aptupdate", "", () => { }, "starting apt-get update");
        }
    }

    // ------------------------------------------------------------------ ecriture

    internal string Power(FakeGuest g, string action, int timeoutSeconds, bool overruleShutdown = false, bool forceStop = false)
    {
        lock (_Lock)
        {
            var id = $"VM {g.VmId}";
            // Like the real one: a VM under HA refuses the option (400, "Parameter verification failed.", errors { overrule-shutdown : Not applicable for
            // HA resources }); stopping it under HA goes through the HA manager, without the option.
            if (action == "stop" && overruleShutdown && _Ha.Any(h => h.Sid == g.Sid))
            {
                throw new FakePveException(400, "Parameter verification failed.",
                    new Dictionary<string, string> { ["overrule-shutdown"] = "Not applicable for HA resources" });
            }

            // Like Proxmox 8.1: "overrule-shutdown" interrupts the clean shutdown in progress before the forced stop.
            if (action == "stop" && overruleShutdown)
            {
                var vmid = g.VmId.ToString(CultureInfo.InvariantCulture);
                foreach (var running in _Tasks.Where(t => !t.Finished && t.Id == vmid && t.Type is "qmshutdown" or "vzshutdown").ToList())
                {
                    running.Finished = true;
                    running.End = DateTimeOffset.UtcNow;
                    running.ExitStatus = "interrupted by signal";
                }
            }
            switch (action)
            {
                case "start" when g.Status != "stopped":
                    throw new FakePveException(500, $"{id} already running");
                case "shutdown" or "stop" or "reboot" or "reset" or "suspend" when g.Status == "stopped":
                    throw new FakePveException(500, $"{id} not running");
                case "resume" when g.Status != "paused":
                    throw new FakePveException(500, $"{id} is not paused");
                case "start" or "shutdown" or "stop" or "reboot" or "reset" or "suspend" or "resume":
                    break;
                default:
                    throw new FakePveException(501, $"Method 'POST /nodes/{g.Node}/{g.Type}/{g.VmId}/status/{action}' not implemented");
            }

            var prefix = g.Type == "lxc" ? "vz" : "qm";
            // VM under HA: its requested state follows (started / stopped), the local HA agent goes idle without a started service.
            var ha = _Ha.FirstOrDefault(h => h.Sid == g.Sid);
            var effect = action switch
            {
                "resume" => () =>
                {
                    Start(g);
                    ha?.State = "started";
                },
                "shutdown" or "stop" => () =>
                {
                    // Tests: shutdown that fails as on Proxmox (the VM system does not respond), the VM is still running.
                    // forceStop: the OS did not respond in time, Proxmox then forcibly powers the machine off, the task succeeds.
                    if (PowerFails(g.VmId, action) && !(action == "shutdown" && forceStop))
                        throw new FakePveException(500, "VM quit/powerdown failed - got timeout");
                    g.Status = "stopped";
                    ha?.State = "stopped";
                },
                // Like Proxmox: reboot = shutdown then start, pending changes apply; reset does not.
                "start" => () =>
                {
                    if (StartTaskFailures.Contains(g.VmId))
                        throw new FakePveException(500, "start failed: QEMU exited with code 1");
                    ApplyPending(g);
                    if (!StartStaysOff.Contains(g.VmId))
                        Start(g);
                    ha?.State = "started";
                },
                "reboot" => () =>
                {
                    ApplyPending(g);
                    // Like Proxmox: qmreboot ends at the stop, the separate start that follows may fail; the VM then stays off.
                    if (RebootStaysOff.Contains(g.VmId) || StartTaskFailures.Contains(g.VmId))
                        g.Status = "stopped";
                    else
                        Start(g);
                },
                "reset" => () => Start(g),
                _ => (Action)(() => g.Status = "paused")
            };
            // Like Proxmox: check_lock runs in the worker (qmstart, qmstop…): the call returns a UPID, the task fails "VM is locked (backup)".
            var work = effect;
            effect = () =>
            {
                EnsureNotLocked(g);
                if (action == "reboot" && RebootTaskFailures.Contains(g.VmId))
                    throw new FakePveException(500, "reboot failed");
                work();
            };
            var log = action == "shutdown" ? $"shutdown (timeout {timeoutSeconds}s{(forceStop ? ", forceStop" : "")})" : $"{action} {g.Type} {g.VmId}";
            var taskId = g.VmId.ToString(CultureInfo.InvariantCulture);
            if (ha is not null && Options.HaStopAfter is { } after && action is "shutdown" or "stop")
            {
                // Like Proxmox: "ha-manager crm-command stop" (short "hastop" task); the local agent stops the VM afterwards.
                // Picked up by the local agent at the next cycle (HaPickupDelay): in the meantime, no task holds the VM, which is still running.
                return NewTask(g.Node, "hastop", taskId, () =>
                {
                    ha.State = "stopped";
                    void Lrm() => NewTask(g.Node, prefix + action, taskId, () => g.Status = "stopped", log, after);
                    if (Options.HaPickupDelay is { } pickup)
                    {
                        var wait = NewTask(g.Node, "lrm-pickup", taskId, Lrm, "", pickup);
                        _Tasks.First(t => t.Upid == wait).Hidden = true;
                    }
                    else
                        Lrm();
                }, $"Requesting HA stop for VM {g.VmId}", Options.TaskDuration / 3);
            }

            return NewTask(g.Node, prefix + action, taskId, effect, log, action == "shutdown" ? Options.ShutdownTakes : null);
        }
    }

    /// <summary>
    ///     PUT …/config: values set, <c>delete</c> keys removed. A cloud-init drive ("storage:cloudinit") or a cloud-init
    ///     setting (ci…, ipconfigN) requires VM.Config.Cloudinit, like Proxmox: refused (403) without changing anything.
    /// </summary>
    internal void SetConfig(FakeGuest g, IReadOnlyDictionary<string, string> values)
    {
        lock (_Lock)
        {
            // Like Proxmox: check_lock first (synchronous refusal), then schema: an unknown key is a 400 with "errors".
            EnsureNotLocked(g);
            var unknown = values.Keys.Where(k => !ConfigKeyKnown(g.Type, k)).ToList();
            if (unknown.Count > 0)
                throw new FakePveException(400, "Parameter verification failed.",
                    unknown.ToDictionary(k => k, _ => "property is not defined in schema and the schema does not allow additional properties", StringComparer.Ordinal));
            if (values.Any(v => v.Value.EndsWith(":cloudinit", StringComparison.Ordinal) || v.Key.StartsWith("ci", StringComparison.Ordinal)
                                || v.Key.StartsWith("ipconfig", StringComparison.Ordinal)))
                EnsureAllowed(string.Create(CultureInfo.InvariantCulture, $"/vms/{g.VmId}"), "VM.Config.Cloudinit");
            // Like Proxmox: a changed cloud-init setting stays pending until the image is regenerated (or at start).
            g.CloudInitImage ??= CloudInitSettings(g);
            // Like Proxmox (assert_if_modified): lines built from another version of the file are refused.
            if (values.GetValueOrDefault("digest") is { Length: > 0 } expected && !string.Equals(expected, ConfigDigest(g), StringComparison.Ordinal))
                throw new FakePveException(500, "detected modified configuration - file changed by other user? Try again.");
            // Like Proxmox: a disk of a protected VM is neither detached nor destroyed, and nothing of the request is written.
            if (g.Config.GetValueOrDefault("protection") == "1" && values.GetValueOrDefault("delete") is { } gone
                && gone.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(k => VolumeKeyRegex().IsMatch(k)))
                throw new FakePveException(500, $"can't remove drive from VM {g.VmId} - protection mode enabled");
            foreach (var (key, value) in values)
            {
                if (key == "delete")
                {
                    foreach (var removed in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        // Like Proxmox: removing a disk (other than a CD drive) detaches it, its volume becomes unusedN; removing unusedN destroys it.
                        if (g.Config.TryGetValue(removed, out var detached) && VolumeKeyRegex().IsMatch(removed) && !detached.Contains("media=cdrom", StringComparison.Ordinal))
                        {
                            var free = Enumerable.Range(0, 256).First(i => !g.Config.ContainsKey($"unused{i}"));
                            g.Config[$"unused{free}"] = detached.Split(',')[0];
                        }
                        // Like Proxmox (is_volume_in_use): an unusedN still referenced by a snapshot leaves the configuration without being destroyed.
                        else if (removed.StartsWith("unused", StringComparison.Ordinal) && g.Snapshots.Count > 0 && g.Config.TryGetValue(removed, out var held))
                            g.SnapshotHeldVolumes.Add(held.Split(',')[0]);

                        g.Config.Remove(removed);
                    }

                    continue;
                }

                if (key == "digest")
                    continue;
                // Like Proxmox: "revert" cancels the pending changes of the given keys, the current value stays.
                if (key == "revert")
                {
                    foreach (var reverted in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        g.Pending.Remove(reverted);
                    continue;
                }

                // Like Proxmox: link_down of a network card is a boolean (0 or 1), otherwise 400 "invalid format".
                if (key.StartsWith("net", StringComparison.Ordinal) && key.Length > 3 && char.IsAsciiDigit(key[3])
                    && value.Split(',').FirstOrDefault(p => p.StartsWith("link_down=", StringComparison.Ordinal)) is { } linkDown && linkDown["link_down=".Length..] is not ("0" or "1"))
                    throw FakePveException.Param($"{key}", $"invalid format - value '{linkDown["link_down=".Length..]}' is not a valid boolean");
                // Like Proxmox: on a running VM, what cannot be hotplugged (vCPU and RAM without hotplug, CPU type, machine…)
                // waits for the next shutdown then start.
                if (ColdOnly(g, key) || DiskNeedsRestart(g, key, value))
                {
                    // Like Proxmox: the volume of a new mount point is created right away, the line waits for the reboot.
                    g.Pending[key] = g.Type == "lxc" && key.StartsWith("mp", StringComparison.Ordinal) ? NewVolume(g, key, value) : value;
                    continue;
                }

                g.Pending.Remove(key);
                // Like Proxmox: an unused volume given to a new slot leaves its unusedN key (it is no longer "unused").
                if (VolumeKeyRegex().IsMatch(key) && !value.Contains("media=cdrom", StringComparison.Ordinal) && !g.Config.ContainsKey(key))
                {
                    var volume = value.Split(',')[0];
                    foreach (var unused in g.Config.Where(c => c.Key.StartsWith("unused", StringComparison.Ordinal) && c.Value.Split(',')[0] == volume).Select(c => c.Key).ToList())
                        g.Config.Remove(unused);
                }

                // Like Proxmox: a new network card given without a MAC address ("virtio,bridge=…") receives a random one.
                var wanted = g.Type == "qemu" && NetKeyRegex().IsMatch(key) ? WithMac(value, g.VmId, key) : value;
                g.Config[key] = wanted.Contains("media=cdrom", StringComparison.Ordinal) ? Cdrom(g.Node, wanted) : NewVolume(g, key, wanted);
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex _QemuConfigKeys = new(
        "^(acpi|affinity|agent|amd-sev|arch|args|audio0|autostart|balloon|bios|boot|bootdisk|cdrom|cicustom|cipassword|citype|ciupgrade|ciuser|cores|cpu|cpulimit|cpuunits|"
        + "description|efidisk0|force|freeze|hookscript|hotplug|hugepages|ivshmem|keephugepages|keyboard|kvm|localtime|lock|machine|memory|meta|migrate_downtime|migrate_speed|"
        + "name|nameserver|numa|onboot|ostype|protection|reboot|rng0|scsihw|searchdomain|shares|skiplock|smbios1|smp|sockets|spice_enhancements|sshkeys|startdate|startup|"
        + "tablet|tags|tdf|template|tpmstate0|vcpus|vga|vmgenid|vmstatestorage|watchdog|delete|digest|revert|background_delay|node|vmid|"
        + "(hostpci|ide|ipconfig|net|numa|parallel|sata|scsi|serial|unused|usb|virtio|virtiofs)[0-9]+)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex _LxcConfigKeys = new(
        "^(arch|cmode|console|cores|cpulimit|cpuunits|debug|description|entrypoint|env|features|force|hookscript|hostname|lock|memory|nameserver|onboot|ostype|protection|rootfs|"
        + "searchdomain|skiplock|startup|swap|tags|template|timezone|tty|unprivileged|delete|digest|revert|node|vmid|(dev|mp|net|unused)[0-9]+)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Configuration keys of the real schema (qemu-server / pve-container); any other is refused like Proxmox.</summary>
    private static bool ConfigKeyKnown(string type, string key) => (type == "lxc" ? _LxcConfigKeys : _QemuConfigKeys).IsMatch(key);

    private static readonly string[] _RestartOptions = ["cache", "iothread", "aio"];

    /// <summary>
    ///     Existing disk of a running VM whose cache, IO thread or IO mode changes: like Proxmox, it waits for the next
    ///     start (discard, SSD and backup apply right away).
    /// </summary>
    private static bool DiskNeedsRestart(FakeGuest g, string key, string value)
    {
        if (g is not { Type: "qemu", Status: "running" } || !VolumeKeyRegex().IsMatch(key) || !g.Config.TryGetValue(key, out var current))
            return false;

        static string Option(string line, string name) => line.Split(',').Skip(1).FirstOrDefault(p => p.StartsWith(name + "=", StringComparison.Ordinal)) ?? "";
        return _RestartOptions.Any(name => Option(current, name) != Option(value, name));
    }

    /// <summary>
    ///     Setting of a running VM that does not apply live: cores and sockets always (like Proxmox, "cpu" in hotplug only
    ///     plugs the active vCPUs), vCPU without "cpu" in hotplug, RAM without "memory" or without NUMA (Proxmox: "network,disk,usb"
    ///     by default), CPU type, machine, BIOS, NUMA, QEMU agent (absent from the qemu-server hotplug: ticking or unticking
    ///     the agent waits for the next start). A container changes everything live.
    /// </summary>
    private static bool ColdOnly(FakeGuest g, string key)
    {
        // Running container: features, console and mount points wait for the next start (the rest is changed live).
        if (g is { Type: "lxc", Status: "running" })
            return key is "features" or "cmode" || key.StartsWith("mp", StringComparison.Ordinal);
        if (g is not { Type: "qemu", Status: "running" })
            return false;
        var hotplug = (g.Config.GetValueOrDefault("hotplug") ?? "network,disk,usb").Split(',', StringSplitOptions.TrimEntries);
        return key switch
        {
            "vcpus" => !hotplug.Contains("cpu"),
            "memory" => !hotplug.Contains("memory") || g.Config.GetValueOrDefault("numa") != "1",
            "cores" or "sockets" or "cpu" or "machine" or "bios" or "numa" or "agent" => true,
            _ => false
        };
    }

    /// <summary>
    ///     New disk ("storage:size[,options]" on scsiN, virtioN, sataN): volume created like Proxmox, at the first free number
    ///     ("storage:vm-101-disk-2,size=20G,options"); any other value is kept as is.
    /// </summary>
    private static string NewVolume(FakeGuest g, string key, string value)
    {
        var bus = new string(key.TakeWhile(char.IsLetter).ToArray());
        var parts = value.Split(',', 2);
        var target = parts[0].Split(':');
        if (bus is not ("scsi" or "virtio" or "sata" or "mp") || target.Length != 2 || !int.TryParse(target[1], CultureInfo.InvariantCulture, out var gb))
            return value;
        var used = g.Config.Values.Where(v => v.Contains($"vm-{g.VmId}-disk-", StringComparison.Ordinal)).ToList();
        var index = 0;
        while (used.Any(v => v.Contains(string.Create(CultureInfo.InvariantCulture, $"vm-{g.VmId}-disk-{index},"), StringComparison.Ordinal)
                             || v.EndsWith(string.Create(CultureInfo.InvariantCulture, $"vm-{g.VmId}-disk-{index}"), StringComparison.Ordinal)))
            index++;
        return string.Create(CultureInfo.InvariantCulture, $"{target[0]}:vm-{g.VmId}-disk-{index},size={gb}G{(parts.Length > 1 ? "," + parts[1] : "")}");
    }

    /// <summary>
    ///     Cumulative counters of a running VM, in the Proxmox format: "nics" per node tap (tap{vmid}i{n} for each net{n},
    ///     bytes received / sent) and "blockstat" per disk (operations and bytes read / written, cumulative times). They rise since the
    ///     VM started at a pace specific to each one, which undulates (never a negative rate): two reads give a plausible rate.
    /// </summary>
    private static void AddLiveCounters(FakeGuest g, Dictionary<string, object?> status, double? roleIops)
    {
        var seconds = Math.Max(1, (DateTimeOffset.UtcNow - g.StartedAt).TotalSeconds);

        long Counter(double rate, double phase)
        {
            // Integral of rate × (1 + 0.6 sin): increasing, rate between 0.4 and 1.6 times the base pace.
            const double w = 2 * Math.PI / 90;
            return (long)(rate * seconds + 0.6 * rate * (Math.Cos(phase) - Math.Cos(w * seconds + phase)) / w);
        }

        var nics = new Dictionary<string, object?>();
        foreach (var key in g.Config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var index = int.TryParse(key[3..], CultureInfo.InvariantCulture, out var n) ? n : 0;
            var rate = 15_000 + g.VmId % 9 * 25_000 + index * 5_000;
            nics[string.Create(CultureInfo.InvariantCulture, $"tap{g.VmId}i{index}")] = new Dictionary<string, object?>
            {
                ["netin"] = Counter(rate, index), ["netout"] = Counter(rate * 0.4, index + 1)
            };
        }

        var blockstat = new Dictionary<string, object?>();
        foreach (var (key, i) in g.Disks().Select((d, i) => (d.Key, i)).Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal)))
        {
            // Presentable demo: IOPS according to the VM role (SQL database high, web server low), less on the following disks.
            var iops = key.StartsWith("efidisk", StringComparison.Ordinal) || key.StartsWith("tpmstate", StringComparison.Ordinal) ? 0.01
                : roleIops is { } role ? role * 0.62 * (1 - 0.4 * Math.Min(i, 2))
                : 20 + g.VmId % 7 * 15 - i * 5;
            var reads = Counter(Math.Max(0.01, iops), i);
            var writes = Counter(Math.Max(0.01, iops * 0.6), i + 2);
            blockstat[key] = new Dictionary<string, object?>
            {
                ["rd_operations"] = reads, ["wr_operations"] = writes, ["rd_bytes"] = reads * 16_384, ["wr_bytes"] = writes * 8_192,
                ["flush_operations"] = writes / 10, ["rd_total_time_ns"] = reads * 250_000, ["wr_total_time_ns"] = writes * 400_000,
                ["rd_merged"] = 0, ["wr_merged"] = 0, ["idle_time_ns"] = 1_500_000, ["failed_rd_operations"] = 0, ["failed_wr_operations"] = 0
            };
        }

        status["nics"] = nics;
        status["blockstat"] = blockstat;
        status["netin"] = nics.Values.OfType<Dictionary<string, object?>>().Sum(n => (long)n["netin"]!);
        status["netout"] = nics.Values.OfType<Dictionary<string, object?>>().Sum(n => (long)n["netout"]!);
    }

    /// <summary>
    ///     Demo public address (documentation range 203.0.113.0/24) set on VM 100 ("prod"), seen by the agent in addition
    ///     to its private address: the IP card of its page shows both.
    /// </summary>
    private static string? FakePublicIp(FakeGuest g) => g is { VmId: 100, Type: "qemu" } ? "203.0.113.10" : null;

    /// <summary>
    ///     Stable demo address: the cloud-init one (ipconfig0) if it is fixed; clients, on the network of their VLAN
    ///     (SiteNet(3, vlan).{10 + vmid % 100}, hence the network of their VNet without a subnet); otherwise 172.21.{vmid % 200}.{vmid % 250 + 2}.
    /// </summary>
    private string FakeIp(FakeGuest g) =>
        g.Config.GetValueOrDefault("ipconfig0") is { } cloudInit && cloudInit.Split(',').FirstOrDefault(o => o.StartsWith("ip=", StringComparison.Ordinal)) is { } ip
                                                                && !ip.Equals("ip=dhcp", StringComparison.Ordinal)
            ? ip[3..].Split('/')[0]
            : Options.Seed == MetzSeed && MetzVlan(g) is { } vlan
                ? string.Create(CultureInfo.InvariantCulture, $"{SiteNet(MetzSeed, vlan)}.{10 + g.VmId % 100}")
                : string.Create(CultureInfo.InvariantCulture, $"172.21.{g.VmId % 200}.{g.VmId % 250 + 2}");

    /// <summary>
    ///     VLAN of the net0 card of a client VM: tag=..., otherwise that of the SDN VNet it is plugged into (bridge=v201, VM created by
    ///     "New VM…"); null without a VLAN.
    /// </summary>
    private int? MetzVlan(FakeGuest g)
    {
        var parts = (g.Config.GetValueOrDefault("net0") ?? "").Split(',');
        int? vlan = parts.FirstOrDefault(p => p.StartsWith("tag=", StringComparison.Ordinal)) is { } tag
                    && int.TryParse(tag[4..], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : parts.FirstOrDefault(p => p.StartsWith("bridge=", StringComparison.Ordinal)) is { } bridge && !bridge.StartsWith("bridge=vmbr", StringComparison.Ordinal)
                ? SdnVnets().FirstOrDefault(v => Equals(v["vnet"], bridge[7..]))?["tag"] as int?
                : null;
        return vlan is > 0 and < 256 ? vlan : null;
    }

    /// <summary>GET .../agent/network-get-interfaces: 500 error if the VM is stopped or without an agent, like Proxmox.</summary>
    internal Dictionary<string, object?> AgentInterfaces(FakeGuest g)
    {
        lock (_Lock)
        {
            // Like Proxmox: "VM 100 is not running" if it is stopped, "QEMU guest agent is not running" if the agent does not answer.
            if (g.Status != "running")
                throw new FakePveException(500, $"VM {g.VmId} is not running");
            if (!AgentOn(g))
                throw new FakePveException(500, "QEMU guest agent is not running");
            // Demo, clients: the agent of acme's web server no longer answers (running VM without an address: "problem" VLAN of the Network report).
            if (Options.Seed == 3 && g.Name == "acme-web-01")
                throw new FakePveException(500, "QEMU guest agent is not running");
            return new Dictionary<string, object?>
            {
                ["result"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["name"] = "lo", ["ip-addresses"] = new object[] { new Dictionary<string, object?> { ["ip-address"] = "127.0.0.1", ["prefix"] = 8 } }
                    },
                    new Dictionary<string, object?>
                    {
                        ["name"] = "eth0", ["hardware-address"] = "bc:24:11:00:00:01",
                        ["ip-addresses"] = new[]
                        {
                            new Dictionary<string, object?> { ["ip-address"] = FakeIp(g), ["ip-address-type"] = "ipv4", ["prefix"] = 24 },
                            FakePublicIp(g) is { } publicIp
                                ? new Dictionary<string, object?> { ["ip-address"] = publicIp, ["ip-address-type"] = "ipv4", ["prefix"] = 28 }
                                : null,
                            new Dictionary<string, object?> { ["ip-address"] = "fe80::be24:11ff:fe00:1", ["ip-address-type"] = "ipv6", ["prefix"] = 64 }
                        }.OfType<Dictionary<string, object?>>().ToArray()
                    }
                }
            };
        }
    }

    /// <summary>GET /nodes/{node}/lxc/{vmid}/interfaces, in the Proxmox VE 9 format (inet / inet6, and "ip-addresses" with the prefix as text).</summary>
    internal List<Dictionary<string, object?>> LxcInterfaces(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g.Status != "running")
                throw new FakePveException(500, $"CT {g.VmId} not running");
            var ip = FakeIp(g);
            return
            [
                new()
                {
                    ["name"] = "lo", ["hwaddr"] = "00:00:00:00:00:00", ["hardware-address"] = "00:00:00:00:00:00", ["inet"] = "127.0.0.1/8", ["inet6"] = "::1/128",
                    ["ip-addresses"] = new[] { Address("inet", "127.0.0.1", "8"), Address("inet6", "::1", "128") }
                },
                new()
                {
                    ["name"] = "eth0", ["hwaddr"] = "bc:24:11:00:00:02", ["hardware-address"] = "bc:24:11:00:00:02", ["inet"] = ip + "/24",
                    ["ip-addresses"] = new[] { Address("inet", ip, "24") }
                }
            ];
        }

        static Dictionary<string, object?> Address(string type, string address, string prefix) =>
            new() { ["ip-address-type"] = type, ["ip-address"] = address, ["prefix"] = prefix };
    }

    /// <summary>
    ///     GET /cluster/nextid: first free VMID from 100 (string, like Proxmox); with <paramref name="vmid" />, this number if it is
    ///     free, otherwise 400 "VM N already exists" (like Proxmox).
    /// </summary>
    internal string NextId(int? vmid = null)
    {
        lock (_Lock)
        {
            var used = _Guests.Select(g => g.VmId).ToHashSet();
            if (vmid is { } wanted)
            {
                return used.Contains(wanted)
                    ? throw FakePveException.Param("vmid", $"VM {wanted} already exists")
                    : wanted.ToString(CultureInfo.InvariantCulture);
            }

            var id = 100;
            while (used.Contains(id))
                id++;
            return id.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    ///     POST .../clone: the VM appears at once, locked "clone", and unlocks at the end of the task; disks renamed
    ///     (linked clone: template base / VM disk). <paramref name="pool" /> must exist; <paramref name="target" /> (other node)
    ///     requires, like Proxmox, that the template disks be on a shared storage. <paramref name="storage" /> (full clone
    ///     only): the disks are copied to this storage, which must exist on the clone's node, accept VM disks and, on a
    ///     node other than the template's, be shared.
    /// </summary>
    internal string Clone(FakeGuest template, int newId, string? name, bool full, string? pool = null, string? target = null, string? storage = null)
    {
        lock (_Lock)
        {
            // Like Proxmox: a VM that is not a template can be cloned, but only as a full clone.
            if (!template.Template && !full)
                throw new FakePveException(500, "Linked clone feature is not supported for drive 'scsi0'");
            // Like Proxmox (check_lock before starting the task): a template locked by a backup cannot be cloned.
            if (template.Lock is not null)
                throw new FakePveException(500, $"VM {template.VmId} is locked ({template.Lock})");
            // Number taken by another submission between the number check and the clone (race between two tabs): Proxmox refuses at clone time.
            if (CloneRaceIds.Remove(newId) || _Guests.Any(g => g.VmId == newId))
                throw new FakePveException(500, $"unable to create VM {newId}: config file already exists");
            if (!string.IsNullOrEmpty(pool) && _Pools.All(p => p.Id != pool))
                throw new FakePveException(500, $"pool '{pool}' does not exist");
            var node = template.Node;
            if (!string.IsNullOrEmpty(target) && target != template.Node)
            {
                var targetNode = _Nodes.FirstOrDefault(n => n.Name == target) ?? throw new FakePveException(400, $"target: no such cluster node '{target}'");
                if (!targetNode.Online)
                    throw new FakePveException(500, $"target node '{target}' is not online");
                if (template.Disks().Any(d => !_Storages.First(s => s.Id == d.Storage).Shared))
                    throw new FakePveException(500, $"can't clone to node '{target}' (VM uses local storage)");
                node = target;
            }

            if (!string.IsNullOrEmpty(storage) && !full)
                throw FakePveException.Param("storage", "option is only allowed for full clones");
            if (!string.IsNullOrEmpty(storage))
            {
                var store = _Storages.FirstOrDefault(s => s.Id == storage) ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
                if (!store.IsOn(node))
                    throw new FakePveException(500, $"storage '{storage}' is not available on node '{node}'");
                if (!store.Accepts("images"))
                    throw new FakePveException(500, $"storage '{storage}' does not support vm images");
                // Like Proxmox: towards a node other than the template's, only a shared storage is accepted.
                if (node != template.Node && !store.Shared)
                    throw new FakePveException(500, $"can't clone to non-shared storage '{storage}'");
            }

            var clone = new FakeGuest { VmId = newId, Type = "qemu", Node = node, Status = "stopped", Lock = "clone", Pool = string.IsNullOrEmpty(pool) ? null : pool };
            var disks = template.Disks().Select(d => d.Key)
                .Concat(template.Config.Where(kv => kv.Value.Contains("-cloudinit", StringComparison.Ordinal)).Select(kv => kv.Key))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var (key, value) in template.Config.Where(kv => kv.Key != "template"))
            {
                var copied = value
                    .Replace($"base-{template.VmId}-disk-", full ? $"vm-{newId}-disk-" : $"base-{template.VmId}-disk-0/vm-{newId}-disk-", StringComparison.Ordinal)
                    .Replace($"vm-{template.VmId}-disk-", $"vm-{newId}-disk-", StringComparison.Ordinal)
                    .Replace($"vm-{template.VmId}-cloudinit", $"vm-{newId}-cloudinit", StringComparison.Ordinal);
                // Full clone to a storage: each disk (cloud-init included) is copied there.
                if (!string.IsNullOrEmpty(storage) && disks.Contains(key) && copied.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon)
                    copied = storage + copied[colon..];
                clone.Config[key] = copied;
            }

            clone.Config["name"] = name ?? $"Copy-of-VM-{template.Name}";
            // Same system as the source (its ISO, image, template, otherwise its number); new if it comes from a cloud-init template.
            clone.LinuxSystem = template.LinuxSystem ?? FakeSoftware.LinuxOsFrom($"{template.Config.GetValueOrDefault("description")} {template.Name}")
                                ?? FakeSoftware.LinuxOs(template.VmId);
            clone.Fresh = template.Fresh || template.Config.GetValueOrDefault("description")?.Contains("wilco-modele=", StringComparison.Ordinal) == true
                          || template.Name.EndsWith("-cloud", StringComparison.Ordinal);
            _Guests.Add(clone);
            return NewTask(template.Node, "qmclone", template.VmId.ToString(CultureInfo.InvariantCulture), () => clone.Lock = null,
                $"create {(full ? "full" : "linked")} clone of drive scsi0 → VM {newId}");
        }
    }

    /// <summary>DELETE /nodes/{node}/qemu/{vmid}: the VM must be stopped and without a lock.</summary>
    internal string Destroy(FakeGuest g)
    {
        lock (_Lock)
        {
            if (g.Status != "stopped")
                throw new FakePveException(500, $"VM {g.VmId} is running - destroy failed");
            // Like Proxmox: check_lock first, synchronous refusal (VM being backed up, cloned, migrated).
            EnsureNotLocked(g);
            // Like Proxmox: a protected VM (protection: 1) cannot be deleted.
            if (g.Config.GetValueOrDefault("protection") == "1")
                throw new FakePveException(500, $"can't remove VM {g.VmId} - protection mode enabled");
            if (g.Template && _Guests.Any(c => c.Config.Values.Any(v => v.Contains($"base-{g.VmId}-disk-0/", StringComparison.Ordinal))))
                throw new FakePveException(500, $"base volume of VM {g.VmId} is still in use by linked clones");
            return NewTask(g.Node, "qmdestroy", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                if (DestroyTaskFailures.Contains(g.VmId))
                    throw new FakePveException(500, "rbd error: listing images failed");
                _Guests.Remove(g);
                _Ha.RemoveAll(h => h.Sid == g.Sid);
            }, $"destroy VM {g.VmId}");
        }
    }

    /// <summary>PUT .../resize (disk, size=+NG or final size): task that rewrites size= in the disk line; a smaller size is refused.</summary>
    internal string Resize(FakeGuest g, string? disk, string? size)
    {
        lock (_Lock)
        {
            if (disk is null || !g.Config.TryGetValue(disk, out var line))
                throw new FakePveException(500, $"disk '{disk}' does not exist");
            if (size is null || !size.EndsWith('G') || !int.TryParse(size.TrimStart('+')[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var addGb))
                throw new FakePveException(400, "size: value does not match the regex pattern");

            var parts = line.Split(',').ToList();
            var index = parts.FindIndex(p => p.StartsWith("size=", StringComparison.Ordinal));
            var current = index >= 0 ? SizeGb(parts[index][5..]) : 0;
            if (!size.StartsWith('+'))
                addGb -= (int)current;
            if (addGb < 0)
                throw new FakePveException(500, "shrinking disks is not supported");
            var updated = "size=" + (current + addGb).ToString(CultureInfo.InvariantCulture) + "G";
            return NewTask(g.Node, g.Type == "lxc" ? "resize" : "qmresize", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                if (index >= 0)
                    parts[index] = updated;
                else
                    parts.Add(updated);
                g.Config[disk] = string.Join(',', parts);
            }, $"resize {disk} {size}");
        }

        static long SizeGb(string text)
        {
            var unit = text[^1];
            var value = double.Parse(char.IsDigit(unit) ? text : text[..^1], CultureInfo.InvariantCulture);
            return (long)Math.Ceiling(unit switch { 'T' => value * 1024, 'M' => value / 1024, 'K' => value / 1024 / 1024, _ => value });
        }
    }

    /// <summary>
    ///     Like Proxmox (GET …/feature?feature=snapshot): a template, or a disk or mount point that is not a storage volume
    ///     (bind mount "/srv/data,mp=/data", passed-through disk "/dev/sdb"), has no snapshot.
    /// </summary>
    internal static bool CanSnapshot(FakeGuest g) => !g.Template && !g.Config.Any(kv => VolumeKeyRegex().IsMatch(kv.Key) && kv.Value.StartsWith('/'));

    [System.Text.RegularExpressions.GeneratedRegex("^(rootfs|mp[0-9]+|(ide|sata|scsi|virtio)[0-9]+)$")]
    private static partial System.Text.RegularExpressions.Regex VolumeKeyRegex();

    /// <summary>Like Proxmox (check_lock of the worker): "VM is locked (backup)" / "CT is locked (backup)", without a number.</summary>
    private static void EnsureNotLocked(FakeGuest g)
    {
        if (g.Lock is not null)
            throw new FakePveException(500, $"{(g.Type == "lxc" ? "CT" : "VM")} is locked ({g.Lock})");
    }

    /// <summary>Tests: VM numbers whose deletion task fails, the VM staying whole.</summary>
    internal HashSet<int> DestroyTaskFailures { get; } = [];

    /// <summary>Tests: VM numbers whose rollback fails halfway: stopped, one disk back, the "rollback" lock left.</summary>
    internal HashSet<int> RollbackHalfway { get; } = [];

    /// <summary>Tests: VM numbers whose backup is stopped while Proxmox shuts the VM down for it: no backup, the VM off.</summary>
    internal HashSet<int> BackupCutAtTheStop { get; } = [];

    /// <summary>Tests: VM numbers whose reboot task fails (the request is accepted, the failure is only reported by the task).</summary>
    internal HashSet<int> RebootTaskFailures { get; } = [];

    /// <summary>Tests: VM numbers that a reboot leaves stopped although its task succeeds (Proxmox starts them again through another task, which fails).</summary>
    internal HashSet<int> RebootStaysOff { get; } = [];

    /// <summary>Tests: VM numbers whose start succeeds without the VM running (under HA, the task only passes the request on).</summary>
    internal HashSet<int> StartStaysOff { get; } = [];

    /// <summary>Tests: VM numbers that no longer start (CPU refused, not enough RAM): the start task fails, a reboot leaves them off.</summary>
    internal HashSet<int> StartTaskFailures { get; } = [];

    /// <summary>Numbers whose next clone is refused "already exists" although <c>cluster/nextid</c> said it was free (race between two submissions).</summary>
    internal HashSet<int> CloneRaceIds { get; } = [];

    /// <summary>Tests: snapshot names whose creation task fails (Proxmox only says so in the task, after it has started).</summary>
    internal HashSet<string> SnapshotCreateFailures { get; } = new(StringComparer.Ordinal);

    internal string CreateSnapshot(FakeGuest g, string name, string? description, bool vmState)
    {
        lock (_Lock)
        {
            // Like Proxmox: only reserved names are refused by the call; the rest (name already taken, locked guest) fails in the task.
            if (name is "current" or "pending")
                throw FakePveException.Param("snapname", $"'{name}' is a reserved name");
            return NewTask(g.Node, g.Type == "lxc" ? "vzsnapshot" : "qmsnapshot", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                EnsureNotLocked(g);
                if (SnapshotCreateFailures.Contains(name))
                    throw new FakePveException(500, $"snapshot '{name}' failed");
                if (g.Snapshots.Any(s => s.Name == name))
                    throw new FakePveException(500, $"snapshot name '{name}' already used");
                g.Snapshots.Add(new FakeSnapshot(name, description, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), vmState && g.Status == "running",
                    g.Snapshots.LastOrDefault()?.Name, new Dictionary<string, string>(g.Config, StringComparer.Ordinal)));
            }, $"snapshot '{name}'");
        }
    }

    internal string RollbackSnapshot(FakeGuest g, string name, bool start)
    {
        lock (_Lock)
        {
            return NewTask(g.Node, g.Type == "lxc" ? "vzrollback" : "qmrollback", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                EnsureNotLocked(g);
                var snapshot = g.Snapshots.FirstOrDefault(s => s.Name == name) ?? throw new FakePveException(500, $"snapshot '{name}' does not exist");
                if (RollbackHalfway.Contains(g.VmId))
                {
                    (g.Status, g.Lock) = ("stopped", "rollback");
                    throw new FakePveException(500, "rbd error: (2) No such file or directory");
                }

                // Like Proxmox: the more recent snapshots stay in the tree, the current state starts again from this one, configuration included.
                if (snapshot.Config is { } saved)
                {
                    g.Config.Clear();
                    foreach (var (key, value) in saved)
                        g.Config[key] = value;
                }

                // Like qemu-server (__snapshot_rollback_hook, "tell the VM that it's another generation"): a new vmgenid is generated.
                if (g.Type != "lxc" && g.Config.ContainsKey("vmgenid"))
                    g.Config["vmgenid"] = Guid.NewGuid().ToString();

                if (snapshot.VmState || start)
                    Start(g);
                else
                    g.Status = "stopped";
            }, $"rollback to '{name}'");
        }
    }

    internal string DeleteSnapshot(FakeGuest g, string name)
    {
        lock (_Lock)
        {
            return NewTask(g.Node, g.Type == "lxc" ? "vzdelsnapshot" : "qmdelsnapshot", g.VmId.ToString(CultureInfo.InvariantCulture),
                () =>
                {
                    EnsureNotLocked(g);
                    var snapshot = g.Snapshots.FirstOrDefault(s => s.Name == name) ?? throw new FakePveException(500, $"snapshot '{name}' does not exist");
                    g.Snapshots.Remove(snapshot);
                    if (g.Snapshots.Count == 0)
                        g.SnapshotHeldVolumes.Clear();
                    SnapshotDeleted?.Invoke(g.VmId, name);
                }, $"delete snapshot '{name}'");
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/vzdump with several numbers ("Run now" of a scheduled backup): a single vzdump task without a number,
    ///     each VM backed up in turn; a failing VM makes the task end in error ("job errors"), the others are kept.
    /// </summary>
    internal string BackupMany(string node, IReadOnlyList<int> vmIds, string storage, string? notes, bool isProtected)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var steps = vmIds.Select(id => BackupStep(node, id, storage, notes, isProtected)).ToList();
            return NewTask(node, "vzdump", "", () =>
            {
                var failed = false;
                foreach (var (run, _) in steps)
                    try
                    {
                        run();
                    }
                    catch (FakePveException)
                    {
                        failed = true;
                    }

                if (failed)
                    throw new FakePveException(500, "job errors");
            }, $"INFO: starting new backup job: vzdump {string.Join(' ', vmIds)} --storage {storage}");
        }
    }

    internal string Backup(string node, int vmId, string storage, string? notes, bool isProtected)
    {
        lock (_Lock)
        {
            // Like Proxmox: a VM of another node is left out, and without any VM left the answer is "OK", without a task.
            if (_Guests.Any(x => x.VmId == vmId && x.Node != node))
                return "OK";
            var (run, refusal) = BackupStep(node, vmId, storage, notes, isProtected);
            var upid = NewTask(node, "vzdump", vmId.ToString(CultureInfo.InvariantCulture), run, $"INFO: starting new backup job: vzdump {vmId} --storage {storage}");
            if (refusal is not null)
                _Tasks.First(t => t.Upid == upid).Log.Add($"ERROR: Backup of VM {vmId} failed - {refusal}");
            return upid;
        }
    }

    /// <summary>Backup of a VM (checked right away: VM, storage; played by the task) and the reason of a PBS refusal.</summary>
    private (Action Run, string? Refusal) BackupStep(string node, int vmId, string storage, string? notes, bool isProtected)
    {
        {
            EnsureNode(node);
            var g = _Guests.FirstOrDefault(x => x.VmId == vmId) ?? throw new FakePveException(500, $"guest {vmId} does not exist");
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node) && x.Accepts("backup"))
                    ?? throw new FakePveException(500, $"storage '{storage}' does not support backups");
            var refusal = PbsBackupRefusal(g, s);
            return (() =>
            {
                if (refusal is not null)
                    throw new FakePveException(500, "job errors");
                if (BackupCutAtTheStop.Contains(vmId))
                {
                    g.Status = "stopped";
                    throw new FakePveException(500, "interrupted by signal");
                }

                var now = DateTimeOffset.UtcNow;
                var kind = g.Type == "lxc" ? "lxc" : "qemu";
                string VolIdAt(DateTimeOffset at) => s.Type == "pbs"
                    ? $"{s.Id}:backup/{(g.Type == "lxc" ? "ct" : "vm")}/{vmId}/{at:yyyy-MM-ddTHH:mm:ssZ}"
                    : $"{s.Id}:backup/vzdump-{kind}-{vmId}-{at:yyyy_MM_dd-HH_mm_ss}.{(g.Type == "lxc" ? "tar" : "vma")}.zst";
                // Named to the second: two backups of a VM never share one on Proxmox, where each takes longer than that.
                while (_Backups.Any(b => b.VolId == VolIdAt(now)))
                    now = now.AddSeconds(1);
                var volId = VolIdAt(now);
                var size = Math.Max(1L << 28, g.DiskSize / 4);
                var backup = new FakeBackup(volId, s.Id, vmId, now.ToUnixTimeSeconds(), size, s.Type != "pbs" ? "vma.zst" : g.Type == "lxc" ? "pbs-ct" : "pbs-vm",
                    notes, isProtected);
                _Backups.Add(backup);
                // Linked "pbs" storage: the backup goes to the fake PBS (FakePbsLink).
                if (IsLinkedPbs(s))
                    _PbsOutbox.Add(backup);
                KeepBackupConfig(volId, g, s.Type != "pbs");
                s.Used += size;
            }, refusal);
        }
    }

    /// <summary>
    ///     POST /nodes/{node}/qemu (archive) or /lxc (ostemplate + restore): restore of a backup. On an existing VM, Proxmox
    ///     requires force=1 and a stopped VM; the archive must exist, the chosen storage must accept the disks. qmrestore / vzrestore task.
    /// </summary>
    internal string Restore(string node, string type, int vmId, string? archive, string? storage, bool force, bool start, string? name = null,
        IReadOnlyDictionary<string, string>? remoteConfig = null, bool keepMacs = false, IReadOnlyDictionary<string, string>? form = null)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var g = _Guests.FirstOrDefault(x => x.VmId == vmId);
            if (g is not null && !force)
                throw new FakePveException(500, $"unable to restore VM {vmId} - VM {vmId} already exists on node '{g.Node}'");
            if (g is { Status: "running" })
                throw new FakePveException(500, $"unable to restore VM {vmId} - VM is running");
            if (archive is null || (_Backups.All(b => b.VolId != archive) && !IsPbsArchive(archive)))
                throw new FakePveException(500, $"unable to restore VM {vmId} - volume '{archive}' does not exist");
            // Like Proxmox: a container restored without a storage goes to "local" (storage, default "local" of pct restore).
            if (type == "lxc")
                storage ??= "local";
            if (storage is not null && !_Storages.Any(s => s.Id == storage && s.IsOn(node) && s.Accepts(type == "lxc" ? "rootdir" : "images")))
                throw new FakePveException(500, $"storage '{storage}' does not support {(type == "lxc" ? "container directories" : "vm images")}");
            // To a new VM (PBS › Content): it is born locked, with the backed-up configuration.
            var created = g is null ? RestoredGuest(node, type, vmId, archive, name, remoteConfig, keepMacs, storage, form) : null;
            // Like Proxmox: without a chosen storage, each disk goes to its original storage, which must exist on the node; otherwise the
            // task fails and the barely born machine is removed.
            var unavailable = created is null || storage is not null ? null
                : created.Disks().Select(d => d.Storage).FirstOrDefault(id => !_Storages.Any(s => s.Id == id && s.IsOn(node)));
            // Like Proxmox: one lock per storage (/var/lock/pve-manager/pve-storage-<id>); a restore started while another one is writing
            // to the same storage of the node fails after its timeout ("got timeout").
            var written = storage is not null ? [storage] : (created ?? g)?.Disks().Select(d => d.Storage).Distinct().ToList() ?? [];
            var lockedStorage = LockedByAnotherRestore(node, written);
            // Like Proxmox: key on the storage and unencrypted backup, or failure mid-data (tests); the new VM is left
            // half done, locked "create" ("state is NOT cleaned up").
            var keyRefused = KeyRefusesArchive(archive);
            var halfway = keyRefused || _FailNextRestoreHalfway;
            var taken = halfway && _TakeNumberAfterFailure;
            _FailNextRestoreHalfway = _TakeNumberAfterFailure = false;
            var restoreUpid = NewTask(node, type == "lxc" ? "vzrestore" : "qmrestore", vmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                if (halfway)
                {
                    // The overwritten VM is erased first: nothing is left of its disks.
                    if (created is null && !keyRefused)
                        foreach (var key in g!.Disks().Select(d => d.Key).ToList())
                            g.Config.Remove(key);
                    // Someone else creates a machine under the number, which also stops half done.
                    if (taken)
                        NewTask(node, "qmcreate", vmId.ToString(CultureInfo.InvariantCulture), () => throw new FakePveException(500, "unable to create VM"),
                            "create VM", TimeSpan.Zero);
                    throw new FakePveException(500, $"{(keyRefused ? KeyRefusalLine : "connection error: not connected")} - error before or during data restore, "
                                                    + $"some or all disks were not completely restored. VM {vmId} state is NOT cleaned up.");
                }

                if (lockedStorage is not null)
                {
                    if (created is not null)
                        _Guests.Remove(created);
                    throw new FakePveException(500, $"can't lock file '/var/lock/pve-manager/pve-storage-{lockedStorage}' - got timeout");
                }

                if (created is not null && unavailable is not null)
                {
                    _Guests.Remove(created);
                    throw new FakePveException(500, $"storage '{unavailable}' is not available on node '{node}'");
                }

                if (created is not null)
                {
                    created.Lock = null;
                    if (start)
                    {
                        created.Status = "running";
                        created.StartedAt = DateTimeOffset.UtcNow;
                    }
                }

                // Like Proxmox: the overwritten VM takes the configuration of the backup (vCPU, RAM, disks), then rights checked during
                // the task (SDN.Use of the network cards, target storages).
                if (g is not null)
                {
                    RestoreBackupConfig(g, archive, storage);
                    EnsureRestoreRights(g, storage);
                }
                if (start && g is not null)
                {
                    g.Status = "running";
                    g.StartedAt = DateTimeOffset.UtcNow;
                }
            }, $"restore {(type == "lxc" ? "tar" : "vma")} archive: {archive}{(storage is null ? "" : $" --storage {storage}")}");
            _RestoreStorages[restoreUpid] = written;
            // A VM: live log disk by disk (PBS) or global (VMA), read by the restore progress; a container keeps its line.
            if ((created ?? g) is { Type: "qemu" } restored && RestoreDisks(restored) is { Count: > 0 } disks)
                _Tasks.First(t => t.Upid == restoreUpid).Live = RestoreLog(disks, IsPbsArchive(archive), archive, vmId);
            return restoreUpid;
        }
    }

    internal string Migrate(FakeGuest g, string target, bool online, bool restart, bool withLocalDisks = false, string? targetStorage = null)
    {
        lock (_Lock)
        {
            var node = _Nodes.FirstOrDefault(n => n.Name == target) ?? throw new FakePveException(400, $"target: no such cluster node '{target}'");
            if (!node.Online)
                throw new FakePveException(500, $"target node '{target}' is not online");
            if (g.Lock is not null)
                throw new FakePveException(500, $"VM is locked ({g.Lock})");
            if (target == g.Node)
                throw new FakePveException(400, $"target is local node.");
            if (g.Status == "running" && g.Type == "qemu" && !online)
                throw new FakePveException(500, $"can't migrate running VM without --online");
            if (g.Status == "running" && g.Type == "lxc" && !restart)
                throw new FakePveException(500, $"CT is running - use online migration");
            var map = StorageMap(targetStorage);
            EnsureMigrationRequest(g, target, targetStorage, map);
            // VM under HA: Proxmox passes the request on to the HA manager, the real migration follows (FakePveState.Resilience).
            if (_Ha.FirstOrDefault(h => h.Sid == g.Sid) is { } ha)
                return HaMigrate(g, target, ha);
            if (g.Config.Keys.Any(k => k.StartsWith("hostpci", StringComparison.Ordinal)))
                throw new FakePveException(500, $"can't migrate VM which uses local devices: hostpci0");

            // Local disks, like Proxmox: live, copied only with with-local-disks; targetstorage sends them to a storage of the
            // target node (a single identifier: all of them; "source:target,…": one per source storage), which must exist, be active and accept
            // the disks.
            var localDisks = g.Disks().Where(d => !_Storages.First(s => s.Id == d.Storage).Shared).ToList();
            if (localDisks.Count > 0 && g.Status == "running" && g.Type == "qemu" && !withLocalDisks)
                throw new FakePveException(500, "can't live migrate attached local disks without with-local-disks option");
            // A template migrates offline; Proxmox refuses one whose base disk is local and which has linked clones.
            if (g.Template && localDisks.Count > 0 && _Guests.Any(c => c.Config.Values.Any(v => v.Contains($"base-{g.VmId}-disk-", StringComparison.Ordinal) && v.Contains('/', StringComparison.Ordinal))))
                throw new FakePveException(500, $"can't migrate template {g.VmId}: base volume has linked clones on local storage");
            string? Mapped(string source) => map.GetValueOrDefault(source) ?? map.GetValueOrDefault("*");
            var missing = g.Disks().Where(d => _Storages.First(s => s.Id == d.Storage).Shared || Mapped(d.Storage) is null)
                .Select(d => d.Storage).Distinct().Where(id => !_Storages.First(s => s.Id == id).IsOn(target)).ToList();
            if (missing.Count > 0)
                throw new FakePveException(500, $"storage '{missing[0]}' is not available on node '{target}'");

            var source = g.Node;
            g.Lock = "migrate";
            string? upid = null;
            upid = NewTask(source, g.Type == "lxc" ? "vzmigrate" : "qmigrate", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                g.Lock = null;
                if (MigrationFails.Contains(g.VmId))
                    throw new FakePveException(500, "migration problems");
                FinishMigration(g, upid!, target, map);
            }, MigrationFirstLine(g, target), Options.CopyDuration);
            var task = _Tasks.First(t => t.Upid == upid);
            task.Live = MigrationLog(g, task.Start);
            return upid;
        }
    }

    /// <summary>Proxmox "targetstorage": an identifier ("*": all storages), or "source:target,source2:target2".</summary>
    private static Dictionary<string, string> StorageMap(string? value)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
                map["*"] = part;
            else
                map[part[..colon]] = part[(colon + 1)..];
        }

        return map;
    }

    internal string MoveDisk(FakeGuest g, string disk, string storage, bool delete)
    {
        lock (_Lock)
        {
            // Like Proxmox (pct move-volume): a running container does not move its volumes.
            if (g.Type == "lxc" && g.Status == "running")
                throw new FakePveException(500, "cannot move volumes of a running container");
            if (!g.Config.TryGetValue(disk, out var value))
                throw new FakePveException(500, $"disk '{disk}' does not exist");
            if (!_Storages.Any(s => s.Id == storage && s.IsOn(g.Node)))
                throw new FakePveException(500, $"storage '{storage}' does not exist");

            var parts = value.Split(',');
            var colon = parts[0].IndexOf(':', StringComparison.Ordinal);
            var volume = parts[0][(colon + 1)..];
            var upid = NewTask(g.Node, g.Type == "lxc" ? "move_volume" : "qmmove", g.VmId.ToString(CultureInfo.InvariantCulture), () =>
            {
                if (!delete)
                {
                    var n = 0;
                    while (g.Config.ContainsKey($"unused{n}"))
                        n++;
                    g.Config[$"unused{n}"] = parts[0];
                }

                g.Config[disk] = string.Join(',', new[] { $"{storage}:{volume}" }.Concat(parts.Skip(1)));
            }, $"create full clone of drive {disk} ({parts[0]})", Options.CopyDuration);
            _Tasks.First(t => t.Upid == upid).Live = MoveLog(g, disk, value);
            return upid;
        }
    }

    /// <summary>
    ///     POST / PUT /cluster/ha/resources: state, comment and group (an unknown group is refused, like Proxmox); "delete" removes
    ///     properties ("group,comment").
    /// </summary>
    internal void SetHa(string sid, string? state, string? comment, bool create, string? group = null, string? delete = null)
    {
        lock (_Lock)
        {
            if (!string.IsNullOrEmpty(group) && HaGroups().All(g => (string?)g["group"] != group))
                throw new FakePveException(500, $"group '{group}' does not exist");
            var existing = _Ha.FirstOrDefault(h => h.Sid == sid);
            if (create)
            {
                if (existing is not null)
                    throw new FakePveException(500, $"resource ID '{sid}' already defined");
                if (!_Guests.Any(g => g.Sid == sid))
                    throw new FakePveException(500, $"unable to find service '{sid}'");
                _Ha.Add(new FakeHaResource { Sid = sid, State = state ?? "started", Comment = comment, Group = string.IsNullOrEmpty(group) ? null : group });
                return;
            }

            if (existing is null)
                throw new FakePveException(500, $"no such resource '{sid}'");
            if (state is not null)
                existing.State = state;
            existing.Comment = comment ?? existing.Comment;
            existing.Group = string.IsNullOrEmpty(group) ? existing.Group : group;
            foreach (var property in (delete ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (property == "group")
                    existing.Group = null;
                else if (property == "comment")
                    existing.Comment = null;
            }
        }
    }

    /// <summary>max_restart / max_relocate of an existing HA resource (null: unchanged).</summary>
    internal void SetHaLimits(string sid, int? maxRestart, int? maxRelocate)
    {
        lock (_Lock)
        {
            var existing = _Ha.First(h => h.Sid == sid);
            existing.MaxRestart = maxRestart ?? existing.MaxRestart;
            existing.MaxRelocate = maxRelocate ?? existing.MaxRelocate;
        }
    }

    internal void RemoveHa(string sid)
    {
        lock (_Lock)
        {
            if (_Ha.RemoveAll(h => h.Sid == sid) == 0)
                throw new FakePveException(500, $"no such resource '{sid}'");
        }
    }

    internal void StopTask(string node, string upid)
    {
        lock (_Lock)
        {
            var task = FindTask(node, upid);
            if (task.Finished)
                return;
            task.Finished = true;
            task.End = DateTimeOffset.UtcNow;
            task.ExitStatus = "interrupted by signal";
            foreach (var g in _Guests.Where(g => g.Lock is not null && g.VmId.ToString(CultureInfo.InvariantCulture) == task.Id))
                g.Lock = null;
        }
    }

    // ------------------------------------------------------------------ interne

    /// <summary>Response of an SSH command the script does not know (exit 2).</summary>
    private static FakeShellAnswer Refused(string? command) => new(2, [$"commande refusée : {command}"]);

    /// <summary>Tests: keys received by the VNC screens, in order ("Shift+1e").</summary>
    internal System.Collections.Concurrent.ConcurrentQueue<(int VmId, string Key)> ConsoleKeys { get; } = new();

    /// <summary>Tests: VMs whose configuration cannot be read (500, timeout), like a node that no longer answers.</summary>
    internal HashSet<int> UnreadableConfigs { get; } = [];

    internal string NewTask(string node, string type, string id, Action effect, string firstLine, TimeSpan? duration = null)
    {
        var start = DateTimeOffset.UtcNow;
        var pid = ++_Pid;
        var upid = string.Create(CultureInfo.InvariantCulture,
            $"UPID:{node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:{type}:{id}:{Caller}:");
        var task = new FakeTask
        {
            Upid = upid, Node = node, Type = type, Id = id, User = Caller, Start = start, End = start + (duration ?? Options.TaskDuration), Effect = effect
        };
        task.Log.Add(firstLine);
        _Tasks.Add(task);
        // Beyond 500: the oldest one (by start) that is not part of a demo story (otherwise the shutdown of delta-web-01, seeded at the start,
        // disappeared after 500 tasks: no more "2 h ago" or "by whom").
        if (_Tasks.Count > 500 && _Tasks.Where(t => t is { Pinned: false, Finished: true }).MinBy(t => t.Start) is { } oldest)
            _Tasks.Remove(oldest);
        return upid;
    }

    /// <summary>Finishes the tasks that have come due (called under lock at each read).</summary>
    private void Tick()
    {
        TickNodes();
        var now = DateTimeOffset.UtcNow;
        // Copy: the effect of a task can start another one (HA request → migration).
        foreach (var task in _Tasks.Where(t => !t.Finished && t.End <= now).ToList())
        {
            task.Finished = true;
            var end = EndsAs.GetValueOrDefault(task.Type, "OK");
            if (end == "interrupted by signal")
            {
                task.ExitStatus = end;
                continue;
            }

            try
            {
                task.Effect?.Invoke();
                task.ExitStatus = end;
            }
            catch (FakePveException ex)
            {
                task.ExitStatus = ex.Message;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // An effect that crashes, whatever the exception, must neither leave the task "running" nor make the next read fail:
                // task in error, with the type and the faulty line.
                task.ExitStatus = FakePveApp.Describe(ex);
            }
        }
    }

    private FakeTask FindTask(string node, string upid) =>
        _Tasks.FirstOrDefault(t => t.Upid == upid && t.Node == node) ?? _OldTasks.FirstOrDefault(t => t.Upid == upid && t.Node == node)
        ?? throw new FakePveException(500, $"no such task '{upid}'");

    private void EnsureNode(string node)
    {
        if (_Nodes.All(n => n.Name != node))
            throw new FakePveException(500, $"hostname lookup '{node}' failed - failed to get address info for: {node}");
    }

    private static void Start(FakeGuest g)
    {
        g.Status = "running";
        g.StartedAt = DateTimeOffset.UtcNow;
        g.RunningQemu = null;
        // Like Proxmox: the cloud-init image is regenerated at start (pending settings go into it).
        g.CloudInitImage = null;
    }

    private double CpuOf(FakeGuest g) => Options.Showcase ? ShowcaseCpu(g) : Math.Round(0.02 + (g.VmId * 53 % 60) / 100.0, 3);

    private static readonly string[] _ExtraRoles = ["app", "db", "web", "rdp"];

    /// <summary>RAM of a node: the requested one, plus enough to house the added VMs (FAKEPVE_EXTRA_VMS, 4 GB each) at about 60%.</summary>
    private long NodeMemory => ((long)Options.NodeMemoryGb << 30) + (Options.ExtraVms * (4L << 30) / Math.Max(1, Options.NodeCount)) * 5 / 3;

    private void Seed()
    {
        var random = new Random(Options.Seed);
        var now = DateTimeOffset.UtcNow;
        for (var i = 1; i <= Options.NodeCount; i++)
        {
            var name = $"{Options.NodePrefix}-{i:00}";
            var ip = $"{SiteNet(Options.Seed, 0)}.{10 + i}";
            var started = now.AddDays(-(38 + random.Next(0, 6))).AddHours(-random.Next(0, 23));
            _Nodes.Add(Options.Showcase ? ShowcaseNode(name, ip, started, i - 1) : new FakeNode { Name = name, Ip = ip, StartedAt = started, MaxMem = NodeMemory });
        }

        var first = _Nodes[0].Name;
        _Storages.AddRange(
        [
            new FakeStorage { Id = "local", Type = "dir", Content = "iso,vztmpl,backup,import,snippets", Total = 100L << 30, Used = 21L << 30 },
            new FakeStorage { Id = "local-lvm", Type = "lvmthin", Content = "images,rootdir", Total = 900L << 30, Used = 310L << 30 },
            new FakeStorage { Id = "ceph-vm", Type = "rbd", Shared = true, Content = "images,rootdir", Total = 12L << 40, Used = 4L << 40 },
            // Two RBD pools on the same Ceph: each one reports "used + 8 TiB free, shared" (adding them up would count 16 TiB free).
            new FakeStorage { Id = "ceph-bulk", Type = "rbd", Shared = true, Content = "images", Total = 17L << 40, Used = 9L << 40 },
            new FakeStorage { Id = "zfs-fast", Type = "zfspool", Content = "images,rootdir", Total = 1800L << 30, Used = 420L << 30, Nodes = [first] },
            // Local storage specific to the last node (absent from the others): possible target for the local disks of a migration (targetstorage).
            new FakeStorage { Id = "zfs-nvme", Type = "zfspool", Content = "images,rootdir", Total = 960L << 30, Used = 120L << 30, Nodes = [_Nodes[^1].Name] },
            new FakeStorage { Id = "nfs-backup", Type = "nfs", Shared = true, Content = "backup,iso", Total = 30L << 40, Used = 9L << 40 },
            new FakeStorage { Id = "pbs", Type = "pbs", Shared = true, Content = "backup", Total = 20L << 40, Used = 6L << 40 }
        ]);
        if (Options.Showcase)
            ShowcaseStorages();
        if (Options.Showcase && ScenarioCeph)
            SeedShowcaseMds();

        SeedIsos(now);
        SeedLxcTemplates(now);
        _Pools.Add(new FakePool("labo", "Labo wilco (environnements de test)"));
        if (Options.GatewayVm)
            SeedGatewayVm();
        if (Options.LinksDemo && Options.Seed != MetzSeed)
            SeedLinksDemo(now);
        if (Options.Seed == MetzSeed)
        {
            SeedMetz(random, now);
            SeedCloudTemplates(_Nodes[0].Name);
            if (Options.Showcase)
                SeedShowcaseHistory(now);
            return;
        }

        for (var i = 0; i < _VmNames.Length; i++)
        {
            var vmid = 100 + i;
            var name = Options.Seed == 1 ? _VmNames[i] : $"{Options.ClusterName.Split('-').Last()}-{_VmNames[i]}";
            var cores = new[] { 2, 4, 8 }[random.Next(0, 3)];
            var memory = new[] { 4096, 8192, 16384 }[random.Next(0, 3)];
            var storage = i switch { 0 => "zfs-fast", 7 or 11 => "local-lvm", _ => Options.Showcase && Options.Seed == 2 && i % 3 == 1 ? "local-zfs" : SharedVmStorage };
            var node = _Nodes[i % _Nodes.Count].Name;
            if (storage == "zfs-fast")
                node = first;

            var guest = new FakeGuest
            {
                VmId = vmid, Type = "qemu", Node = node, Status = i is 7 or 11 or 14 ? "stopped" : "running",
                StartedAt = now.AddHours(-random.Next(2, 900))
            };
            guest.Config["name"] = name;
            guest.Config["cores"] = cores.ToString(CultureInfo.InvariantCulture);
            guest.Config["sockets"] = "1";
            guest.Config["memory"] = memory.ToString(CultureInfo.InvariantCulture);
            guest.Config["ostype"] = name.StartsWith("win", StringComparison.Ordinal) || name.Contains("-win", StringComparison.Ordinal) ? "win11" : "l26";
            // Deliberate gaps for the tools: 105 runs without onboot, 111 is stopped with onboot.
            guest.Config["onboot"] = (guest.Status == "running") ^ (i is 5 or 11) ? "1" : "0";
            guest.Config["agent"] = "1";
            guest.Config["scsihw"] = "virtio-scsi-single";
            guest.Config["scsi0"] = $"{storage}:vm-{vmid}-disk-0,iothread=1,size={new[] { 32, 50, 100, 200 }[random.Next(0, 4)]}G";
            guest.Config["net0"] = $"virtio=BC:24:11:{Options.Seed:X2}:{i:X2}:{random.Next(16, 255):X2},bridge=vmbr0,firewall=1{(i % 3 == 0 ? ",tag=20" : "")}";
            // 108: four tags, more than the inventory column shows ("+2").
            guest.Config["tags"] = i == 8 ? "prod;web;client-acme;nightly" : i % 4 == 0 ? "prod;web" : i % 4 == 1 ? "dev" : "";
            if (i % 5 == 2)
            {
                guest.Config["bios"] = "ovmf";
                guest.Config["efidisk0"] = $"{storage}:vm-{vmid}-disk-1,efitype=4m,pre-enrolled-keys=1,size=4M";
            }

            // 102: Windows VM (UEFI, TPM 2.0, host CPU, NUMA, no ballooning, disk options written); 103: CPU limits and ballooning at 2 GiB.
            if (i == 2)
            {
                guest.Config["tpmstate0"] = $"{storage}:vm-{vmid}-disk-2,version=v2.0,size=4M";
                guest.Config["cpu"] = "host";
                guest.Config["numa"] = "1";
                guest.Config["balloon"] = "0";
                guest.Config["scsi0"] = $"{storage}:vm-{vmid}-disk-0,aio=io_uring,cache=none,discard=on,iothread=1,ssd=1,size=100G";
            }

            if (i == 3)
            {
                guest.Config["cpu"] = "cputype=x86-64-v2-AES,flags=+aes";
                guest.Config["cpulimit"] = "2";
                guest.Config["cpuunits"] = "2048";
                guest.Config["balloon"] = "2048";
            }

            if (i == 5)
                guest.Config["ide2"] = "local:iso/debian-13.0.0-amd64-netinst.iso,media=cdrom,size=754M";
            if (i == 14)
                guest.Config["hostpci0"] = "0000:41:00.0,pcie=1";
            // Cloud-init on IDE and OS types to be fixed.
            if (i is 8 or 12)
                guest.Config["ide2"] = $"{storage}:vm-{vmid}-cloudinit,media=cdrom";
            if (i == 12)
                guest.Config["ostype"] = "other";
            if (i == 13)
                guest.Config.Remove("ostype");
            if (i is 1 or 6)
                guest.Snapshots.Add(new FakeSnapshot("avant-maj", "Avant mise à jour", now.AddDays(-3).ToUnixTimeSeconds(), false, null));

            _Guests.Add(guest);
        }

        for (var i = 0; i < _CtNames.Length; i++)
        {
            var vmid = 200 + i;
            var ct = new FakeGuest { VmId = vmid, Type = "lxc", Node = _Nodes[(i + 1) % _Nodes.Count].Name, Status = "running", StartedAt = now.AddHours(-400) };
            ct.Config["hostname"] = _CtNames[i];
            ct.Config["cores"] = "1";
            ct.Config["memory"] = "1024";
            ct.Config["swap"] = "512";
            ct.Config["ostype"] = "debian";
            ct.Config["onboot"] = "1";
            ct.Config["unprivileged"] = "1";
            ct.Config["rootfs"] = $"{(Options.Showcase && Options.Seed == 2 ? "local-zfs" : SharedVmStorage)}:vm-{vmid}-disk-0,size=8G";
            ct.Config["net0"] = $"name=eth0,bridge=vmbr0,hwaddr=BC:24:11:{Options.Seed:X2}:A{i}:01,ip={SiteNet(Options.Seed, 20)}.{50 + i}/24,gw={SiteNet(Options.Seed, 20)}.1";
            _Guests.Add(ct);
        }

        for (var i = 0; i < Options.ExtraVms; i++)
        {
            var vmid = 1000 + i;
            var extra = new FakeGuest { VmId = vmid, Type = "qemu", Node = _Nodes[i % _Nodes.Count].Name, Status = i % 7 == 0 ? "stopped" : "running",
                StartedAt = now.AddHours(-random.Next(2, 900)) };
            extra.Config["name"] = string.Create(CultureInfo.InvariantCulture, $"client-{i / 4:000}-{_ExtraRoles[i % 4]}");
            extra.Config["cores"] = "2";
            extra.Config["sockets"] = "1";
            extra.Config["memory"] = "4096";
            extra.Config["ostype"] = i % 4 == 3 ? "win11" : "l26";
            extra.Config["agent"] = "1";
            extra.Config["scsi0"] = $"{SharedVmStorage}:vm-{vmid}-disk-0,size=50G";
            extra.Config["net0"] = string.Create(CultureInfo.InvariantCulture, $"virtio=BC:24:12:{i / 256:X2}:{i % 256:X2}:01,bridge=vmbr0");
            extra.Config["tags"] = i % 3 == 0 ? "prod;client" : "client";
            _Guests.Add(extra);
        }

        // A recent failed task, for the Health page.
        var failedStart = now.AddHours(-3);
        _Tasks.Add(new FakeTask
        {
            Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{_Nodes[0].Name}:00000F00:00006900:{failedStart.ToUnixTimeSeconds():X8}:vzdump:106:root@pam:"),
            Node = _Nodes[0].Name, Type = "vzdump", Id = "106", User = "root@pam", Start = failedStart, End = failedStart.AddMinutes(4), Finished = true,
            ExitStatus = "job errors"
        });

        var templates = new (int VmId, string Name, string Os, int Memory, int Disk)[]
        {
            (9001, "tpl-build-2026-3", "win11", 6144, 120), (9002, "tpl-app-srv", "win11", 6144, 80), (9003, "tpl-app-cli", "win11", 4096, 64),
            (9004, "tpl-ad-entra", "win11", 4096, 60), (9005, "tpl-support-w11", "win11", 6144, 64)
        };
        foreach (var (vmid, name, os, memory, disk) in templates)
        {
            var template = new FakeGuest { VmId = vmid, Type = "qemu", Node = first, Status = "stopped", Template = true };
            template.Config["name"] = name;
            template.Config["template"] = "1";
            template.Config["cores"] = "4";
            template.Config["sockets"] = "1";
            template.Config["memory"] = memory.ToString(CultureInfo.InvariantCulture);
            template.Config["ostype"] = os;
            template.Config["agent"] = "1";
            template.Config["bios"] = "ovmf";
            template.Config["scsihw"] = "virtio-scsi-single";
            template.Config["scsi0"] = $"{SharedVmStorage}:base-{vmid}-disk-0,iothread=1,size={disk}G";
            template.Config["ide2"] = $"{SharedVmStorage}:vm-{vmid}-cloudinit,media=cdrom";
            template.Config["net0"] = $"virtio=BC:24:11:90:{vmid % 100:X2}:01,bridge=vmbr0,firewall=1";
            template.Config["tags"] = "template";
            _Guests.Add(template);
        }

        SeedCloudTemplates(first);
        if (Options.LaboDemo)
            SeedLaboDemo(now);
        _Ha.Add(new FakeHaResource { Sid = "vm:101", State = "started", Group = "prod" });
        _Ha.Add(new FakeHaResource { Sid = "vm:105", State = "started", Group = "prod" });
        foreach (var ha in _Ha.Where(h => Options.HaErrorSids.Contains(h.Sid)))
            ha.CrmState = "error";

        // One instant per fake datacenter (NamespaceSkew): the same VM number backed up at the same second in two datacenters would be a
        // "shared" snapshot, hidden by the portal ownership rule.
        var skew = FakeBackupPlan.NamespaceSkew(PbsNamespace);
        var backupTime = now.AddDays(-1).ToUnixTimeSeconds() + skew;
        // The gateway (GatewayVm) is in no scheduled backup: never backed up, as in the showcase.
        foreach (var g in _Guests.Where(g => g is { Type: "qemu", VmId: not GatewayVmId }).Take(6))
        {
            _Backups.Add(new FakeBackup($"pbs:backup/vm/{g.VmId}/{NightStamp(now.AddDays(-1), skew)}", "pbs", g.VmId, backupTime, g.DiskSize / 5,
                "pbs-vm", "Sauvegarde nocturne", false));
        }

        // A running VM backed up 3 days ago: Health reports it "late" (more than 48 h), not "without backup" (7 days).
        if (_Guests.Where(g => g.Type == "qemu" && !g.Template).Skip(6).FirstOrDefault(g => g.Status == "running") is { } late)
        {
            _Backups.Add(new FakeBackup($"pbs:backup/vm/{late.VmId}/{NightStamp(now.AddDays(-3), skew)}", "pbs", late.VmId,
                now.AddDays(-3).ToUnixTimeSeconds() + skew, late.DiskSize / 5, "pbs-vm", "Sauvegarde nocturne", false));
        }

        // A deleted VM with two backups remaining on the PBS (inventory: greyed-out "deleted" row, "VM deleted" page).
        const int GoneVmId = 199;
        if (_Guests.All(g => g.VmId != GoneVmId))
        {
            foreach (var days in new[] { 12, 13 })
            {
                _Backups.Add(new FakeBackup($"pbs:backup/vm/{GoneVmId}/{NightStamp(now.AddDays(-days), skew)}", "pbs", GoneVmId,
                    now.AddDays(-days).ToUnixTimeSeconds() + skew, 8L << 30, "pbs-vm", "ancien-erp", false));
            }
        }

        if (Options.Showcase)
            SeedShowcaseHistory(now);
    }
}
