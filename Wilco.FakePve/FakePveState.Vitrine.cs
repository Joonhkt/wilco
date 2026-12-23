using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Lively demo (FAKEPVE_DEMO=1, <see cref="FakePveOptions.LiveDemo" />): tags derived from VM names and almost all nodes up to date.
///     Disabled by default: the tests keep the minimal set of the fake Proxmox.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>
    ///     Set of the lively demo, set once after the base set (no effect outside the demo; Metz keeps its client tags). With the presentable
    ///     demo (<see cref="FakePveOptions.Showcase" />), its 48 h history is kept: only the Paris backup failure goes away.
    /// </summary>
    private void SeedLiveDemo()
    {
        if (!Options.LiveDemo)
            return;
        if (Options.Seed != MetzSeed)
        {
            TagFromNames();
            AddressStoppedVms();
        }

        if (Options.Seed == 1)
            ProductionHa();
        if (Options.Seed == MetzSeed)
            CloneInProgress();
        if (Options.Seed == 2)
            OvercommitRam();
        if (!Options.Showcase)
            SeedTaskHistory();
        else if (Options.Seed != MetzSeed)
            _Tasks.RemoveAll(t => t is { Type: "vzdump", ExitStatus: "job errors" });
    }

    /// <summary>Paris: HA protects production VMs (monitoring 105, backups 106, reverse proxy 201), not the development VM 101.</summary>
    private static readonly string[] ProductionHaSids = ["vm:106", "ct:201"];

    private void ProductionHa()
    {
        _Ha.RemoveAll(h => h.Sid == "vm:101");
        foreach (var sid in ProductionHaSids.Where(sid => _Guests.Any(g => g.Sid == sid) && _Ha.All(h => h.Sid != sid)))
            _Ha.Add(new FakeHaResource { Sid = sid, State = "started", Group = "prod" });
    }

    /// <summary>
    ///     Metz: the clone of the client being deployed is still running (qmclone task of the template, started by Semaphore), hence the
    ///     "clone" lock on its server. It finishes ten minutes after it started (lock released): never "In progress" forever in the demo.
    /// </summary>
    private void CloneInProgress()
    {
        if (_Guests.FirstOrDefault(g => g.Lock == "clone") is not { } target)
            return;
        var source = _Guests.FirstOrDefault(g => g.Template)?.VmId ?? target.VmId;
        var pid = ++_Pid;
        var start = DateTimeOffset.UtcNow.AddMinutes(-4);
        var task = new FakeTask
        {
            Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{target.Node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:qmclone:{source}:semaphore@pve:"),
            Node = target.Node, Type = "qmclone", Id = Id(source), User = "semaphore@pve", Start = start, End = start.AddMinutes(10),
            Effect = () => target.Lock = null
        };
        task.Log.Add($"create full clone of drive scsi0 (ceph-vm:base-{source}-disk-0)");
        _Tasks.Add(task);
    }

    /// <summary>
    ///     Lyon (test cluster): the largest running VM of the last node gets enough configured RAM, with a balloon at its former
    ///     size (its used RAM does not change), for the assigned RAM of the node's running VMs to exceed its RAM by 10%: Health
    ///     shows the "Assigned RAM of a node" alert.
    /// </summary>
    private void OvercommitRam()
    {
        if (_Nodes.Count == 0)
            return;
        var node = _Nodes[^1];
        var running = _Guests.Where(g => g is { Type: "qemu", Template: false, Status: "running" } && g.Node == node.Name).ToList();
        if (running.Count == 0)
            return;
        var largest = running.Where(g => g.Pool is null).DefaultIfEmpty(running[0]).OrderByDescending(g => g.MaxMem).ThenBy(g => g.VmId).First();
        const long gib = 1L << 30;
        var missing = node.MaxMem * 11 / 10 - running.Sum(g => g.MaxMem);
        if (missing <= 0)
            return;
        var memory = largest.MaxMem + (missing + 4 * gib - 1) / (4 * gib) * 4 * gib;
        largest.Config["balloon"] = (largest.MaxMem >> 20).ToString(CultureInfo.InvariantCulture);
        largest.Config["memory"] = (memory >> 20).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Stopped VMs with a fixed address (cloud-init): the inventory shows their IP, like that of running VMs.</summary>
    private void AddressStoppedVms()
    {
        foreach (var g in _Guests.Where(g => g is { Type: "qemu", Template: false, Status: "stopped" } && !g.Config.ContainsKey("ipconfig0")))
            g.Config["ipconfig0"] = $"ip={FakeIp(g)}/24";
    }

    /// <summary>
    ///     24 h history: night backups of each running VM (spread out, varied durations), package update, a
    ///     migration and a snapshot by people, a test shutdown and start, a backup in progress (Paris); the backup
    ///     failure of the base set is only kept on Metz, if it exists there (at most one failure).
    /// </summary>
    private void SeedTaskHistory()
    {
        if (Options.Seed != MetzSeed)
            _Tasks.RemoveAll(t => t is { Type: "vzdump", ExitStatus: "job errors" });
        var failed = _Tasks.Where(t => t.Type == "vzdump").Select(t => t.Id).ToHashSet(StringComparer.Ordinal);

        var now = DateTimeOffset.UtcNow;
        var night = now.AddHours(-(10 + Options.Seed)).AddMinutes(-7 * Options.Seed);
        var running = _Guests.Where(g => g is { Template: false, Status: "running" }).OrderBy(g => g.VmId).ToList();
        for (var i = 0; i < running.Count; i++)
        {
            var g = running[i];
            if (failed.Contains(Id(g.VmId)))
                continue;
            var seconds = 35 + (g.VmId * 37 + Options.Seed * 11) % 325;
            PastTask(g.Node, "vzdump", Id(g.VmId), "root@pam", night.AddMinutes(i * 6 + g.VmId % 4), seconds,
                $"INFO: starting new backup job: vzdump {g.VmId} --storage pbs --mode snapshot",
                $"INFO: Finished Backup of VM {g.VmId} ({Seconds(seconds)})");
        }

        foreach (var (node, index) in _Nodes.Select((n, index) => (n.Name, index)))
            PastTask(node, "aptupdate", "", "root@pam", now.AddHours(-(5 + index)).AddMinutes(-13 * Options.Seed), 18 + index * 4, "starting apt-get update");

        string[] people = ["marc.dupuis@pve", "sophie.laurent@pve", "julie.martin@pve"];
        var person = people[(Options.Seed - 1) % people.Length];
        if (running.Count > 2 && _Nodes.Count > 1)
        {
            var moved = running[1];
            PastTask(moved.Node, moved.Type == "lxc" ? "vzmigrate" : "qmigrate", Id(moved.VmId), person, now.AddHours(-4).AddMinutes(-Options.Seed * 9), 142,
                $"starting migration of VM {moved.VmId} to node '{_Nodes.First(n => n.Name != moved.Node).Name}'");
            var snap = running[2];
            PastTask(snap.Node, snap.Type == "lxc" ? "vzsnapshot" : "qmsnapshot", Id(snap.VmId), people[Options.Seed % people.Length],
                now.AddHours(-2).AddMinutes(-Options.Seed * 5), 6, "snapshot 'avant-maj'");
        }

        if (_Guests.FirstOrDefault(g => !g.Template && g.Name.Contains("test", StringComparison.Ordinal)) is { } test)
        {
            PastTask(test.Node, "qmshutdown", Id(test.VmId), person, now.AddHours(-7), 21, $"shutdown VM {test.VmId}");
            PastTask(test.Node, "qmstart", Id(test.VmId), person, now.AddHours(-1).AddMinutes(-Options.Seed * 4), 3, $"start VM {test.VmId}");
        }

        // A backup in progress (progress bar of the Tasks page and of the "In progress" widget): on Paris only.
        if (Options.Seed == 1 && running.LastOrDefault() is { } big)
        {
            var pid = ++_Pid;
            var start = now.AddMinutes(-6);
            var task = new FakeTask
            {
                Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{big.Node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:vzdump:{big.VmId}:root@pam:"),
                Node = big.Node, Type = "vzdump", Id = Id(big.VmId), User = "root@pam", Start = start, End = start.AddMinutes(40)
            };
            task.Log.Add($"INFO: starting new backup job: vzdump {big.VmId} --storage pbs --mode snapshot");
            _Tasks.Add(task);
        }
    }

    private static string Id(int vmId) => vmId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Task finished without error, in the Proxmox UPID format.</summary>
    private void PastTask(string node, string type, string id, string user, DateTimeOffset start, int seconds, params string[] log) =>
        PastTask(node, type, id, user, start, seconds, false, log);

    private void PastTask(string node, string type, string id, string user, DateTimeOffset start, int seconds, bool pinned, params string[] log)
    {
        var pid = ++_Pid;
        var task = new FakeTask
        {
            Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:{type}:{id}:{user}:"),
            Node = node, Type = type, Id = id, User = user, Start = start, End = start.AddSeconds(seconds), Finished = true, ExitStatus = "OK", Pinned = pinned
        };
        task.Log.AddRange(log);
        _Tasks.Add(task);
    }

    /// <summary>
    ///     Tags consistent with the name: dev, recette, ci, test, obsolete, otherwise prod (Paris) or lab (Lyon); windows in addition for a Windows
    ///     VM or template. A template has no other tag (its badge says so); 108 keeps four tags ("+2" of the inventory). The VMs of a pool
    ///     (labo) keep theirs.
    /// </summary>
    private void TagFromNames()
    {
        foreach (var g in _Guests.Where(g => g.Pool is null))
        {
            // pfSense gateway: its configuration is backed up by the firewall itself.
            if (g.VmId == GatewayVmId)
            {
                g.Config["tags"] = "passerelle;nobackup";
                continue;
            }

            var name = g.Name;
            var windows = name.Contains("win", StringComparison.Ordinal);
            if (g.Template)
            {
                if (windows)
                    g.Config["tags"] = "windows";
                else
                    g.Config.Remove("tags");
                continue;
            }

            var tags = new List<string>
            {
                name switch
                {
                    _ when name.Contains("dev-", StringComparison.Ordinal) => "dev",
                    _ when name.Contains("staging", StringComparison.Ordinal) => "recette",
                    _ when name.Contains("ci-runner", StringComparison.Ordinal) => "ci",
                    _ when name.Contains("test", StringComparison.Ordinal) || name.Contains("sandbox", StringComparison.Ordinal) => "test",
                    _ when name.Contains("old-", StringComparison.Ordinal) => "obsolete",
                    _ => Options.Seed == 1 ? "prod" : "lab"
                }
            };
            if (windows)
                tags.Add("windows");
            if (g.VmId == 108)
                tags.AddRange(["app", "api", "nightly"]);
            g.Config["tags"] = string.Join(';', tags.Distinct());
        }
    }

    /// <summary>Pending updates of the lively demo: a few packages on the first node of Paris and Lyon, the others up to date.</summary>
    private List<Dictionary<string, object?>> LiveDemoUpdates(int index) => (Options.Seed, index) switch
    {
        (1, 0) =>
        [
            Update("pve-manager", "9.0.10", "9.0.11", "Proxmox Virtual Environment Management Tools"),
            Update("libpve-common-perl", "9.0.6", "9.0.7", "Proxmox Project's Common Perl Code"),
            Update("openssl", "3.5.1-1", "3.5.1-1+deb13u1", "Secure Sockets Layer toolkit - cryptographic utility", "trixie-security")
        ],
        (2, 0) =>
        [
            Update("pve-manager", "9.0.10", "9.0.11", "Proxmox Virtual Environment Management Tools"),
            Update("libpve-common-perl", "9.0.6", "9.0.7", "Proxmox Project's Common Perl Code")
        ],
        _ => []
    };

    private static Dictionary<string, object?> Update(string name, string old, string version, string title, string origin = "Proxmox") =>
        new() { ["Package"] = name, ["OldVersion"] = old, ["Version"] = version, ["Title"] = title, ["Origin"] = origin, ["Priority"] = "optional" };
}
