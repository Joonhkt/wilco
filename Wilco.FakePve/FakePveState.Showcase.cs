using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Presentable demo (<see cref="FakePveOptions.Showcase" />, docker-compose.yml (profil demo) only): servers with specifications specific to
///     each cluster, metrics specific to each node and each VM (day / night rhythm, night peaks during the backups, last
///     point equal to the current value), local storages filled differently from one node to the next, Lyon without Ceph (local ZFS and NFS),
///     backups aligned with the fake PBS (<see cref="FakeBackupPlan" />), snapshots and 48 h task history. The tests keep
///     the base set.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Shared storage of the VM disks: NFS in Lyon in the presentable demo (no Ceph), Ceph elsewhere.</summary>
    private string SharedVmStorage => Options.Showcase && Options.Seed == 2 ? "nfs-lab" : "ceph-vm";

    /// <summary>Processor and memory of the cluster's servers: model, sockets, cores per socket, frequency, RAM.</summary>
    private (string Model, int Sockets, int CoresPerSocket, string Mhz, long Memory) ServerSpec => Options.Seed switch
    {
        1 => ("AMD EPYC 9354P 32-Core Processor", 1, 32, "3250.000", 256L << 30),
        2 => ("Intel(R) Xeon(R) Silver 4314 CPU @ 2.40GHz", 2, 16, "2400.000", 128L << 30),
        _ => ("AMD EPYC 7443P 24-Core Processor", 1, 24, "2850.000", 192L << 30)
    };

    /// <summary>
    ///     Node of the presentable demo: threads and RAM of the server model, system disk 12 to 41% full depending on the node, load specific
    ///     to each node (RAM outside VMs, <see cref="ShowcaseBaseMemPercent" />).
    /// </summary>
    private FakeNode ShowcaseNode(string name, string ip, DateTimeOffset started, int index)
    {
        var spec = ServerSpec;
        const long disk = 128L << 30;
        var memory = Options.NodeMemoryGb != 64 ? (long)Options.NodeMemoryGb << 30 : spec.Memory;
        return new FakeNode
        {
            Name = name, Ip = ip, StartedAt = started, Cores = spec.Sockets * spec.CoresPerSocket * 2, MaxMem = memory,
            BaseMem = memory * ShowcaseBaseMemPercent(index) / 100, MaxDisk = disk, Disk = disk * (12 + (index * 13 + Options.Seed * 7) % 30) / 100
        };
    }

    /// <summary>
    ///     RAM of a node outside VMs (ZFS cache, Ceph, services), in %: loads varied from one node to the next, one Paris node around 65%; Lyon
    ///     low, the demo Lab is added to it at startup.
    /// </summary>
    private int ShowcaseBaseMemPercent(int index) => (Options.Seed, index % 3) switch
    {
        (1, 0) => 30,
        (1, 1) => 62,
        (1, _) => 18,
        (2, 0) => 4,
        (2, 1) => 6,
        (2, _) => 10,
        (_, 0) => 14,
        (_, 1) => 22,
        _ => 8
    };

    /// <summary>
    ///     Storages of the presentable demo: "pbs" at the usage of the "backups" datastore of the fake PBS (14 TiB of 24), nfs-backup at 41%;
    ///     Lyon without Ceph (local-zfs and nfs-lab); Metz Ceph less full than the Paris one.
    /// </summary>
    private void ShowcaseStorages()
    {
        void Replace(string id, FakeStorage storage)
        {
            var index = _Storages.FindIndex(s => s.Id == id);
            if (index >= 0)
                _Storages[index] = storage;
        }

        Replace("pbs", new FakeStorage { Id = "pbs", Type = "pbs", Shared = true, Content = "backup", Total = 24L << 40, Used = 14L << 40 });
        Replace("nfs-backup", new FakeStorage { Id = "nfs-backup", Type = "nfs", Shared = true, Content = "backup,iso", Total = 30L << 40, Used = (123L << 40) / 10 });
        if (Options.Seed == MetzSeed)
        {
            Replace("ceph-vm", new FakeStorage { Id = "ceph-vm", Type = "rbd", Shared = true, Content = "images,rootdir", Total = 13L << 40, Used = 5L << 40 });
            Replace("ceph-bulk", new FakeStorage { Id = "ceph-bulk", Type = "rbd", Shared = true, Content = "images", Total = 15L << 40, Used = 7L << 40 });
        }

        if (Options.Seed != 2)
            return;
        _Storages.RemoveAll(s => s.Type == "rbd");
        _Storages.Insert(2, new FakeStorage { Id = "local-zfs", Type = "zfspool", Content = "images,rootdir", Total = 1700L << 30, Used = 560L << 30 });
        _Storages.Insert(3, new FakeStorage { Id = "nfs-lab", Type = "nfs", Shared = true, Content = "images,rootdir,iso", Total = 8L << 40, Used = (29L << 40) / 10 });
    }

    /// <summary>Usage of a storage as seen from a node: in the presentable demo, a local storage (local, local-lvm…) fills differently per node.</summary>
    private long UsedOn(FakeStorage s, string node)
    {
        if (!Options.Showcase || s.Shared || s.Nodes is not null)
            return s.Used;
        var index = Math.Max(0, _Nodes.FindIndex(n => n.Name == node));
        var percent = 70 + (index * 37 + Options.Seed * 11) % 60;
        return Math.Min(s.Total * 92 / 100, s.Used * percent / 100);
    }

    /// <summary>CPU of a VM according to its role: busy CI runners, sustained SQL database, most below 15%.</summary>
    private static double ShowcaseCpu(FakeGuest g) => g.Name switch
    {
        var n when n.Contains("ci-runner", StringComparison.Ordinal) => g.VmId % 2 == 0 ? 0.71 : 0.58,
        var n when n.Contains("sql", StringComparison.Ordinal) => 0.34,
        var n when n.Contains("-web-", StringComparison.Ordinal) && !n.StartsWith("dev-", StringComparison.Ordinal) => 0.27,
        var n when n.Contains("-app-", StringComparison.Ordinal) => 0.21,
        var n when n.Contains("-db-", StringComparison.Ordinal) => 0.16,
        _ => Math.Round(0.02 + g.VmId * 53 % 13 / 100.0, 3)
    };

    /// <summary>IOPS (read + write) of a VM according to its role: from 40 (web server) to 850 (SQL database).</summary>
    private static double ShowcaseIops(FakeGuest g) => g.Name switch
    {
        var n when n.Contains("sql", StringComparison.Ordinal) => 850,
        var n when n.Contains("-db-", StringComparison.Ordinal) => 380,
        var n when n.Contains("-web-", StringComparison.Ordinal) && !n.StartsWith("dev-", StringComparison.Ordinal) => 300,
        var n when n.Contains("ci-runner", StringComparison.Ordinal) => 240,
        var n when n.Contains("-app-", StringComparison.Ordinal) => 160,
        var n when n.Contains("web", StringComparison.Ordinal) || n.Contains("front", StringComparison.Ordinal) || n.Contains("proxy", StringComparison.Ordinal) => 45,
        _ => 40 + g.VmId % 7 * 20
    };

    /// <summary>Base rates of a VM according to its role (bytes/s): disk IO, network.</summary>
    private static (double Disk, double Net) RoleRates(FakeGuest g) => g.Name switch
    {
        var n when n.Contains("sql", StringComparison.Ordinal) => (9e6, 0.9e6),
        var n when n.Contains("-db-", StringComparison.Ordinal) => (4e6, 0.7e6),
        var n when n.Contains("-web-", StringComparison.Ordinal) && !n.StartsWith("dev-", StringComparison.Ordinal) => (3.5e6, 1.1e6),
        var n when n.Contains("ci-runner", StringComparison.Ordinal) => (3e6, 1.5e6),
        var n when n.Contains("-app-", StringComparison.Ordinal) => (1.5e6, 1.2e6),
        var n when n.Contains("web", StringComparison.Ordinal) || n.Contains("proxy", StringComparison.Ordinal) => (0.4e6, 2.5e6),
        _ => (0.8e6, 0.3e6)
    };

    /// <summary>
    ///     History of a VM (rrddata): smooth walk specific to the VM, day / night rhythm, small CPU peaks, disk read peak during
    ///     its night backup; the last point is the current value (that of the tiles of the page).
    /// </summary>
    private List<object> ShowcaseRrd(FakeGuest g, string timeframe)
    {
        var step = RrdStep(timeframe);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / step * step;
        var running = g.Status != "stopped";
        var cpuNow = running ? CpuOf(g) : 0;
        var (diskBase, netBase) = RoleRates(g);
        var backup = FakeBackupPlan.MinuteOfDay(g.VmId) * 60;
        var scale = Math.Max(2700.0, step * 3.0);
        var points = new List<object>();
        for (var i = 69; i >= 0; i--)
        {
            var time = now - i * step;
            var day = DayFactor(time);
            var spike = Hash01(g.VmId * 7, time / step) > 0.94 ? 0.6 : 0;
            var cpu = !running ? 0 : i == 0 ? cpuNow : Math.Clamp(cpuNow * ((0.55 + 0.7 * Smooth(g.VmId, time / scale)) * day + spike), 0.004, 1);
            var backupShare = running ? Overlap(time, step, backup, 40 * 60) : 0;
            points.Add(new Dictionary<string, object?>
            {
                ["time"] = time, ["cpu"] = Math.Round(cpu, 4), ["maxcpu"] = g.Cores,
                ["mem"] = !running ? 0 : i == 0 ? g.Mem : g.Mem * (0.9 + 0.1 * Smooth(g.VmId + 505, time / 7200.0)), ["maxmem"] = g.MaxMem,
                ["netin"] = running ? netBase * (0.3 + 1.4 * Smooth(g.VmId + 303, time / scale)) * day : 0,
                ["netout"] = running ? netBase * 0.6 * (0.3 + 1.4 * Smooth(g.VmId + 404, time / scale)) * day : 0,
                ["diskread"] = running ? diskBase * (0.4 + 1.2 * Smooth(g.VmId + 101, time / scale)) * day + 145e6 * backupShare : 0,
                ["diskwrite"] = running ? diskBase * 0.55 * (0.4 + 1.2 * Smooth(g.VmId + 202, time / scale)) * day : 0,
                // Proxmox VE 9: CPU pressure (PSI "some", % of time), which follows the CPU usage and rises with the peaks.
                ["pressurecpusome"] = running ? Math.Round(cpu * 12 + spike * 25, 2) : null
            });
        }

        return points;
    }

    /// <summary>
    ///     History of a node (rrddata): CPU peak at a time specific to the node, IO wait of 0.5 to 4% (peak during the night
    ///     backups), swap and system disk of the node; the last point is the current value (node status).
    /// </summary>
    private List<Dictionary<string, object?>> ShowcaseNodeRrd(string node, string timeframe)
    {
        var index = _Nodes.FindIndex(n => n.Name == node);
        var n = _Nodes[index];
        var guests = _Guests.Where(g => g.Node == node).ToList();
        var cpuNow = n.Online ? 0.05 + guests.Where(g => g.Status == "running").Sum(g => CpuOf(g) * g.Cores) / n.Cores : 0;
        var memNow = n.Online ? n.BaseMem + guests.Sum(g => g.Mem) : 0;
        var step = RrdStep(timeframe);
        var nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var now = nowSeconds / step * step;
        var peak = (index % 3 switch { 0 => 0.5, 1 => 8.25, _ => 14.67 } + (Options.Seed - 1) * 0.75) * 3600;
        var seed = Options.Seed * 31 + index;
        var swap = ShowcaseSwap(index);
        var scale = Math.Max(3600.0, step * 3.0);
        var points = new List<Dictionary<string, object?>>();
        for (var i = 69; i >= 0; i--)
        {
            var time = now - i * step;
            var day = DayFactor(time);
            var bump = Bump(time, peak, Math.Max(1800, step / 2));
            var cpu = i == 0 ? cpuNow : Math.Clamp(cpuNow * (0.6 + 0.6 * Smooth(seed, time / scale)) * (0.7 + 0.3 * day) + 0.32 * bump, 0, 1);
            var backups = Overlap(time, step, 0, 160 * 60);
            points.Add(new Dictionary<string, object?>
            {
                ["time"] = time, ["cpu"] = n.Online ? Math.Round(cpu, 4) : null, ["maxcpu"] = n.Cores,
                ["memused"] = n.Online ? (i == 0 ? memNow : memNow * (0.93 + 0.07 * Smooth(seed + 7, time / scale))) : null, ["memtotal"] = n.MaxMem,
                ["loadavg"] = n.Online ? Math.Round(n.Cores * cpu, 2) : null,
                ["iowait"] = n.Online ? Math.Round(ShowcaseIoWait(index, i == 0 ? nowSeconds : time), 4) : null,
                ["netin"] = n.Online ? 1.5e6 * (0.4 + 1.2 * Smooth(seed + 11, time / scale)) * day : null,
                ["netout"] = n.Online ? 0.9e6 * (0.4 + 1.2 * Smooth(seed + 13, time / scale)) * day + 90e6 * backups : null,
                ["rootused"] = n.Disk, ["roottotal"] = n.MaxDisk,
                ["swapused"] = n.Online ? Math.Round(swap * (0.9 + 0.2 * Smooth(seed + 17, time / scale))) : null, ["swaptotal"] = 8L << 30
            });
        }

        return points;
    }

    /// <summary>IO wait of a node (fraction): from 0.5 to 2% during the day, up to 4% during the night backups (00:00 to 02:40 UTC).</summary>
    private double ShowcaseIoWait(int index, long time)
    {
        var seed = Options.Seed * 13 + index;
        var backups = Overlap(time, 60, 0, 160 * 60);
        return 0.005 + 0.003 * index + 0.002 * Options.Seed + 0.004 * Smooth(seed, time / 2400.0) + 0.025 * backups * (0.7 + 0.3 * Smooth(seed + 1, time / 900.0));
    }

    /// <summary>Swap used by a node: from 0 to 1.2 GiB depending on the node.</summary>
    private long ShowcaseSwap(int index) => (long)((index * 0.45 + Options.Seed * 0.13) % 1.25 * (1L << 30));

    /// <summary>Step in seconds of the PVE and PBS rrddata for a period (hour by default: one minute).</summary>
    internal static int RrdStep(string? timeframe) => timeframe switch { "day" => 1800, "week" => 10800, "month" => 43200, "year" => 604800, _ => 60 };

    /// <summary>Activity according to the time (UTC): 0.5 at night, 1 around noon.</summary>
    private static double DayFactor(long time)
    {
        var hour = time % 86400 / 3600.0;
        return 0.5 + 0.5 * Math.Max(0, Math.Sin((hour - 5.5) / 13.0 * Math.PI));
    }

    /// <summary>Bell-shaped peak around a time of day (seconds since midnight UTC).</summary>
    private static double Bump(long time, double peakSecond, double sigma)
    {
        var distance = Math.Abs(time % 86400 - peakSecond);
        distance = Math.Min(distance, 86400 - distance);
        return Math.Exp(-distance * distance / (2 * sigma * sigma));
    }

    /// <summary>Share of the interval [time, time + step[ covered by the daily window [start, start + length[ (seconds since midnight UTC).</summary>
    private static double Overlap(long time, int step, int start, int length)
    {
        if (step >= 86400)
            return 0;
        var from = time % 86400;
        var to = from + step;
        double covered = 0;
        foreach (var offset in new[] { -86400L, 0L, 86400L })
            covered += Math.Max(0, Math.Min(to, start + length + offset) - Math.Max(from, start + offset));
        return Math.Clamp(covered / step, 0, 1);
    }

    /// <summary>Smooth, stable noise (same value for the same instant at every read), from 0 to 1.</summary>
    private static double Smooth(int seed, double x)
    {
        var floor = Math.Floor(x);
        var f = x - floor;
        var u = f * f * (3 - 2 * f);
        return Hash01(seed, (long)floor) * (1 - u) + Hash01(seed, (long)floor + 1) * u;
    }

    private static double Hash01(int seed, long value)
    {
        unchecked
        {
            var h = (ulong)(seed * 73856093L ^ value * 19349663L);
            h ^= h >> 33;
            h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33;
            h *= 0xc4ceb9fe1a85ec53UL;
            h ^= h >> 33;
            return (h >> 11) * (1.0 / (1UL << 53));
        }
    }

    // ------------------------------------------------------------------ historique

    /// <summary>
    ///     Backups, snapshots and tasks of the presentable demo: the backups of the plan shared with the fake PBS, one vzdump task per VM
    ///     for the last two nights (Paris VM 106 failing), a manual backup in progress, "avant-maj" snapshots with their
    ///     task, two migrations, a reboot, the apt updates of each node and a failed shutdown in Lyon.
    /// </summary>
    private void SeedShowcaseHistory(DateTimeOffset now)
    {
        _Backups.Clear();
        _Tasks.Clear();
        foreach (var g in _Guests)
            g.Snapshots.Clear();

        var ns = PbsNamespace;
        foreach (var g in _Guests.Where(g => !g.Template && FakeBackupPlan.Covers(ns, g.VmId)))
        {
            if (FakeBackupPlan.StaleDays(ns, g.VmId) is not { } stale)
                continue;
            var kind = g.Type == "lxc" ? "ct" : "vm";
            var times = FakeBackupPlan.Times(g.VmId, stale, now, ns);
            for (var i = 0; i < times.Count; i++)
            {
                var size = FakeBackupPlan.Size(g.VmId, i) / (kind == "ct" ? 4 : 1);
                _Backups.Add(new FakeBackup($"pbs:backup/{kind}/{g.VmId}/{times[i].UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}",
                    "pbs", g.VmId, times[i].ToUnixTimeSeconds(), size, "pbs-" + kind, g.Name, false));
            }

            if (stale == 0)
            {
                foreach (var at in times.Take(2))
                    History(g.Node, "vzdump", g.VmId, "root@pam", at.AddSeconds(-40), TimeSpan.FromSeconds(140 + g.VmId * 17 % 300), "OK", BackupLog(g, at));
            }
        }

        // Paris: the backup of VM 106 fails (inconsistent PBS group owner; log completed by SeedPbs).
        if (Options.Seed == 1 && _Guests.FirstOrDefault(g => g.VmId == PbsOwnerMismatchVmId) is { } refused)
            History(refused.Node, "vzdump", refused.VmId, "root@pam", FakeBackupPlan.Times(refused.VmId, 0, now)[0], TimeSpan.FromSeconds(4), "job errors");

        SeedPlannerHistory(now);
        SeedShowcaseSnapshots(now);
        SeedShowcaseOperations(now);
        SeedShowcaseNotes();
    }

    /// <summary>Notes (Proxmox description) of a few Paris and Lyon VMs; the clients' ones already have theirs.</summary>
    private void SeedShowcaseNotes()
    {
        if (Options.Seed == MetzSeed)
            return;
        var notes = new Dictionary<int, string>
        {
            [100] = "SQL Server 2022 de développement.\nSnapshot avant chaque mise à jour.",
            [101] = "Front web de développement (IIS).\nContact : Julie Martin.",
            [102] = "Recette applicative avant mise en production.\nValidée par Sophie Laurent.",
            [106] = "Serveur de sauvegarde des postes de l'équipe.",
            [108] = "API de développement.",
            [111] = "Ancien CRM, arrêté.\nÀ supprimer après archivage."
        };
        foreach (var g in _Guests.Where(g => !g.Template && notes.ContainsKey(g.VmId)))
            g.Config["description"] = notes[g.VmId];
    }

    /// <summary>Snapshots "avant-maj", "recette-ok"… on a few VMs, with the task that took them.</summary>
    private void SeedShowcaseSnapshots(DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var update = $"avant-maj-{day.AddDays(-3):yyyy-MM}";
        var plan = new List<(FakeGuest? Guest, string Name, string Description, int DaysAgo, bool Ram, string User)>();
        if (Options.Seed == MetzSeed)
        {
            plan.AddRange(_Guests.Where(g => !g.Template && g.Name.Contains("-app-", StringComparison.Ordinal))
                .Select(g => ((FakeGuest?)g, $"avant-maj-app-{day.AddDays(-2):yyyy-MM}", "Avant mise à jour 2026.3", 2, false, "marc.dupuis@pve")));
            plan.Add((Find(5001), "avant-maj-mariadb", "Avant mise à jour MariaDB 11.4", 6, false, "marc.dupuis@pve"));
        }
        else
        {
            plan.AddRange(
            [
                (Find(100), "avant-migration-sql", "Avant migration vers SQL Server 2022", 12, false, "julie.martin@pve"),
                (Find(100), update, "Avant mise à jour", 3, false, "julie.martin@pve"),
                (Find(101), update, "Avant mise à jour", 3, false, "julie.martin@pve"),
                (Find(101), "recette-ok", "Recette validée", 1, true, "sophie.laurent@pve"),
                (Find(102), "recette-ok", "Recette validée", 2, true, "sophie.laurent@pve"),
                (Find(106), "avant-maj", "Avant mise à jour", 3, false, "julie.martin@pve"),
                (Find(108), "avant-maj-app", "Avant mise à jour 2026.3", 5, false, "julie.martin@pve"),
                (Find(108), "recette-ok", "Recette validée", 4, true, "sophie.laurent@pve")
            ]);
        }

        foreach (var (guest, name, description, daysAgo, ram, user) in plan.OrderByDescending(x => x.DaysAgo))
        {
            if (guest is null)
                continue;
            var at = day.AddDays(-daysAgo).AddHours(15).AddMinutes(guest.VmId * 7 % 50);
            guest.Snapshots.Add(new FakeSnapshot(name, description, at.ToUnixTimeSeconds(), ram, guest.Snapshots.LastOrDefault()?.Name));
            History(guest.Node, guest.Type == "lxc" ? "vzsnapshot" : "qmsnapshot", guest.VmId, user, at, TimeSpan.FromSeconds(ram ? 48 : 6), "OK",
                $"snapshotting '{name}'");
        }

        FakeGuest? Find(int vmId) => _Guests.FirstOrDefault(g => g.VmId == vmId && !g.Template);
    }

    /// <summary>
    ///     Operations of the last two days: apt updates of each node, two migrations to the first node, a reboot this morning,
    ///     a start, a failed shutdown in Lyon (then the forced stop) and, in Paris, a manual backup of VM 100 in progress.
    /// </summary>
    private void SeedShowcaseOperations(DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        DateTimeOffset Past(DateTimeOffset at) => at > now.AddMinutes(-5) ? at.AddDays(-1) : at;

        // The last two updates that happened (before 4:12, today's has not happened: yesterday's and the day before's).
        for (var i = 0; i < _Nodes.Count; i++)
        {
            var latest = Past(day.AddHours(4).AddMinutes(12 + i * 3));
            foreach (var shift in new[] { 0, -1 })
                History(_Nodes[i].Name, "aptupdate", null, "root@pam", latest.AddDays(shift), TimeSpan.FromSeconds(38), "OK",
                    "starting apt-get update", "Hit:1 http://deb.debian.org/debian trixie InRelease", "Reading package lists...");
        }

        var first = _Nodes[0].Name;
        var second = _Nodes.Count > 1 ? _Nodes[1].Name : first;
        var last = _Nodes[^1].Name;
        var migrated = Options.Seed == MetzSeed
            ? _Guests.Where(g => !g.Template && g.Node == first && g.Status == "running" && _Ha.All(h => h.Sid != g.Sid)).Take(1)
                .Select(g => (Guest: g, Source: last))
            : _Guests.Where(g => !g.Template && g.Type == "qemu" && g.Node == first && g.Status == "running" && g.VmId != 100).Take(2)
                .Select(g => (Guest: g, Source: second));
        var minute = 0;
        foreach (var (guest, source) in migrated.ToList())
        {
            History(source, "qmigrate", guest.VmId, "marc.dupuis@pve", Past(day.AddHours(13).AddMinutes(10 + minute)), TimeSpan.FromSeconds(95 + minute * 4), "OK",
                $"starting migration of VM {guest.VmId} to node '{guest.Node}'", "migration finished successfully");
            minute += 14;
        }

        // Reboot this morning (shutdown then start) and a start, by support.
        if (_Guests.FirstOrDefault(g => !g.Template && g.Type == "qemu" && g.Status == "running" && g.Node == second && g.VmId != 100) is { } rebooted)
        {
            var at = Past(day.AddHours(6).AddMinutes(40));
            History(rebooted.Node, "qmshutdown", rebooted.VmId, "karim.benali@pve", at, TimeSpan.FromSeconds(24), "OK", $"shutdown VM {rebooted.VmId}");
            History(rebooted.Node, "qmstart", rebooted.VmId, "karim.benali@pve", at.AddSeconds(50), TimeSpan.FromSeconds(3), "OK", $"start VM {rebooted.VmId}");
        }

        if (_Guests.LastOrDefault(g => !g.Template && g.Type == "qemu" && g.Status == "running") is { } started)
        {
            History(started.Node, "qmstart", started.VmId, "karim.benali@pve", Past(day.AddHours(7).AddMinutes(15)), TimeSpan.FromSeconds(4), "OK",
                $"start VM {started.VmId}");
        }

        // Lyon: the clean shutdown of the Windows test VM fails (timeout), the forced stop follows; it has been stopped since.
        if (Options.Seed == 2 && _Guests.FirstOrDefault(g => g is { Status: "stopped", Template: false } && g.Name.Contains("win", StringComparison.Ordinal)) is { } win)
        {
            var at = Past(day.AddHours(16).AddMinutes(20));
            History(win.Node, "qmshutdown", win.VmId, "julie.martin@pve", at, TimeSpan.FromMinutes(3), "VM quit/powerdown failed - got timeout",
                $"shutdown VM {win.VmId} (timeout 180s)");
            History(win.Node, "qmstop", win.VmId, "julie.martin@pve", at.AddMinutes(4), TimeSpan.FromSeconds(2), "OK", $"stop VM {win.VmId}");
        }

        // Paris: manual backup of VM 100 in progress (like the one the fake PBS shows); it finishes in a few minutes.
        if (Options.Seed == 1 && _Guests.FirstOrDefault(g => g is { VmId: 100, Template: false }) is { } manual)
        {
            var start = now.AddMinutes(-7);
            var pid = ++_Pid;
            var task = new FakeTask
            {
                Upid = string.Create(CultureInfo.InvariantCulture,
                    $"UPID:{manual.Node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:vzdump:100:marc.dupuis@pve:"),
                Node = manual.Node, Type = "vzdump", Id = "100", User = "marc.dupuis@pve", Start = start, End = now.AddMinutes(9),
                Effect = () =>
                {
                    manual.Lock = null;
                    var at = start.AddSeconds(30);
                    _Backups.Add(new FakeBackup($"pbs:backup/vm/100/{at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}", "pbs", 100,
                        at.ToUnixTimeSeconds(), FakeBackupPlan.Size(100, 0), "pbs-vm", "Sauvegarde manuelle", false));
                }
            };
            task.Log.Add("INFO: starting new backup job: vzdump 100 --storage pbs --mode snapshot --notes-template 'Sauvegarde manuelle'");
            _Tasks.Add(task);
            manual.Lock = "backup";
        }

        // Paris: tonight's backup of a stopped VM crashed (QMP timeout) and left its "backup" lock: lock left behind, to be unlocked.
        if (Options.Seed == 1 && _Guests.FirstOrDefault(g => g is { Template: false, Type: "qemu", Status: "stopped", Lock: null } && g.VmId != 100) is { } stuck)
        {
            var id = stuck.VmId.ToString(CultureInfo.InvariantCulture);
            History(stuck.Node, "vzdump", null, "root@pam", Past(day.AddHours(2)), TimeSpan.FromMinutes(11), "job errors",
                $"INFO: starting new backup job: vzdump --all 1 --mode snapshot --storage pbs --node {stuck.Node}",
                $"INFO: Starting Backup of VM {id} (qemu)", $"INFO: creating Proxmox Backup Server archive 'vm/{id}/{day:yyyy-MM-dd}T02:00:04Z'",
                $"ERROR: VM {id} qmp command 'backup' failed - got timeout", "INFO: aborting backup job",
                $"ERROR: Backup of VM {id} failed - VM {id} qmp command 'backup' failed - got timeout", "INFO: Backup job finished with errors",
                "TASK ERROR: job errors");
            stuck.Lock = "backup";
        }

        SeedOldTasks(now);
    }

    /// <summary>Finished task of the history, in the Proxmox UPID format.</summary>
    internal void History(string node, string type, int? vmId, string user, DateTimeOffset start, TimeSpan duration, string exitStatus, params string[] log)
    {
        var pid = ++_Pid;
        var id = vmId?.ToString(CultureInfo.InvariantCulture) ?? "";
        var task = new FakeTask
        {
            Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:{type}:{id}:{user}:"),
            Node = node, Type = type, Id = id, User = user, Start = start, End = start + duration, Finished = true, ExitStatus = exitStatus
        };
        task.Log.AddRange(log);
        _Tasks.Add(task);
    }

    /// <summary>Log of a successful vzdump backup to the PBS, as Proxmox writes it.</summary>
    private static string[] BackupLog(FakeGuest g, DateTimeOffset at)
    {
        var kind = g.Type == "lxc" ? "ct" : "vm";
        var stamp = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        return
        [
            $"INFO: starting new backup job: vzdump {g.VmId} --mode snapshot --storage pbs --notes-template '{{{{guestname}}}}'",
            $"INFO: Starting Backup of VM {g.VmId} ({(g.Type == "lxc" ? "lxc" : "qemu")})",
            "INFO: status = running",
            $"INFO: VM Name: {g.Name}",
            "INFO: backup mode: snapshot",
            $"INFO: creating Proxmox Backup Server archive '{kind}/{g.VmId}/{stamp}'",
            $"INFO: Finished Backup of VM {g.VmId}",
            "INFO: Backup job finished successfully"
        ];
    }
}
