using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Deep task history (presentable demo): like a real node, GET /nodes/{node}/tasks keeps months of finished tasks
///     (task index), far more than /cluster/tasks. Every night the scheduled backup of each node, every day a few actions on
///     VMs (console, snapshot, shutdown, start, restart); some VMs were on another node before a migration
///     <see cref="MigratedDaysAgo" /> days ago. Enough to see the collection go back far and the pagination of the Tasks page.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Days of deep history (beyond the 48 h of the presentable demo).</summary>
    private const int OldTaskDays = 120;

    private const int MigratedDaysAgo = 40;

    private readonly List<FakeTask> _OldTasks = [];

    /// <summary>Deep history set by the presentable demo, or by a test (task archive) on the base set.</summary>
    internal void SeedOldTasks(DateTimeOffset now)
    {
        lock (_Lock)
            SeedOldTasksLocked(now);
    }

    private void SeedOldTasksLocked(DateTimeOffset now)
    {
        _OldTasks.Clear();
        var guests = _Guests.Where(g => !g.Template).OrderBy(g => g.VmId).ToList();
        if (_Nodes.Count == 0 || guests.Count == 0)
            return;
        var gestures = new (string Qemu, string Lxc, int Seconds, string User)[]
        {
            ("vncproxy", "vncproxy", 420, "karim.benali@pve"), ("qmsnapshot", "vzsnapshot", 6, "marc.dupuis@pve"),
            ("qmshutdown", "vzshutdown", 25, "julie.martin@pve"), ("qmstart", "vzstart", 3, "julie.martin@pve"),
            ("qmreboot", "vzreboot", 40, "karim.benali@pve")
        };
        var day0 = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        for (var day = 3; day <= OldTaskDays; day++)
        {
            var date = day0.AddDays(-day);
            // "--all" backup to pbs: that of the weekly one ("sat 01:10", presentable demo), on Saturdays only; every day, it
            // counted as seven runs of the weekly one (Reports › Backups).
            for (var n = 0; n < _Nodes.Count && (date.DayOfWeek == DayOfWeek.Saturday || _Storages.All(st => st.Id != "pbs")); n++)
            {
                var node = _Nodes[n].Name;
                // Scheduled night backup: one task per node, without a VMID (vzdump --all), one night in 23 failing.
                var failed = (day + n + Options.Seed) % 23 == 0;
                OldTask(node, "vzdump", "", "root@pam", date.AddHours(1).AddMinutes(10 + n * 7), TimeSpan.FromMinutes(18 + (day + n) % 9),
                    failed ? "job errors" : "OK", "INFO: starting new backup job: vzdump --all 1 --mode snapshot --storage pbs --node " + node,
                    failed ? "INFO: Backup job finished with errors" : "INFO: Backup job finished successfully");
            }

            // A few actions on VMs, drawn reproducibly (same history at every startup).
            var count = 3 + (day * 7 + Options.Seed) % 6;
            for (var i = 0; i < count; i++)
            {
                var guest = guests[(day * 31 + i * 17 + Options.Seed * 5) % guests.Count];
                var (qemu, lxc, seconds, user) = gestures[(day + i * 3) % gestures.Length];
                var type = guest.Type == "lxc" ? lxc : qemu;
                var at = date.AddHours(8 + (i * 5 + day) % 10).AddMinutes((day * 13 + i * 29) % 60);
                OldTask(OldNodeOf(guest, day), type, guest.VmId.ToString(CultureInfo.InvariantCulture), user, at, TimeSpan.FromSeconds(seconds), "OK",
                    $"{type} {guest.VmId}", "TASK OK");
            }
        }

        // Migration 40 days ago: these VMs were on the next node before.
        foreach (var guest in guests.Where(Migrated))
        {
            var before = OldNodeOf(guest, MigratedDaysAgo + 1);
            OldTask(before, guest.Type == "lxc" ? "vzmigrate" : "qmigrate", guest.VmId.ToString(CultureInfo.InvariantCulture), "marc.dupuis@pve",
                day0.AddDays(-MigratedDaysAgo).AddHours(14).AddMinutes(guest.VmId % 50), TimeSpan.FromSeconds(80), "OK",
                $"starting migration of VM {guest.VmId} to node '{guest.Node}'", "migration finished successfully");
        }
    }

    private static bool Migrated(FakeGuest guest) => guest.VmId % 5 == 0;

    /// <summary>Node of a VM <paramref name="day" /> days ago: the next node before its migration, otherwise its own.</summary>
    private string OldNodeOf(FakeGuest guest, int day)
    {
        if (!Migrated(guest) || day <= MigratedDaysAgo || _Nodes.Count < 2)
            return guest.Node;
        var index = _Nodes.FindIndex(n => n.Name == guest.Node);
        return _Nodes[(index + 1) % _Nodes.Count].Name;
    }

    private void OldTask(string node, string type, string id, string user, DateTimeOffset start, TimeSpan duration, string exitStatus, params string[] log)
    {
        var pid = ++_Pid;
        var task = new FakeTask
        {
            Upid = string.Create(CultureInfo.InvariantCulture, $"UPID:{node}:{pid:X8}:{pid * 7:X8}:{start.ToUnixTimeSeconds():X8}:{type}:{id}:{user}:"),
            Node = node, Type = type, Id = id, User = user, Start = start, End = start + duration, Finished = true, ExitStatus = exitStatus
        };
        task.Log.AddRange(log);
        _OldTasks.Add(task);
    }
}
