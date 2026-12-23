using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Live log of a VM restore (qmrestore), in the Proxmox VE 8 format, read by RestoreProgressParser. PBS backup: the volumes
///     are created first, then each disk is restored in turn ("restore proxmox backup image: … drive-scsi0.img.fidx …", its
///     "progress N% (read …, zeroes = …, duration S sec)", "restore image complete"). vzdump archive (VMA): "DEV:" of each disk, then
///     a single "progress N% (read …, duration S sec)" line for the whole. The time of each disk is proportional to its size.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Disks written by the restore (key name, storage, bytes), without the "unused" disks or CD drives.</summary>
    private static List<(string Key, string Storage, double Bytes)> RestoreDisks(FakeGuest g) =>
        [.. g.Disks().Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal) && d.Key != "rootfs" && !d.Key.StartsWith("mp", StringComparison.Ordinal))
            .Select(d => (d.Key, d.Storage, DiskBytes(g.Config.GetValueOrDefault(d.Key))))];

    /// <summary>Live log of a restore (elapsed time, total duration of the task), one line per percent read.</summary>
    private static Func<TimeSpan, TimeSpan, IEnumerable<string>> RestoreLog(IReadOnlyList<(string Key, string Storage, double Bytes)> disks, bool pbs,
        string archive, int vmId) =>
        (elapsed, total) => pbs ? PbsRestoreLines(disks, archive, vmId, elapsed.TotalSeconds, total.TotalSeconds) : VmaRestoreLines(disks, vmId, elapsed.TotalSeconds, total.TotalSeconds);

    private static string VolumeLine((string Key, string Storage, double Bytes) disk, int vmId, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"new volume ID is '{disk.Storage}:vm-{vmId}-disk-{index}'");

    private static IEnumerable<string> VmaRestoreLines(IReadOnlyList<(string Key, string Storage, double Bytes)> disks, int vmId, double seconds, double all)
    {
        var sum = disks.Sum(d => d.Bytes);
        yield return "CFG: size: 612 name: qemu-server.conf";
        for (var i = 0; i < disks.Count; i++)
            yield return string.Create(CultureInfo.InvariantCulture, $"DEV: dev_id={i + 1} size: {(long)disks[i].Bytes} devname: drive-{disks[i].Key}");
        yield return "CTIME: " + DateTimeOffset.UtcNow.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture);
        for (var i = 0; i < disks.Count; i++)
            yield return VolumeLine(disks[i], vmId, i);
        for (var i = 0; i < disks.Count; i++)
            yield return string.Create(CultureInfo.InvariantCulture, $"map 'drive-{disks[i].Key}' to '/dev/pve/vm-{vmId}-disk-{i}' (write zeros = 0)");
        var percent = (int)Math.Min(99, all <= 0 ? 99 : seconds / all * 100);
        for (var pct = 1; pct <= percent; pct++)
            yield return string.Create(CultureInfo.InvariantCulture, $"progress {pct}% (read {(long)(sum * pct / 100)} bytes, duration {(int)(all * pct / 100)} sec)");
    }

    private static IEnumerable<string> PbsRestoreLines(IReadOnlyList<(string Key, string Storage, double Bytes)> disks, string archive, int vmId,
        double seconds, double all)
    {
        var snapshot = archive.Contains("backup/", StringComparison.Ordinal) ? archive[(archive.IndexOf("backup/", StringComparison.Ordinal) + 7)..] : archive;
        for (var i = 0; i < disks.Count; i++)
            yield return VolumeLine(disks[i], vmId, i);
        var sum = disks.Sum(d => d.Bytes);
        double start = 0;
        for (var i = 0; i < disks.Count && seconds >= start; i++)
        {
            var length = all * disks[i].Bytes / sum;
            var last = i == disks.Count - 1;
            yield return $"restore proxmox backup image: /usr/bin/pbs-restore --repository root@pam@pbs:datastore {snapshot} drive-{disks[i].Key}.img.fidx " +
                         $"/dev/pve/vm-{vmId}-disk-{i} --verbose --format raw --skip-zero";
            yield return "connecting to repository 'root@pam@pbs:datastore'";
            yield return $"open block backend for target '/dev/pve/vm-{vmId}-disk-{i}'";
            yield return $"starting to restore snapshot '{snapshot}'";
            yield return "download and verify backup index";
            var percent = (int)Math.Min(last ? 99 : 100, length <= 0 ? 100 : (seconds - start) / length * 100);
            for (var pct = 1; pct <= percent; pct++)
            {
                var read = (long)(disks[i].Bytes * pct / 100);
                yield return string.Create(CultureInfo.InvariantCulture,
                    $"progress {pct}% (read {read} bytes, zeroes = 7% ({read / 14} bytes), duration {(int)(length * pct / 100)} sec)");
            }

            if (percent < 100)
                yield break;
            var rate = length <= 0 ? 0 : disks[i].Bytes / length / (1024 * 1024);
            yield return string.Create(CultureInfo.InvariantCulture, $"restore image complete (bytes={(long)disks[i].Bytes}, duration={length:0.00}s, speed={rate:0.00}MB/s)");
            start += length;
        }
    }
}
