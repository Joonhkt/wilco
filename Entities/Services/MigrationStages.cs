using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Kind of step of a VM migration.</summary>
public enum MigrationStageKind
{
    /// <summary>Startup, tunnel, announcement of the disks to copy.</summary>
    Preparation,

    /// <summary>Copy of a local disk (<see cref="MigrationStage.Disk" />: its rank).</summary>
    Disk,

    /// <summary>Copy of the memory (live migration).</summary>
    Memory,

    /// <summary>Switch-over of the VM to the destination node (live migration).</summary>
    Switch,

    /// <summary>End of an offline migration.</summary>
    Finish
}

/// <summary>Step of a migration: rank (1 to <paramref name="Total" />), number of steps if already known, kind, rank of the disk.</summary>
public sealed record MigrationStage(int Index, int? Total, MigrationStageKind Kind, int Disk = 0);

/// <summary>
///     Step of a migration read from the log of its Proxmox task (pure core, tested). The steps of a live migration: preparation, one
///     disk per local disk, memory, switch-over; offline: preparation, one disk per local disk, end. The number of steps is only announced
///     once the migration is known to be live or offline ("starting online/live migration", "starting VM 100 on remote node" or "copying
///     local disk images") and the disks to copy announced ("found local disk"): before that, only the step rank is (never an invented total
///     that would then change). Without "starting migration of VM", the log is not that of a migration: null.
/// </summary>
public static partial class MigrationStages
{
    public static MigrationStage? Read(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var started = false;
        bool online = false, offline = false, memory = false, finishing = false, done = false;
        var announced = new HashSet<string>(StringComparer.Ordinal);
        var disks = new List<string>();
        var current = 0;

        foreach (var line in lines)
        {
            if (StartRegex().IsMatch(line))
                started = true;
            if (FoundDiskRegex().Match(line) is { Success: true } found)
                announced.Add(found.Groups["disk"].Value);
            if (OnlineRegex().IsMatch(line))
                online = true;
            if (line.Contains("copying local disk images", StringComparison.Ordinal))
                offline = true;
            if (!memory && !finishing && DiskKeyRegex().Match(line) is { Success: true } drive)
            {
                var key = drive.Groups["key"].Value;
                if (!disks.Contains(key))
                    disks.Add(key);
                current = disks.IndexOf(key) + 1;
            }

            if (online && (line.Contains("starting online/live migration", StringComparison.Ordinal) || line.Contains("migration active, transferred", StringComparison.Ordinal)))
                memory = true;
            if (FinishingRegex().IsMatch(line))
                finishing = true;
            if (line.Contains("migration finished successfully", StringComparison.Ordinal) || line.Trim() == "TASK OK")
                done = true;
        }

        if (!started)
            return null;
        var diskCount = Math.Max(announced.Count, disks.Count);
        // The total is only stated once the kind of migration is known (live: one more step, the memory).
        int? total = online || offline ? 1 + diskCount + (online ? 1 : 0) + 1 : null;
        var last = online ? MigrationStageKind.Switch : MigrationStageKind.Finish;
        if (done || finishing)
            return total is null ? null : new MigrationStage(total.Value, total, last);
        if (memory)
            return new MigrationStage(1 + diskCount + 1, total, MigrationStageKind.Memory);
        if (current > 0)
            return new MigrationStage(1 + current, total, MigrationStageKind.Disk, current);
        return new MigrationStage(1, total, MigrationStageKind.Preparation);
    }

    [GeneratedRegex(@"\bstarting migration of (?:VM|CT) \d+\b")]
    private static partial Regex StartRegex();

    [GeneratedRegex(@"\bfound local disk '(?<disk>[^']+)'")]
    private static partial Regex FoundDiskRegex();

    [GeneratedRegex(@"\bstarting (?:online/)?(?:live|online) migration\b|\bstarting VM \d+ on remote node\b|migration active, transferred")]
    private static partial Regex OnlineRegex();

    /// <summary>Disk being copied: "drive mirror is starting for drive-scsi0", "drive-scsi0: transferred", "scsi0: start migration to", "full send of rpool/data/vm-100-disk-0@…".</summary>
    [GeneratedRegex(@"drive mirror is starting for drive-(?<key>[A-Za-z0-9_-]+)|(?:^|\s)(?:drive|mirror)-(?<key>[A-Za-z0-9_-]+): transferred|(?:^|\s)(?<key>[a-z]+\d+): start migration to|(?:full send of|send from \S+ to) (?<key>[^\s@]+)@")]
    private static partial Regex DiskKeyRegex();

    /// <summary>After the copy: "migration status: completed", "completing mirror jobs", "stopping NBD storage migration server".</summary>
    [GeneratedRegex(@"migration status: completed|completing mirror jobs|stopping NBD storage migration server|migration completed")]
    private static partial Regex FinishingRegex();
}
