using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>Resource pools (GET/POST/PUT/DELETE /pools) and fake Metz cluster (seed 3: one pool per client).</summary>
public sealed partial class FakePveState
{
    /// <summary>Seed of the fake "Metz" cluster: the clients' VMs, placed in one pool per client.</summary>
    public const int MetzSeed = 3;

    /// <summary>
    ///     First three numbers of a network of the fake datacenter with seed <paramref name="seed" />: 10.0.(100 + n) for seed 1 (large
    ///     site), 172.(20 + graine).n for the others (medium sites).
    /// </summary>
    internal static string SiteNet(int seed, int third) => seed == 1
        ? string.Create(CultureInfo.InvariantCulture, $"10.0.{100 + third}")
        : string.Create(CultureInfo.InvariantCulture, $"172.{20 + seed}.{third}");

    /// <summary>
    ///     Clients of the fake Metz cluster: code (= pool) and legal name (= pool comment). Demo: "mistral" is disabled in the registry,
    ///     "opale" and "pleiade" are not in it yet (import), "kappa" and "lumiere" (last) are half deployed
    ///     (<see cref="FakeMetzClients.PartlyDeployed" />).
    /// </summary>
    internal static readonly (string Code, string Name)[] MetzClients =
    [
        ("acme", "ACME Industrie"), ("boreal", "Boréal Distribution"), ("citadel", "Citadelle Assurances"), ("delta", "Delta Santé"),
        ("eole", "Éole Énergie"), ("fjord", "Fjord Logistique"), ("granit", "Granit Matériaux"), ("horizon", "Horizon Mutuelle"),
        ("iris", "Iris Cosmétiques"), ("ondine", "Ondine Thermes"), ("sirocco", "Sirocco Textile"), ("mistral", "Mistral Hôtels"),
        ("opale", "Opale Immobilier"), ("pleiade", "Pléiade Éditions"), ("kappa", "Kappa BTP"), ("lumiere", "Lumière Optique")
    ];

    /// <summary>
    ///     Templates of the fake Metz cluster cloned by "Deploy a client": same names as <c>template_app</c> and <c>template_db</c> of
    ///     the Semaphore ".regles" environment; VMIDs outside the clients' ranges, outside the pools, disks on ceph-vm.
    /// </summary>
    internal static readonly (int VmId, string Name, string Role)[] MetzTemplates =
    [
        (9100, "tpl-win2022-app", "app"), (9101, "tpl-debian12-mariadb", "db")
    ];

    private readonly List<FakePool> _Pools = [];

    /// <summary>Does the simulated token have Pool.Audit (FAKEPVE_DENY does not remove it)?</summary>
    private bool PoolVisible() => !Options.DeniedPrivileges.Contains("Pool.Audit", StringComparer.Ordinal);

    /// <summary>Member storages of each pool (PUT /pools/{poolid} storage=…).</summary>
    private readonly Dictionary<string, SortedSet<string>> _PoolStorages = new(StringComparer.Ordinal);

    /// <summary>
    ///     GET /pools: like Proxmox (PVE 8.1 and later), list filtered by Pool.Audit, empty without an error for a token that does not have it; each
    ///     pool with its members (VMs and storages).
    /// </summary>
    internal List<Dictionary<string, object?>> Pools()
    {
        lock (_Lock)
            return PoolVisible()
                ? _Pools.Select(p => new Dictionary<string, object?> { ["poolid"] = p.Id, ["comment"] = p.Comment, ["members"] = PoolMembers(p.Id) }).ToList()
                : [];
    }

    /// <summary>Members of a pool in the /cluster/resources format: VMs and containers, then storages (one per node, like Proxmox).</summary>
    private List<Dictionary<string, object?>> PoolMembers(string pool) =>
    [
        .. _Guests.Where(g => g.Pool == pool).OrderBy(g => g.VmId).Select(g => new Dictionary<string, object?>
        {
            ["id"] = $"{g.Type}/{g.VmId}", ["type"] = g.Type, ["vmid"] = g.VmId, ["name"] = g.Name, ["node"] = g.Node, ["status"] = g.Status
        }),
        .. (_PoolStorages.GetValueOrDefault(pool) ?? []).SelectMany(s => _Nodes.Select(n => new Dictionary<string, object?>
        {
            ["id"] = $"storage/{n.Name}/{s}", ["type"] = "storage", ["storage"] = s, ["node"] = n.Name
        }))
    ];

