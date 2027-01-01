using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Phase of a task that copies data: disks (mirror of a migration, move), then memory (live migration).</summary>
public enum TaskProgressPhase
{
    None,
    Disks,
    Memory
}

/// <summary>
///     Progress of a task read in its log: fraction done (0 to 1) of the current phase, estimated time left, target (storage,
///     node), throughput in bytes per second and phase, each if known; for a restore, the detail per disk (RestoreProgressParser).
/// </summary>
public sealed record TaskProgress(double? Fraction, TimeSpan? Remaining, string? Target, double? BytesPerSecond = null,
    TaskProgressPhase Phase = TaskProgressPhase.None, RestoreProgress? Restore = null, string? LastLine = null, MigrationStage? Stage = null);

/// <summary>
///     Progress of a Proxmox task from its log (pure core, tested), for the banner of the page of a locked VM. Proxmox writes
///     the progress in the log, never in the task status; the formats read are those of Proxmox VE 8 and 9:
///     <list type="bullet">
///         <item>vzdump backup of a VM: "INFO:  42% (10.1 GiB of 24.0 GiB) in 1m 2s, read: …" (a container writes no progress);</item>
///         <item>live migration: "migration active, transferred 1.2 GiB of 16.0 GiB VM-state, 120.0 MiB/s";</item>
///         <item>copy of a disk (move, migration with local disks): "drive-scsi0: transferred 2.0 GiB of 32.0 GiB (6.25%) in 2s"
///         or "mirror-scsi0: transferred …"; a migration with several disks makes a single bar over all the disks (95 %), then the
///         memory (5 %) (the disks announced by "found local disk" count in advance), which goes to 100 % when the task finishes without error;</item>
///         <item>ZFS copy of a local disk (migration): "22:34:05   2.10G   rpool/data/vm-100-disk-0@__migration__", related to
///         "full send of rpool/data/vm-100-disk-0@__migration__ estimated size is 50.2G" (leading task timestamp, tolerated);</item>
///         <item>restore: "progress 10% (read 3435986944 bytes, duration 10 sec)".</item>
///     </list>
///     The last progress line wins, phase by phase: a migration with local disks first copies the disks ("drive-…" lines,
///     added up over all the disks, the last line of each), then the memory ("migration active" lines); the
///     fraction is that of the current phase; for a migration, <see cref="TaskProgress.Stage" /> gives the stage (MigrationStages). The throughput is the one Proxmox writes (memory), otherwise what is copied divided by the duration
///     of the line (disks). The time left is deduced from the throughput when known, otherwise from the elapsed time (that of the line, otherwise that
///     of the task) in proportion to what remains. The target comes from the vzdump command ("--storage pbs-paris") or from the migration ("to node
///     'pve2'"). With nothing readable, <see cref="TaskProgress.LastLine" /> keeps the last useful line of the log (timestamp and "INFO:"
///     removed, 60 characters at most): a running migration shows at least that.
/// </summary>
public static partial class TaskProgressParser
{
    /// <summary>Task types whose progress Proxmox writes in the log (backup, migration, move, clone, restore).</summary>
    private static readonly HashSet<string> _Reporting = new(StringComparer.Ordinal)
    {
        "vzdump", "qmigrate", "vzmigrate", "qmmove", "move_volume", "qmclone", "qmrestore", "vzrestore"
    };

    private const int LastLineLength = 60;

    /// <summary>Does the task write its progress in its log? (the task banner only reads those again)</summary>
    public static bool Reports(string? taskType) => taskType is not null && _Reporting.Contains(taskType);

    /// <summary>Share of the disks in a live migration with local disks; the rest is the memory (a single bar from 0 to 100 %).</summary>
    private const double DisksWeight = 0.95;

    /// <summary>Fixed share of the stages before the memory copy (start, tunnel, start of the migration) when no local disk is copied; the memory gets the rest.</summary>
    private const double PreCopyWeight = 0.05;

    /// <summary>
    ///     Progress read in a task's log: that of a running task or one just finished without error, warnings included (then at 100 %), null otherwise.
    ///     Common entry point of all the bars (migration, evacuation, maintenance, disk move, backup, restore).
    /// </summary>
    public static TaskProgress? Read(TaskLogDto log, TimeSpan taskElapsed, IReadOnlyCollection<double>? plannedDiskBytes = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        // Finished with warnings (Warning): it went to the end, so does the bar (otherwise it disappears instead of going to 100 %).
        return log.State == TaskState.Running || TaskExitRules.Succeeded(log.State, log.ExitStatus)
            ? Parse(log.Lines, taskElapsed, log.State != TaskState.Running, plannedDiskBytes)
            : null;
    }

