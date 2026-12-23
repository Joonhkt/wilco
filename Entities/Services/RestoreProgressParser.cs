using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>State of a disk during a restore: not started, running, finished.</summary>
public enum RestoreDiskState
{
    Waiting,
    Running,
    Done
}

/// <summary>
///     A disk of a restore: short name ("scsi0", empty if not known yet), size in bytes if known (otherwise null),
///     share done from 0 to 1 and state.
/// </summary>
public sealed record RestoreDisk(string Name, double? TotalBytes, double Fraction, RestoreDiskState State);

/// <summary>
///     Progress of a restore read from the log: overall share weighted by the disk sizes (0 to 1), average rate in bytes per
///     second, estimated remaining time and one <see cref="RestoreDisk" /> per disk (empty if the log names none).
/// </summary>
public sealed record RestoreProgress(double Fraction, double? BytesPerSecond, TimeSpan? Remaining, IReadOnlyList<RestoreDisk> Disks)
{
    /// <summary>Disks already restored.</summary>
    public int DisksDone => Disks.Count(d => d.State == RestoreDiskState.Done);

    /// <summary>Remaining disks, the running one included: the steps left.</summary>
    public int DisksLeft => Disks.Count - DisksDone;
}

/// <summary>
///     Progress of a restore (qmrestore) from the task log (pure core, tested), for My tasks, the job page and the
///     Jobs tab. Two formats, both from Proxmox VE 8 and 9:
///     <list type="bullet">
///         <item>
///             vzdump backup (VMA archive): "DEV: dev_id=1 size: 34359738368 devname: drive-scsi0" for each disk, then a single
///             "progress 42% (read 14431090114 bytes, duration 61 sec)" for all the disks together, and "total bytes read … " at the end;
///             Proxmox writes no per-disk progress: the disks are extracted together, so each shows the overall share;
///         </item>
///         <item>
///             PBS backup: one "restore proxmox backup image: … pbs-restore … drive-scsi0.img.fidx /dev/… " per disk, one after
///             the other, with its "progress 42% (read …, zeroes = …, duration 61 sec)" then "restore image complete (bytes=…,
///             duration=…s, speed=…MB/s)"; the size of a running disk is deduced from "read" and the percentage, that of a disk not yet
///             started is estimated by the average of the others (the "new volume ID is" lines give the number of disks from the start).
///         </item>
///     </list>
///     The overall share is weighted by the disk sizes. The rate is what is read divided by the read time; the remaining time is
///     deduced from the rate and the remaining bytes when the sizes are known, otherwise from the elapsed time pro rata.
/// </summary>
public static partial class RestoreProgressParser
{
    /// <summary>Progress read from <paramref name="lines" />; null if the log is not that of a restore or says nothing about it yet.</summary>
    public static RestoreProgress? Parse(IReadOnlyList<string> lines, TimeSpan taskElapsed)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var disks = new List<Disk>();
        Disk? current = null;
        var volumes = 0;
        var pbs = false;
        var vmaDevices = false;
        var vmaFinished = false;
        (double Fraction, double Read, double Seconds)? global = null;

        foreach (var line in lines)
        {
            if (VmaDeviceRegex().Match(line) is { Success: true } device)
            {
                vmaDevices = true;
                Find(disks, Short(device.Groups["name"].Value)).Total = double.Parse(device.Groups["size"].Value, CultureInfo.InvariantCulture);
            }
            else if (VmaMapRegex().Match(line) is { Success: true } map)
            {
                vmaDevices = true;
                Find(disks, Short(map.Groups["name"].Value));
            }
            else if (PbsImageRegex().Match(line) is { Success: true } image)
            {
                pbs = true;
                current = Find(disks, Short(image.Groups["name"].Value));
                current.State = RestoreDiskState.Running;
            }
            else if (CompleteRegex().Match(line) is { Success: true } complete && current is not null)
            {
                current.Total = double.Parse(complete.Groups["bytes"].Value, CultureInfo.InvariantCulture);
                current.Read = current.Total.Value;
                current.Fraction = 1;
                current.Seconds = double.Parse(complete.Groups["sec"].Value, CultureInfo.InvariantCulture);
                current.State = RestoreDiskState.Done;
                current = null;
            }
            else if (ProgressRegex().Match(line) is { Success: true } progress)
            {
                var fraction = Math.Clamp(double.Parse(progress.Groups["pct"].Value, CultureInfo.InvariantCulture) / 100, 0, 1);
                var read = progress.Groups["bytes"].Success ? double.Parse(progress.Groups["bytes"].Value, CultureInfo.InvariantCulture) : 0;
                var seconds = progress.Groups["sec"].Success ? double.Parse(progress.Groups["sec"].Value, CultureInfo.InvariantCulture) : 0;
                if (pbs && current is not null)
                {
                    current.Fraction = fraction;
                    current.Read = read;
                    current.Seconds = seconds;
                    // Size deduced from what is read and the percentage (rounded by Proxmox) as long as the disk is not finished.
                    if (fraction >= 0.01 && read > 0)
                        current.Total = read / fraction;
                }
                else if (progress.Groups["bytes"].Success)
                    global = (fraction, read, seconds);
            }
            else if (line.StartsWith("total bytes read ", StringComparison.Ordinal))
                vmaFinished = true;
            else if (line.StartsWith("new volume ID is ", StringComparison.Ordinal))
                volumes++;
        }