    /// <summary>GET /pools/{poolid}: comment and members, in the format of the /cluster/resources entries; 403 without Pool.Audit.</summary>
    internal Dictionary<string, object?> Pool(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/pool/{id}", "Pool.Audit");
            Tick();
            var pool = FindPool(id);
            var now = DateTimeOffset.UtcNow;
            var members = _Guests.Where(g => g.Pool == pool.Id).OrderBy(g => g.VmId).Select(g => new Dictionary<string, object?>
            {
                ["id"] = $"{g.Type}/{g.VmId}", ["type"] = g.Type, ["vmid"] = g.VmId, ["name"] = g.Name, ["node"] = g.Node, ["status"] = g.Status,
                ["cpu"] = g.Status == "running" ? CpuOf(g) : 0, ["maxcpu"] = g.Cores, ["mem"] = g.Mem, ["maxmem"] = g.MaxMem, ["disk"] = 0,
                ["maxdisk"] = g.BootDiskSize, ["uptime"] = g.Status == "running" ? (long)(now - g.StartedAt).TotalSeconds : 0, ["template"] = g.Template ? 1 : 0
            }).ToList();
            members.AddRange(PoolMembers(pool.Id).Where(m => (string?)m["type"] == "storage"));
            return new Dictionary<string, object?> { ["comment"] = pool.Comment, ["members"] = members };
        }
    }

    internal void CreatePool(string? id, string? comment)
    {
        lock (_Lock)
        {
            if (string.IsNullOrEmpty(id) || !PoolIdRegex().IsMatch(id))
                throw new FakePveException(400, "poolid: value does not match the regex pattern");
            if (_Pools.Any(p => p.Id == id))
                throw new FakePveException(500, $"create pool failed: pool '{id}' already exists");
            _Pools.Add(new FakePool(id, comment ?? ""));
        }
    }

    /// <summary>
    ///     PUT /pools/{poolid}: <c>vms</c> (comma-separated list) added, or removed with <c>delete=1</c>; <c>allow-move=1</c>:
    ///     a VM from another pool is moved into it (otherwise refused).
    /// </summary>
    internal void UpdatePool(string id, string? comment, string? vms, bool delete, bool allowMove = false, string? storages = null)
    {
        lock (_Lock)
        {
            var pool = FindPool(id);
            // Like Proxmox: everything is checked before the first write (a refused call leaves no half-done update).
            var storageNames = (storages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var storage in storageNames)
                if (!delete && _Storages.All(s => s.Id != storage))
                    throw new FakePveException(500, $"update pools failed: storage '{storage}' does not exist");
            foreach (var text in (vms ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var vmid = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    ? value
                    : throw new FakePveException(400, "vms: invalid format");
                var member = _Guests.FirstOrDefault(g => g.VmId == vmid) ?? throw new FakePveException(500, $"update pools failed: no such VMID '{vmid}'");
                if (delete && member.Pool != pool.Id)
                    throw new FakePveException(500, $"update pools failed: VM {vmid} is not a pool member");
                if (!delete && member.Pool == pool.Id)
                    throw new FakePveException(500, $"update pools failed: VM {vmid} is already a pool member");
            }

            foreach (var storage in storageNames)
            {
                var set = _PoolStorages.TryGetValue(pool.Id, out var known) ? known : _PoolStorages[pool.Id] = new SortedSet<string>(StringComparer.Ordinal);
                if (delete)
                    set.Remove(storage);
                else
                    set.Add(storage);
            }

            if (comment is not null)
            {
                _Pools.Remove(pool);
                pool = pool with { Comment = comment };
                _Pools.Add(pool);
            }

            foreach (var text in (vms ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var vmid = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    ? value
                    : throw new FakePveException(400, "vms: invalid format");
                var guest = _Guests.FirstOrDefault(g => g.VmId == vmid) ?? throw new FakePveException(500, $"no such VMID '{vmid}'");
                if (delete)
                {
                    if (guest.Pool == pool.Id)
                        guest.Pool = null;
                }
                else if (guest.Pool is not null && guest.Pool != pool.Id && !allowMove)
                    throw new FakePveException(500, $"VM {vmid} belongs already to pool '{guest.Pool}'");
                else
                    guest.Pool = pool.Id;
            }
        }
    }

    internal void DeletePool(string id)
    {
        lock (_Lock)
        {
            var pool = FindPool(id);
            if (_Guests.Any(g => g.Pool == pool.Id) || _PoolStorages.GetValueOrDefault(pool.Id) is { Count: > 0 })
                throw new FakePveException(500, $"delete pool failed: pool '{id}' is not empty");
            _Pools.Remove(pool);
            _PoolStorages.Remove(pool.Id);
        }
    }

    private FakePool FindPool(string id) => _Pools.FirstOrDefault(p => p.Id == id) ?? throw new FakePveException(500, $"pool '{id}' does not exist");

    [GeneratedRegex("^[A-Za-z0-9.\\-_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PoolIdRegex();

    /// <summary>
    ///     Fake Metz cluster: for each client, an application server (Windows) and a MariaDB database (Debian), sometimes a web server, in the client's
    ///     pool. Deliberate gaps for the demo: a stopped VM, an old backup, a database without a backup; the disabled client has
    ///     its VMs stopped; a failed or in-progress deployment only has its application server (stopped; locked by the ongoing clone).
    /// </summary>
    private void SeedMetz(Random random, DateTimeOffset now)
    {
        for (var c = 0; c < MetzClients.Length; c++)
        {
            var (code, name) = MetzClients[c];
            _Pools.Add(new FakePool(code, name));
            var partial = FakeMetzClients.PartlyDeployed.Contains(code);
            var roles = partial ? new[] { "app" } : c % 3 == 0 ? new[] { "app", "db", "web" } : new[] { "app", "db" };
            for (var r = 0; r < roles.Length; r++)
            {
                var vmid = 5000 + c * 10 + r;
                var role = roles[r];
                var windows = role == "app";
                var stopped = partial || code == FakeMetzClients.Disabled || (code == "delta" && role == "web");
                var guest = new FakeGuest
                {
                    VmId = vmid, Type = "qemu", Node = _Nodes[(c + r) % _Nodes.Count].Name, Pool = code,
                    Status = stopped ? "stopped" : "running", StartedAt = now.AddHours(-random.Next(24, 2000)),
                    Lock = code == FakeMetzClients.Deploying ? "clone" : null
                };
                guest.Config["name"] = $"{code}-{role}-01";
                guest.Config["cores"] = windows ? "4" : "2";
                guest.Config["sockets"] = "1";
                guest.Config["memory"] = (windows ? 8192 : role == "db" ? 8192 : 4096).ToString(CultureInfo.InvariantCulture);
                guest.Config["ostype"] = windows ? "win11" : "l26";
                guest.Config["onboot"] = "1";
                guest.Config["agent"] = "1";
                guest.Config["scsihw"] = "virtio-scsi-single";
                guest.Config["scsi0"] = $"ceph-vm:vm-{vmid}-disk-0,iothread=1,size={(windows ? 120 : 80)}G";
                guest.Config["net0"] = $"virtio=BC:24:11:{MetzSeed:X2}:{c:X2}:{r:X2},bridge=vmbr0,firewall=1,tag={200 + c}";
                guest.Config["tags"] = $"client;{code};{(role switch { "app" => "app", "db" => "mariadb", _ => "web" })}";
                guest.Config["description"] = $"{name} — {(role switch { "app" => "serveur d'application", "db" => "base MariaDB", _ => "serveur web" })}";
                _Guests.Add(guest);
                // Delta Santé's web server was turned off 2 h ago (client page: "stopped 2 h ago", history: by whom).
                if (code == "delta" && role == "web")
                    PastTask(guest.Node, "qmshutdown", Id(vmid), "sophie.laurent@pve", now.AddHours(-2), 20, true, $"shutdown VM {vmid}");

                // Nightly backup, except Fjord's database and an unfinished deployment; Boréal's is 9 days old.
                if ((code == "fjord" && role == "db") || partial)
                    continue;
                var age = code == "boreal" ? 9 : 1;
                var skew = FakeBackupPlan.NamespaceSkew(PbsNamespace);
                _Backups.Add(new FakeBackup($"pbs:backup/vm/{vmid}/{NightStamp(now.AddDays(-age), skew)}", "pbs", vmid, now.AddDays(-age).ToUnixTimeSeconds() + skew,
                    guest.DiskSize / 5, "pbs-vm", $"Sauvegarde nocturne {name}", false));
            }
        }

        _Ha.Add(new FakeHaResource { Sid = "vm:5000", State = "started", Group = "clients" });
        _Ha.Add(new FakeHaResource { Sid = "vm:5001", State = "started", Group = "clients" });

        // Templates of the deployment rules, on the first node; ceph-vm is shared: a clone can go to another node.
        foreach (var (vmid, name, role) in MetzTemplates)
        {
            var windows = role == "app";
            var template = new FakeGuest { VmId = vmid, Type = "qemu", Node = _Nodes[0].Name, Status = "stopped", Template = true };
            template.Config["name"] = name;
            template.Config["template"] = "1";
            template.Config["cores"] = windows ? "4" : "2";
            template.Config["sockets"] = "1";
            template.Config["memory"] = "8192";
            template.Config["ostype"] = windows ? "win11" : "l26";
            template.Config["agent"] = "1";
            template.Config["scsihw"] = "virtio-scsi-single";
            template.Config["scsi0"] = $"ceph-vm:base-{vmid}-disk-0,iothread=1,size={(windows ? 120 : 80)}G";
            template.Config["net0"] = $"virtio=BC:24:11:{MetzSeed:X2}:F0:{vmid % 100:X2},bridge=vmbr0,firewall=1";
            template.Config["tags"] = "template";
            template.Config["description"] = $"Template « Déployer un client » — {FakeMetzClients.RoleLabel(role)}";
            _Guests.Add(template);
        }
    }

    /// <summary>
    ///     Sets (or removes, <paramref name="lockName" /> null) a lock on a VM or a template, like a running backup ("backup"):
    ///     the tests make a clone fail on the Proxmox side without an API endpoint that does not exist in Proxmox.
    /// </summary>
    internal void SetLock(int vmId, string? lockName, bool refusePlan = false)
    {
        lock (_Lock)
        {
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId) ?? throw new FakePveException(500, $"VM {vmId} does not exist");
            (guest.Lock, guest.LockRefusesPlan) = (lockName, refusePlan && lockName is not null);
        }
    }

    /// <summary>"unlock &lt;vmid&gt;" of the SSH key: lock removed from a VM of the node; absent from the node, refused as by the script.</summary>
    internal (int Exit, List<string> Output) Unlock(string node, string argument)
    {
        lock (_Lock)
        {
            if (argument.Length is 0 or > 9 || argument[0] == '0' || !int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
                return (2, [$"commande refusée : unlock {argument}"]);
            if (_Guests.FirstOrDefault(g => g.VmId == vmId && g.Node == node) is not { } guest)
                return (3, [$"VM {vmId} absente de {node}"]);
            (guest.Lock, guest.LockRefusesPlan) = (null, false);
            return (0, [$"unlocked={vmId}"]);
        }
    }
}

internal sealed record FakePool(string Id, string Comment);

/// <summary>/pools routes of the fake Proxmox (real format: <c>{ data }</c>, members like /cluster/resources).</summary>
internal static class FakePvePoolsApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/pools", () => FakePveApp.Data(state.Pools()));
        api.MapGet("/pools/{poolid}", (string poolid) => FakePveApp.Data(state.Pool(poolid)));
        api.MapPost("/pools", async (HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.CreatePool(form.GetValueOrDefault("poolid"), form.GetValueOrDefault("comment"));
            return FakePveApp.Data(null);
        });
        api.MapPut("/pools/{poolid}", async (string poolid, HttpRequest request) =>
        {
            var form = await FakePveApp.FormAsync(request);
            state.UpdatePool(poolid, form.GetValueOrDefault("comment"), form.GetValueOrDefault("vms"),
                form.TryGetValue("delete", out var delete) && delete is "1" or "true",
                form.TryGetValue("allow-move", out var move) && move is "1" or "true", form.GetValueOrDefault("storage"));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/pools/{poolid}", (string poolid) =>
        {
            state.DeletePool(poolid);
            return FakePveApp.Data(null);
        });
    }
}