    /// <summary>
    ///     Progress read in <paramref name="lines" />; <paramref name="taskElapsed" />: time elapsed since the start of the task;
    ///     <paramref name="finishedOk" />: the task is finished without error (the fraction is then 1, as with "TASK OK" or "migration finished
    ///     successfully" in the log); <paramref name="plannedDiskBytes" />: sizes of the local disks to copy, if the caller knows them
    ///     (the total is right from the first disk).
    /// </summary>
    public static TaskProgress Parse(IReadOnlyList<string> lines, TimeSpan taskElapsed, bool finishedOk = false,
        IReadOnlyCollection<double>? plannedDiskBytes = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        double? fraction = null;
        TimeSpan? lineElapsed = null;
        string? target = null;
        double? rate = null;
        double? left = null;
        var phase = TaskProgressPhase.None;
        // Copied disks: the last line of each (copied, size, duration).
        var drives = new Dictionary<string, (double Done, double Total, TimeSpan? Elapsed)>(StringComparer.Ordinal);
        // ZFS copy: estimated size and last sent of each snapshot ("disk@snapshot"), times of the first and last line.
        var zfsTotals = new Dictionary<string, double>(StringComparer.Ordinal);
        var zfsSent = new Dictionary<string, double>(StringComparer.Ordinal);
        TimeSpan? zfsFirst = null;
        string? lastLine = null;
        // A live migration: a single bar, the disks (all together) then the memory.
        double? disksFraction = null, memoryFraction = null;
        // Stages before the copy (0 to 5 %): "starting migration of VM" 1 %, "start remote tunnel" 3 %, "starting online/live migration" 5 %.
        var preCopy = 0.0;
        var preCopyOnly = false;
        // Ceph disks copied by "rbd export | rbd import": images finished, share of the current one.
        var (imagesDone, imageShare) = (0, 0.0);
        var migrating = plannedDiskBytes is { Count: > 0 };
        var plannedTotal = plannedDiskBytes?.Sum() ?? 0;
        // "found local disk 'local-lvm:vm-100-disk-0' (attached)": Proxmox announces all the disks to copy before starting.
        var announced = new HashSet<string>(StringComparer.Ordinal);

        foreach (var line in lines)
        {
            target ??= Target(line);
            if (FinishedMarkers(line))
                finishedOk = true;
            if (MigrationStartRegex().IsMatch(line))
            {
                migrating = true;
                preCopy = Math.Max(preCopy, 0.01);
            }
            else if (line.Contains("start remote tunnel", StringComparison.Ordinal))
                preCopy = Math.Max(preCopy, 0.03);
            else if (LiveMigrationRegex().IsMatch(line))
                preCopy = Math.Max(preCopy, PreCopyWeight);
            if (FoundDiskRegex().Match(line) is { Success: true } found)
                announced.Add(found.Groups["disk"].Value);
            lastLine = UsefulLine(line) ?? lastLine;
            if (ZfsEstimateRegex().Match(line) is { Success: true } estimate)
            {
                if (ZfsSize(estimate.Groups["size"].Value) is { } estimated)
                    zfsTotals[estimate.Groups["key"].Value] = estimated;
                continue;
            }

            if (ZfsSentRegex().Match(line) is { Success: true } sent && ZfsSize(sent.Groups["sent"].Value) is { } copiedZfs)
            {
                zfsSent[sent.Groups["key"].Value] = copiedZfs;
                var clock = TimeSpan.Parse(sent.Groups["time"].Value, CultureInfo.InvariantCulture);
                zfsFirst ??= clock;
                var totalZfs = zfsTotals.Values.Sum();
                if (totalZfs > 0)
                {
                    var doneZfs = zfsSent.Values.Sum();
                    // One line per second, the time goes back to zero at midnight: elapsed duration since the first line (first second included).
                    var seconds = (clock - zfsFirst.Value).TotalSeconds;
                    seconds = (seconds < 0 ? seconds + 86400 : seconds) + 1;
                    (fraction, lineElapsed, rate, left, phase) = (Math.Clamp(doneZfs / totalZfs, 0, 0.99), null, doneZfs > 0 ? doneZfs / seconds : null,
                        totalZfs - doneZfs > 0 ? totalZfs - doneZfs : null, TaskProgressPhase.Disks);
                }

                continue;
            }

            if (DriveRegex().Match(line) is { Success: true } drive)
            {
                var elapsed = drive.Groups["in"].Success ? Duration(drive.Groups["in"].Value) : null;
                var memorySeen = memoryFraction is not null;
                if (Size(drive.Groups["done"].Value) is { } copied && Size(drive.Groups["total"].Value) is > 0 and var size)
                {
                    // A mirror already ready is repeated during the copy of the following ones and of the memory: same disk, never backwards.
                    var key = drive.Groups["drive"].Success ? drive.Groups["drive"].Value : "";
                    drives[key] = (Math.Max(copied, drives.TryGetValue(key, out var before) ? before.Done : 0), size, elapsed);
                    var all = Disks(drives, plannedTotal, announced.Count);
                    disksFraction = all.Fraction;
                    if (!memorySeen)
                        (fraction, lineElapsed, rate, left) = all;
                }
                else if (!memorySeen)
                    (fraction, lineElapsed, rate, left) = (Percent(drive.Groups["pct"].Value), elapsed, null, null);
                if (!memorySeen)
                    phase = TaskProgressPhase.Disks;
            }
            else if (MigrationRegex().Match(line) is { Success: true } migration && Size(migration.Groups["done"].Value) is { } done
                                                                                && Size(migration.Groups["total"].Value) is > 0 and var total)
            {
                rate = migration.Groups["rate"].Success ? Size(migration.Groups["rate"].Value) : null;
                // More copied than the size (modified pages sent again): time left unknown, rather than a frozen "0 s".
                (fraction, lineElapsed, left, phase) = (Math.Clamp(done / total, 0, 0.99), null, total - done > 0 ? total - done : null, TaskProgressPhase.Memory);
                // Never backwards: modified pages sent again can lower the copied amount.
                memoryFraction = Math.Max(memoryFraction ?? 0, fraction.Value);
            }
            else if (ImageRegex().Match(line) is { Success: true } image)
            {
                // Images copied one after the other: a clear drop starts the next one (export and import lines come mixed, a few points apart).
                var copiedShare = Percent(image.Groups["pct"].Value);
                if (copiedShare < imageShare - 0.5)
                    imagesDone++;
                imageShare = copiedShare;
                disksFraction = Math.Max(disksFraction ?? 0, (imagesDone + copiedShare) / Math.Max(announced.Count, imagesDone + 1));
                (fraction, lineElapsed, rate, left, phase) = (disksFraction, null, null, null, TaskProgressPhase.Disks);
            }
            else if (Progress(line) is { } progress)
                (fraction, lineElapsed, rate, left, phase) = (progress.Fraction, progress.Elapsed, null, null, TaskProgressPhase.None);
        }

        // Migration with copied disks: disks then memory on a single bar (never going back from one disk to the next).
        if (migrating && disksFraction is not null)
            fraction = Math.Min(0.99, DisksWeight * (memoryFraction is not null ? 1 : disksFraction.Value) + (1 - DisksWeight) * (memoryFraction ?? 0));
        else if (migrating && memoryFraction is not null && plannedTotal > 0)
            fraction = Math.Min(0.99, DisksWeight + (1 - DisksWeight) * memoryFraction.Value);
        // Without a local disk: a little for the earlier stages, the memory gets the rest; the bar never goes back when the copy starts.
        else if (migrating && disksFraction is null && announced.Count == 0 && plannedTotal <= 0 && zfsTotals.Count == 0)
        {
            fraction = Math.Min(0.99, memoryFraction is { } memory ? PreCopyWeight + (1 - PreCopyWeight) * memory : preCopy);
            preCopyOnly = memoryFraction is null;
        }

        // No copy yet: the bar advances by a small point, without an estimated duration (it would be meaningless).
        var remaining = phase == TaskProgressPhase.Memory && left is null || preCopyOnly ? null
            : rate is > 0 && left is { } bytes ? TimeSpan.FromSeconds(bytes / rate.Value)
            : Remaining(fraction, lineElapsed ?? taskElapsed);
        var result = new TaskProgress(fraction, remaining, target, rate, phase, LastLine: lastLine, Stage: MigrationStages.Read(lines));
        // Restore: the overall share weighted by disk size, the throughput and time left replace those of the last line.
        if (RestoreProgressParser.Parse(lines, taskElapsed) is { } restore)
            result = result with { Fraction = restore.Fraction, Remaining = restore.Remaining, BytesPerSecond = restore.BytesPerSecond, Restore = restore };
        // Finished without error: the bar goes to the end (the phases cap at 99 % until Proxmox has said "done").
        return finishedOk && (result.Fraction is not null || result.Phase != TaskProgressPhase.None)
            ? result with { Fraction = 1, Remaining = TimeSpan.Zero }
            : result;
    }