        if (pbs)
            return Pbs(disks, volumes, taskElapsed);
        if (vmaDevices || global is not null)
            return Vma(disks, global, vmaFinished, taskElapsed);
        return null;
    }

    /// <summary>PBS: disks restored one after the other, each with its progress, weighted by their size.</summary>
    private static RestoreProgress? Pbs(List<Disk> disks, int volumes, TimeSpan taskElapsed)
    {
        // Disks not yet started are known by the volumes created at the start, without a name.
        while (disks.Count < volumes)
            disks.Add(new Disk(""));
        var known = disks.Where(d => d.Total is > 0).Select(d => d.Total!.Value).ToList();
        double? average = known.Count == 0 ? null : known.Average();
        var all = disks.Select(d => (Disk: d, Size: d.Total is > 0 ? d.Total : average)).ToList();
        double fraction;
        double? remainingBytes = null;
        if (all.All(d => d.Size is > 0))
        {
            var total = all.Sum(d => d.Size!.Value);
            var done = all.Sum(d => d.Size!.Value * d.Disk.Fraction);
            (fraction, remainingBytes) = (done / total, total - done);
        }
        else
            fraction = disks.Count == 0 ? 0 : disks.Average(d => d.Fraction);

        // Average rate: bytes read over the read time of each disk (they follow each other, the durations add up).
        var read = disks.Sum(d => d.Read);
        var seconds = disks.Sum(d => d.Seconds);
        double? rate = read > 0 && seconds > 0 ? read / seconds : null;
        if (disks.Count == 0 || disks.All(d => d.State == RestoreDiskState.Waiting))
            return disks.Count == 0 ? null : new RestoreProgress(0, null, null, [.. disks.Select(d => d.ToDisk(null))]);

        var remaining = rate is > 0 && remainingBytes is { } left
            ? TimeSpan.FromSeconds(Math.Max(0, left) / rate.Value)
            : TaskProgressParser.Remaining(fraction, taskElapsed);
        return new RestoreProgress(Math.Clamp(fraction, 0, 1), rate, remaining, [.. all.Select(d => d.Disk.ToDisk(d.Size))]);
    }

    /// <summary>VMA: a single share for all the disks, which each one takes.</summary>
    private static RestoreProgress? Vma(List<Disk> disks, (double Fraction, double Read, double Seconds)? global, bool finished, TimeSpan taskElapsed)
    {
        var fraction = finished ? 1 : global?.Fraction ?? 0;
        var state = finished ? RestoreDiskState.Done : global is null ? RestoreDiskState.Waiting : RestoreDiskState.Running;
        var list = disks.Select(d => new RestoreDisk(d.Name, d.Total, fraction, fraction >= 1 ? RestoreDiskState.Done : state)).ToList();
        if (global is null && !finished)
            return list.Count == 0 ? null : new RestoreProgress(0, null, null, list);
        double? rate = global is { Read: > 0, Seconds: > 0 } g ? g.Read / g.Seconds : null;
        var seconds = global is { Seconds: > 0 } line ? TimeSpan.FromSeconds(line.Seconds) : taskElapsed;
        return new RestoreProgress(fraction, rate, TaskProgressParser.Remaining(fraction, seconds), list);
    }

    private static Disk Find(List<Disk> disks, string name)
    {
        var disk = disks.FirstOrDefault(d => d.Name == name);
        if (disk is null)
            disks.Add(disk = new Disk(name));
        return disk;
    }

    /// <summary>"drive-scsi0" or "scsi0": "scsi0".</summary>
    private static string Short(string name) => name.StartsWith("drive-", StringComparison.Ordinal) ? name["drive-".Length..] : name;

    private sealed class Disk(string name)
    {
        public string Name { get; } = name;
        public double? Total { get; set; }
        public double Read { get; set; }
        public double Seconds { get; set; }
        public double Fraction { get; set; }
        public RestoreDiskState State { get; set; }

        public RestoreDisk ToDisk(double? size) => new(Name, Total ?? size, Fraction, State);
    }

    [GeneratedRegex(@"^DEV: dev_id=\d+ size: (?<size>\d+) devname: (?<name>\S+)")]
    private static partial Regex VmaDeviceRegex();

    [GeneratedRegex(@"^map '(?<name>[^']+)' to ")]
    private static partial Regex VmaMapRegex();

    [GeneratedRegex(@"^restore proxmox backup image:.*?(?<name>[^\s/]+)\.img\.fidx")]
    private static partial Regex PbsImageRegex();

    [GeneratedRegex(@"^restore image complete \(bytes=(?<bytes>\d+), duration=(?<sec>\d+(?:\.\d+)?)s")]
    private static partial Regex CompleteRegex();

    [GeneratedRegex(@"^progress (?<pct>\d{1,3})%(?: \(read (?<bytes>\d+) bytes.*?, duration (?<sec>\d+) sec\))?")]
    private static partial Regex ProgressRegex();
}
