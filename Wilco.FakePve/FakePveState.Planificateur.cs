using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Backup scheduler on the presentable demo: one more weekly backup to "pbs" (which overlaps the
///     nightly one on Friday evening), and the runs of the nightly one over the last seven nights, one vzdump task per node started at the
///     scheduled time, as pvescheduler starts them (without a VM number, the log says what was written).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Tests: a finished vzdump task (run of a scheduled backup), with its log.</summary>
    public void AddVzdumpTask(string node, DateTimeOffset start, TimeSpan duration, string status, params string[] log)
    {
        lock (_Lock)
            History(node, "vzdump", null, "root@pam", start, duration, status, log);
    }

    /// <summary>
    ///     Tests: backup of the running VM (vzdump task in progress, "backup" lock that refuses the migration, like Proxmox);
    ///     <see cref="EndBackup" /> finishes it and releases the lock.
    /// </summary>
    public string StartBackup(int vmId)
    {
        lock (_Lock)
        {
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId) ?? throw new FakePveException(500, $"guest {vmId} does not exist");
            (guest.Lock, guest.LockRefusesPlan) = ("backup", true);
            return NewTask(guest.Node, "vzdump", vmId.ToString(CultureInfo.InvariantCulture), () => (guest.Lock, guest.LockRefusesPlan) = (null, false),
                $"INFO: starting new backup job: vzdump {vmId}", TimeSpan.FromHours(1));
        }
    }

    /// <summary>Tests: end of the backup started by <see cref="StartBackup" /> (the task finishes at the next read).</summary>
    public void EndBackup(string upid)
    {
        lock (_Lock)
            _Tasks.First(t => t.Upid == upid).End = DateTimeOffset.UtcNow;
    }

    /// <summary>Scheduled backup set outside wilco (no "Created" audit): its earlier runs remain its own (tests).</summary>
    public void AddBackupJob(string id, string schedule, string storage, string vmIds, string comment) =>
        _BackupStore[id] = new Dictionary<string, object?>
        {
            ["id"] = id, ["type"] = "vzdump", ["enabled"] = 1, ["schedule"] = schedule, ["storage"] = storage, ["mode"] = "snapshot", ["vmid"] = vmIds,
            ["comment"] = comment
        };

    private void SeedPlannerHistory(DateTimeOffset now)
    {
        if (_Storages.All(s => s.Id != "pbs"))
            return;
        _BackupStore["backup-hebdo"] = new Dictionary<string, object?>
        {
            ["id"] = "backup-hebdo", ["type"] = "vzdump", ["enabled"] = 1, ["schedule"] = "sat 01:10", ["storage"] = "pbs", ["mode"] = "snapshot",
            ["all"] = 1, ["comment"] = "Hebdo complète"
        };

        var covered = _Guests.Where(g => !g.Template && FakeBackupPlan.Covers(PbsNamespace, g.VmId)).ToList();
        var today = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).Date;
        for (var night = 0; night < 7; night++)
        {
            var local = today.AddDays(-night).AddHours(1);
            var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            if (at > now.AddHours(-2))
                continue;
            foreach (var node in covered.GroupBy(g => g.Node).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var guests = node.OrderBy(g => g.VmId).ToList();
                var minutes = 12 + (guests.Count * 4) + ((night * 7) + node.Key.Length) % 9;
                var log = new List<string>
                {
                    $"INFO: starting new backup job: vzdump {string.Join(' ', guests.Select(g => g.VmId))} --mode snapshot --storage pbs --notes-template '{{{{guestname}}}}'"
                };
                foreach (var g in guests)
                {
                    var size = FakeBackupPlan.Size(g.VmId, night) / (1L << 20);
                    log.Add(string.Create(CultureInfo.InvariantCulture, $"INFO: Starting Backup of VM {g.VmId} ({(g.Type == "lxc" ? "lxc" : "qemu")})"));
                    log.Add(string.Create(CultureInfo.InvariantCulture, $"INFO: backup was done incrementally, reused {size * 0.95 / 1024:0.00} GiB (95%)"));
                    log.Add(string.Create(CultureInfo.InvariantCulture, $"INFO: transferred {size / 1024.0:0.00} GiB in {minutes * 60 / guests.Count} seconds"));
                    log.Add(string.Create(CultureInfo.InvariantCulture, $"INFO: Finished Backup of VM {g.VmId}"));
                }

                log.Add("INFO: Backup job finished successfully");
                History(node.Key, "vzdump", null, "root@pam", at.AddSeconds(3), TimeSpan.FromMinutes(minutes), "OK", [.. log]);
            }
        }
    }
}