    /// <summary>
    ///     Log line readable as is: timestamp, "INFO:" and spaces removed, cut at 60 characters; null if it is empty or if
    ///     it is a technical Proxmox line (a command "# /usr/bin/ssh …", the "no content" of an empty log, "conntrack state migration not supported or disabled, active", migration settings): it does not
    ///     help to follow the copy, the previous useful line stays displayed.
    /// </summary>
    public static string? UsefulLine(string line)
    {
        var text = LeadingStampRegex().Replace(line, "").Trim();
        if (text.StartsWith("INFO:", StringComparison.Ordinal))
            text = text[5..].Trim();
        if (text.Length == 0 || text[0] == '#' || text.Equals("no content", StringComparison.OrdinalIgnoreCase) || _TechnicalLines.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)))
            return null;
        return text.Length <= LastLineLength ? text : text[..LastLineLength].TrimEnd();
    }

    /// <summary>Fragments of the Proxmox technical lines that are not shown in the progress.</summary>
    private static readonly string[] _TechnicalLines = ["conntrack state migration", "set migration_caps", "migration xbzrle", "migration downtime limit", " records in", " records out", "porting image: "];

    /// <summary>ZFS size "2.10G", "512K", "1234" (bytes) in bytes; null if unreadable.</summary>
    private static double? ZfsSize(string text)
    {
        var match = ZfsSizeRegex().Match(text);
        if (!match.Success || !double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return null;
        var unit = match.Groups["unit"].Value;
        return value * (unit.Length == 0 ? 1 : ByteUnits.Binary(unit[0]));
    }

    /// <summary>
    ///     Disks copied together: fraction and time left over the total (that of all the disks seen, or of the planned disks if larger),
    ///     longest duration, throughput of the disks still being copied (copied / duration of each).
    /// </summary>
    private static (double? Fraction, TimeSpan? Elapsed, double? Rate, double? Left) Disks(
        Dictionary<string, (double Done, double Total, TimeSpan? Elapsed)> drives, double plannedTotal, int announced)
    {
        var done = drives.Values.Sum(d => d.Done);
        var seen = drives.Values.Sum(d => d.Total);
        // Disks announced but not yet started, unknown size: estimated at the average size of the disks already seen.
        var unseen = Math.Max(0, announced - drives.Count);
        var total = Math.Max(seen + unseen * (seen / drives.Count), plannedTotal);
        var elapsed = drives.Values.Max(d => d.Elapsed);
        var running = drives.Values.Where(d => d.Done < d.Total && d.Elapsed is { TotalSeconds: > 0 }).ToList();
        double? rate = running.Count > 0 ? running.Sum(d => d.Done / d.Elapsed!.Value.TotalSeconds) : null;
        return (Math.Clamp(done / total, 0, 1), elapsed, rate, Math.Max(0, total - done));
    }

    /// <summary>Line that says the task finished without error: "TASK OK" (end of the Proxmox log) or "migration finished successfully".</summary>
    private static bool FinishedMarkers(string line) =>
        line.Contains("migration finished successfully", StringComparison.Ordinal) || line.Trim() == "TASK OK";

    /// <summary>Time left in proportion: unknown without progress, or too early (less than 1 %) for an estimate that makes sense.</summary>
    public static TimeSpan? Remaining(double? fraction, TimeSpan elapsed)
    {
        if (fraction is not { } f || f < 0.01 || elapsed <= TimeSpan.Zero)
            return null;
        return f >= 1 ? TimeSpan.Zero : TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - f) / f);
    }

    /// <summary>Proxmox duration "1h 2m 3s", "5m 30s", "40s" ("2m" too); null if unreadable.</summary>
    public static TimeSpan? Duration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var match = DurationRegex().Match(text.Trim());
        if (!match.Success || match.Length == 0)
            return null;
        return TimeSpan.FromHours(Number(match.Groups["h"])) + TimeSpan.FromMinutes(Number(match.Groups["m"])) + TimeSpan.FromSeconds(Number(match.Groups["s"]));

        static int Number(Group group) => group.Success ? int.Parse(group.Value, CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>Proxmox size "10.1 GiB", "352.3 MiB", "0 B" in bytes; null if unreadable.</summary>
    public static double? Size(string? text)
    {
        var match = SizeRegex().Match(text ?? "");
        if (!match.Success || !double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return null;
        var unit = match.Groups["unit"].Value;
        return value * (unit.Length == 0 ? 1 : ByteUnits.Binary(unit[0]));
    }

    private static (double Fraction, TimeSpan? Elapsed)? Progress(string line)
    {
        if (VzdumpRegex().Match(line) is { Success: true } vzdump)
            return (Percent(vzdump.Groups["pct"].Value), Duration(vzdump.Groups["in"].Value));
        if (RestoreRegex().Match(line) is { Success: true } restore)
        {
            return (Percent(restore.Groups["pct"].Value),
                restore.Groups["sec"].Success ? TimeSpan.FromSeconds(int.Parse(restore.Groups["sec"].Value, CultureInfo.InvariantCulture)) : null);
        }

        return null;
    }

    private static double Percent(string text) =>
        Math.Clamp(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) / 100, 0, 1);

    private static string? Target(string line)
    {
        if (StorageRegex().Match(line) is { Success: true } storage)
            return storage.Groups["storage"].Value;
        return NodeRegex().Match(line) is { Success: true } node ? node.Groups["node"].Value : null;
    }

    [GeneratedRegex(@"^INFO:\s+(?<pct>\d{1,3})% \(.+? of .+?\) in (?<in>[0-9hms ]+?),")]
    private static partial Regex VzdumpRegex();

    [GeneratedRegex(@"(?:(?<drive>(?:drive|mirror)-[A-Za-z0-9_-]+): )?transferred (?<done>.+?) of (?<total>.+?) \((?<pct>\d{1,3}(?:\.\d+)?)%\)(?: in (?<in>[0-9hms ]+?)(?:,|$))?")]
    private static partial Regex DriveRegex();

    [GeneratedRegex(@"^(?:\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}\s+)?(?:full send of|send from \S+ to) (?<key>[^\s@]+@\S+) estimated size is (?<size>\S+)\s*$")]
    private static partial Regex ZfsEstimateRegex();

    [GeneratedRegex(@"^(?:\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}\s+)?(?<time>\d{2}:\d{2}:\d{2})\s+(?<sent>[0-9]+(?:\.[0-9]+)?[KMGTP]?)\s+(?<key>[^\s@]+@\S+)\s*$")]
    private static partial Regex ZfsSentRegex();

    [GeneratedRegex(@"^(?<value>[0-9]+(?:\.[0-9]+)?)(?<unit>[KMGTP]?)$")]
    private static partial Regex ZfsSizeRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}\s+")]
    private static partial Regex LeadingStampRegex();

    [GeneratedRegex(@"\bfound local disk '(?<disk>[^']+)'")]
    private static partial Regex FoundDiskRegex();

    [GeneratedRegex(@"\bstarting (?:online/)?(?:live|online) migration\b")]
    private static partial Regex LiveMigrationRegex();

    [GeneratedRegex(@"\bstarting migration of (?:VM|CT) \d+\b")]
    private static partial Regex MigrationStartRegex();

    [GeneratedRegex(@"^progress (?<pct>\d{1,3})%(?: \(read .*?, duration (?<sec>\d+) sec\))?")]
    private static partial Regex RestoreRegex();

    [GeneratedRegex(@"\b(?:Ex|Im)porting image: (?<pct>\d{1,3})% complete")]
    private static partial Regex ImageRegex();

    [GeneratedRegex(@"migration active, transferred (?<done>[0-9.]+ ?[KMGTP]?i?B) of (?<total>[0-9.]+ ?[KMGTP]?i?B) VM-state(?:, (?<rate>[0-9.]+ ?[KMGTP]?i?B)/s)?")]
    private static partial Regex MigrationRegex();

    [GeneratedRegex(@"\bvzdump\b.*?--storage[ =](?<storage>[A-Za-z][A-Za-z0-9._-]*)")]
    private static partial Regex StorageRegex();

    [GeneratedRegex(@"migration of (?:VM|CT) \d+ to node '(?<node>[A-Za-z0-9.-]+)'")]
    private static partial Regex NodeRegex();

    [GeneratedRegex(@"^(?:(?<h>\d+)h\s*)?(?:(?<m>\d+)m\s*)?(?:(?<s>\d+)s)?$")]
    private static partial Regex DurationRegex();

    [GeneratedRegex(@"^\s*(?<value>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>[KMGTP]?)i?B\s*$")]
    private static partial Regex SizeRegex();
}
