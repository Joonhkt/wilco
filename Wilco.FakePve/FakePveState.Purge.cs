using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Pruning of a storage according to its retention rule, like Proxmox: GET /nodes/{node}/storage/{storage}/prunebackups (dry
///     run: volid, vmid, type, ctime, mark keep, remove or protected) then DELETE same path ("prunebackups" task that removes the "remove" ones).
///     Rule read from the storage's "prune-backups" (absent: keep-all=1); keep-last then keep-hourly, daily, weekly, monthly, yearly per
///     bucket, protected backups not counted, like the Proxmox computation.
/// </summary>
public sealed partial class FakePveState
{
    internal List<Dictionary<string, object?>> PruneBackups(string node, string storage)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node)) ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            return [.. PruneMarks(s).Select(m => new Dictionary<string, object?>
            {
                ["volid"] = m.Backup.VolId, ["vmid"] = m.Backup.VmId, ["ctime"] = m.Backup.CTime, ["mark"] = m.Mark,
                ["type"] = m.Backup.VolId.Contains("vzdump-lxc", StringComparison.Ordinal) ? "lxc" : "qemu"
            })];
        }
    }

    internal string PruneBackupsRun(string node, string storage)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var s = _Storages.FirstOrDefault(x => x.Id == storage && x.IsOn(node)) ?? throw new FakePveException(500, $"storage '{storage}' does not exist");
            var gone = PruneMarks(s).Where(m => m.Mark == "remove").Select(m => m.Backup.VolId).ToHashSet(StringComparer.Ordinal);
            return NewTask(node, "prunebackups", storage, () =>
            {
                lock (_Lock)
                    _Backups.RemoveAll(b => b.Storage == storage && gone.Contains(b.VolId));
            }, $"prune {gone.Count} backups of {storage}");
        }
    }

    /// <summary>For the tests: <paramref name="count" /> backups of a VM on a storage (one per day, the latest yesterday).</summary>
    public void SeedBackupsForPurge(string storage, int vmId, int count)
    {
        lock (_Lock)
        {
            var now = DateTimeOffset.UtcNow;
            for (var day = 1; day <= count; day++)
                _Backups.Add(new FakeBackup($"{storage}:backup/vzdump-qemu-{vmId}-{now.AddDays(-day):yyyy_MM_dd-HH_mm_ss}.vma.zst", storage, vmId,
                    now.AddDays(-day).ToUnixTimeSeconds(), 1L << 30, "vma.zst", null, false));
        }
    }

    /// <summary>For the tests: backups of a VM remaining on a storage.</summary>
    public int BackupCountForPurge(string storage, int vmId)
    {
        lock (_Lock)
            return _Backups.Count(b => b.Storage == storage && b.VmId == vmId);
    }

    /// <summary>For the tests: volids of a VM's backups on a storage.</summary>
    public IReadOnlyList<string> BackupVolIdsForPurge(string storage, int vmId)
    {
        lock (_Lock)
            return [.. _Backups.Where(b => b.Storage == storage && b.VmId == vmId).Select(b => b.VolId)];
    }

    /// <summary>For the tests: a backup removed by someone else (outside wilco).</summary>
    public void RemoveBackupForPurge(string volId)
    {
        lock (_Lock)
            _Backups.RemoveAll(b => b.VolId == volId);
    }

    /// <summary>For the tests: a backup of a VM dated <paramref name="daysAgo" /> days ago, added outside wilco; its volid.</summary>
    public string AddBackupForPurge(string storage, int vmId, int daysAgo)
    {
        lock (_Lock)
        {
            var at = DateTimeOffset.UtcNow.AddDays(-daysAgo);
            var volId = $"{storage}:backup/vzdump-qemu-{vmId}-{at:yyyy_MM_dd-HH_mm_ss}.vma.zst";
            _Backups.Add(new FakeBackup(volId, storage, vmId, at.ToUnixTimeSeconds(), 1L << 30, "vma.zst", null, false));
            return volId;
        }
    }

    private List<(FakeBackup Backup, string Mark)> PruneMarks(FakeStorage storage)
    {
        // The rule as GET /storage/{id} returns it (type default included).
        var rule = (StorageConfig(storage).GetValueOrDefault("prune-backups") as string ?? "keep-all=1").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && int.TryParse(p[1], CultureInfo.InvariantCulture, out _))
            .ToDictionary(p => p[0].Trim(), p => int.Parse(p[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);
        var marks = new List<(FakeBackup, string)>();
        foreach (var guest in _Backups.Where(b => b.Storage == storage.Id).GroupBy(b => b.VmId))
        {
            var kept = new HashSet<string>(StringComparer.Ordinal);
            var candidates = guest.Where(b => !b.Protected).OrderByDescending(b => b.CTime).ToList();
            if (rule.GetValueOrDefault("keep-all") == 1 || rule.Count == 0)
                kept.UnionWith(candidates.Select(b => b.VolId));
            kept.UnionWith(candidates.Take(rule.GetValueOrDefault("keep-last")).Select(b => b.VolId));
            foreach (var (key, bucket) in new (string, Func<DateTimeOffset, string>)[]
                     {
                         ("keep-hourly", t => t.ToString("yyyyMMddHH", CultureInfo.InvariantCulture)), ("keep-daily", t => t.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                         ("keep-weekly", t => $"{ISOWeek.GetYear(t.DateTime)}-{ISOWeek.GetWeekOfYear(t.DateTime)}"),
                         ("keep-monthly", t => t.ToString("yyyyMM", CultureInfo.InvariantCulture)), ("keep-yearly", t => t.ToString("yyyy", CultureInfo.InvariantCulture))
                     })
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var b in candidates.Where(b => !kept.Contains(b.VolId)))
                {
                    if (seen.Count >= rule.GetValueOrDefault(key))
                        break;
                    if (seen.Add(bucket(DateTimeOffset.FromUnixTimeSeconds(b.CTime))))
                        kept.Add(b.VolId);
                }
            }

            marks.AddRange(guest.Select(b => (b, b.Protected ? "protected" : kept.Contains(b.VolId) ? "keep" : "remove")));
        }

        return marks;
    }
}

/// <summary>Routes of pruning according to the rule (FakePveState.Purge).</summary>
internal static class FakePvePurgeApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/storage/{storage}/prunebackups", (string node, string storage) => FakePveApp.Data(state.PruneBackups(node, storage)));
        api.MapDelete("/nodes/{node}/storage/{storage}/prunebackups", (string node, string storage) => FakePveApp.Data(state.PruneBackupsRun(node, storage)));
    }
}
