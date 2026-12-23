using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Log of a migration and of a disk move in progress, in the Proxmox VE 8 format: one line per elapsed second, like the
///     real one. Migration of a VM with local disks: copy of the disks (mirror, "drive-scsi0: transferred 1.0 GiB of 32.0 GiB
///     (3.12%) in 5s"), then of the memory if it is running ("2026-10-07 18:12:26 migration active, transferred 8.2 GiB of 32.0 GiB
///     VM-state, 345.4 MiB/s"). Disk move: mirror if the VM is running, otherwise qemu-img copy (without "drive-" or duration).
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Simulated rate of the memory copy, in bytes per second (345.4 MiB/s).</summary>
    private const double MemoryRate = 345.4 * 1024 * 1024;

    /// <summary>Size of a disk according to its configuration ("size=32G"); 32 GiB by default.</summary>
    private static double DiskBytes(string? config)
    {
        var match = SizeOptionRegex().Match(config ?? "");
        if (!match.Success)
            return 32d * Gib;
        var value = double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
        return value * Math.Pow(1024, "KMGT".IndexOf(match.Groups["unit"].Value, StringComparison.Ordinal) + 1);
    }

    /// <summary>Size the Proxmox way (render_bytes): "8.2 GiB", "345.4 MiB", "0.0 B".</summary>
    private static string Bytes(double bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes:0.0} {units[unit]}");
    }

    /// <summary>Duration the Proxmox way (render_duration): "5s", "1m 40s", "1h 2m 3s".</summary>
    private static string Seconds(int seconds) => seconds switch
    {
        >= 3600 => string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}h {seconds % 3600 / 60}m {seconds % 60}s"),
        >= 60 => string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}m {seconds % 60}s"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{seconds}s")
    };

    /// <summary>
    ///     Disk copy lines, one per second from 0 to <paramref name="seconds" />, the copy finishing at <paramref name="end" />
    ///     seconds: mirror ("drive-scsi0: … in 5s", then "ready") or qemu-img copy of a stopped VM.
    /// </summary>
    private static IEnumerable<string> DiskLines(IReadOnlyList<(string Key, double Bytes)> disks, int seconds, double end, bool mirror)
    {
        if (mirror)
            foreach (var (key, _) in disks)
                yield return $"drive mirror is starting for drive-{key}";
        for (var s = 0; s <= seconds; s++)
        {
            var fraction = end <= 0 ? 1 : Math.Min(1, s / end);
            foreach (var (key, bytes) in disks)
            {
                var pct = string.Create(CultureInfo.InvariantCulture, $"{fraction * 100:0.00}");
                yield return mirror
                    ? $"drive-{key}: transferred {Bytes(bytes * fraction)} of {Bytes(bytes)} ({pct}%) in {Seconds(s)}{(fraction >= 1 ? ", ready" : "")}"
                    : $"transferred {Bytes(bytes * fraction)} of {Bytes(bytes)} ({pct}%)";
            }

            if (fraction >= 1)
            {
                if (mirror)
                    yield return "all 'mirror' jobs are ready";
                yield break;
            }
        }
    }

    /// <summary>
    ///     Live log of a migration (elapsed time, total duration of the task): local disks first (half of the duration if there is
    ///     also memory), then the memory of a running VM, one line every two seconds.
    /// </summary>
    private Func<TimeSpan, TimeSpan, IEnumerable<string>> MigrationLog(FakeGuest g, DateTimeOffset start)
    {
        var localDisks = g.Type == "qemu"
            ? g.Disks().Where(d => !d.Key.StartsWith("unused", StringComparison.Ordinal) && _Storages.FirstOrDefault(s => s.Id == d.Storage) is { Shared: false })
                .Select(d => (d.Key, DiskBytes(g.Config.GetValueOrDefault(d.Key)))).ToList()
            : [];
        var memory = g.Type == "qemu" && g.Status == "running" ? (double)g.MaxMem : 0;
        return Lines;

        IEnumerable<string> Lines(TimeSpan elapsed, TimeSpan total)
        {
            var seconds = (int)elapsed.TotalSeconds;
            var diskEnd = localDisks.Count == 0 ? 0 : total.TotalSeconds * (memory > 0 ? 0.5 : 1);
            if (localDisks.Count > 0)
            {
                yield return Stamp(start, 0) + "starting storage migration";
                foreach (var line in DiskLines(localDisks, seconds, diskEnd, mirror: true))
                    yield return line;
            }

            if (memory <= 0 || seconds < diskEnd)
                yield break;
            var memoryLength = Math.Max(1, total.TotalSeconds - diskEnd);
            yield return Stamp(start, (int)diskEnd) + $"starting online/live migration on unix:/run/qemu-server/{g.VmId}.migrate";
            for (var s = (int)diskEnd + 1; s <= seconds; s += 2)
            {
                var copied = memory * Math.Min(0.99, (s - diskEnd) / memoryLength);
                yield return Stamp(start, s) + $"migration active, transferred {Bytes(copied)} of {Bytes(memory)} VM-state, {Bytes(MemoryRate)}/s";
            }
        }
    }

    /// <summary>Live log of a disk move: mirror if the VM is running, otherwise qemu-img copy.</summary>
    private static Func<TimeSpan, TimeSpan, IEnumerable<string>> MoveLog(FakeGuest g, string disk, string? config)
    {
        var bytes = DiskBytes(config);
        var running = g.Status == "running";
        return (elapsed, total) => DiskLines([(disk, bytes)], (int)elapsed.TotalSeconds, total.TotalSeconds, running);
    }

    /// <summary>First line of a migration, like Proxmox: "2026-10-07 18:10:00 starting migration of VM 101 to node 'pve2' (10.0.100.12)".</summary>
    private string MigrationFirstLine(FakeGuest g, string target)
    {
        var index = _Nodes.FindIndex(n => n.Name == target) + 11;
        return Stamp(DateTimeOffset.UtcNow, 0) +
               string.Create(CultureInfo.InvariantCulture, $"starting migration of {(g.Type == "lxc" ? "CT" : "VM")} {g.VmId} to node '{target}' ({SiteNet(Options.Seed, 0)}.{index})");
    }

    private static string Stamp(DateTimeOffset start, int seconds) =>
        start.AddSeconds(seconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss ", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"(?:^|,)size=(?<value>[0-9]+(?:\.[0-9]+)?)(?<unit>[KMGT])(?:,|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SizeOptionRegex();
}
