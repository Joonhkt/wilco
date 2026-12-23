using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What "disk-io" read on a node: pools and disks, and the absence of the disk tool (sysstat not installed); <c>IostatError</c>:
///     why the script could not install it, to say it in plain words instead of "iostat missing".
/// </summary>
public sealed record StorageIoReading(IReadOnlyList<LiveStorageMeasures> Items, bool IostatMissing, string? IostatError = null);

/// <summary>
///     Reading of the "disk-io" answer (pure core, tested on real outputs): <c>zpool iostat -Hpy -l N 1</c> (one line per pool,
///     tab-separated, latencies in nanoseconds) and <c>iostat -dxyN N 1</c> (columns read from their header, which changes
///     with the sysstat version). A missing tool, an empty or unreadable output gives nothing: never an error.
/// </summary>
public static class StorageIoParser
{
    /// <summary>Disks per node at most (the most active first): enough to keep readable curves.</summary>
    public const int MaxDisks = 16;

    /// <summary>"disk-io" line that follows "iostat-absent" when the installation of sysstat by the script failed: "packages: reason".</summary>
    public const string FailedPrefix = "iostat-failed:";

    public static StorageIoReading Parse(string? output)
    {
        var lines = (output ?? "").Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var items = new List<LiveStorageMeasures>();
        var missing = false;
        string? error = null;
        foreach (var (name, section) in Sections(lines))
        {
            switch (name)
            {
                case "zpool":
                    items.AddRange(section.Select(Pool).OfType<LiveStorageMeasures>());
                    break;
                case "iostat":
                    items.AddRange(Disks(section));
                    break;
                case "iostat-absent":
                    missing = true;
                    break;
            }
        }

        if (lines.FirstOrDefault(l => l.StartsWith(FailedPrefix, StringComparison.Ordinal)) is { } failed && failed[FailedPrefix.Length..].Trim() is { Length: > 0 } reason)
            error = reason;
        return new StorageIoReading(items, missing, missing ? error : null);
    }

    /// <summary>"xxx-begin" to "xxx-end" sections of the answer, and the lone "xxx-absent" markers.</summary>
    private static IEnumerable<(string Name, List<string> Lines)> Sections(string[] lines)
    {
        string? current = null;
        List<string> section = [];
        foreach (var line in lines)
        {
            var text = line.TrimEnd();
            if (current is null)
            {
                if (text.EndsWith("-begin", StringComparison.Ordinal))
                {
                    current = text[..^"-begin".Length];
                    section = [];
                }
                else if (text.EndsWith("-absent", StringComparison.Ordinal))
                {
                    yield return (text, []);
                }
            }
            else if (text == current + "-end")
            {
                yield return (current, section);
                current = null;
            }
            else
            {
                section.Add(line);
            }
        }
    }

    /// <summary>
    ///     Pool of "zpool iostat -Hp -l": name, used, free, read and write operations, read and write throughput, total read and write
    ///     wait (nanoseconds), then the other waits (disk, queues, scrub…) which are not used here.
    /// </summary>
    private static LiveStorageMeasures? Pool(string line)
    {
        var cols = line.Split('\t');
        if (cols.Length < 9 || cols[0].Length == 0 || !IsName(cols[0]))
            return null;
        return new LiveStorageMeasures
        {
            Name = cols[0], Kind = LiveStorageKind.Pool, ReadOps = Number(cols[3]), WriteOps = Number(cols[4]), ReadBytes = Number(cols[5]), WriteBytes = Number(cols[6]),
            ReadLatencyMs = Milliseconds(Number(cols[7])), WriteLatencyMs = Milliseconds(Number(cols[8]))
        };
    }

    private static IEnumerable<LiveStorageMeasures> Disks(List<string> section)
    {
        var header = section.FindIndex(l => l.TrimStart().StartsWith("Device", StringComparison.Ordinal));
        if (header < 0)
            return [];
        var names = section[header].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int Col(string name) => Array.IndexOf(names, name);
        int readOps = Col("r/s"), writeOps = Col("w/s"), readKb = Col("rkB/s"), writeKb = Col("wkB/s"), readWait = Col("r_await"), writeWait = Col("w_await");
        if (readOps < 0 || writeOps < 0)
            return [];

        var rows = new List<LiveStorageMeasures>();
        foreach (var line in section.Skip(header + 1))
        {
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length != names.Length || !IsName(cols[0]) || Ignored(cols[0]))
                continue;
            rows.Add(new LiveStorageMeasures
            {
                Name = cols[0], Kind = LiveStorageKind.Disk, ReadOps = At(cols, readOps), WriteOps = At(cols, writeOps), ReadBytes = At(cols, readKb) * 1024,
                WriteBytes = At(cols, writeKb) * 1024, ReadLatencyMs = At(cols, readWait), WriteLatencyMs = At(cols, writeWait)
            });
        }

        // The most active first, then by name: the number of curves stays bounded.
        return rows.OrderByDescending(r => (r.ReadOps ?? 0) + (r.WriteOps ?? 0)).ThenBy(r => r.Name, StringComparer.Ordinal).Take(MaxDisks)
            .OrderBy(r => r.Name, StringComparer.Ordinal);
    }

    /// <summary>
    ///     Devices of no interest here: loops, RAM disks, zvols (ZFS is read per pool), drives, and the LVM volumes of each
    ///     VM (pve-vm--100--disk--0: Proxmox already tracks them per VM) or internal to the thin pool (_tdata, _tmeta).
    /// </summary>
    public static bool Ignored(string device) =>
        device.StartsWith("loop", StringComparison.Ordinal) || device.StartsWith("ram", StringComparison.Ordinal) || device.StartsWith("zd", StringComparison.Ordinal)
        || device.StartsWith("sr", StringComparison.Ordinal) || device.StartsWith("fd", StringComparison.Ordinal) || device.StartsWith("nbd", StringComparison.Ordinal)
        || device.EndsWith("_tdata", StringComparison.Ordinal) || device.EndsWith("_tmeta", StringComparison.Ordinal)
        || device.Contains("-vm--", StringComparison.Ordinal) || device.Contains("-base--", StringComparison.Ordinal) || device.Contains("-snap_", StringComparison.Ordinal);

    /// <summary>Pool or device name: letters, digits and ". _ - :" (a header or noise line is discarded).</summary>
    private static bool IsName(string value) => value.Length <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':');

    private static double? At(string[] cols, int index) => index >= 0 && index < cols.Length ? Number(cols[index]) : null;

    private static double? Number(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0 ? value : null;

    private static double? Milliseconds(double? nanoseconds) => nanoseconds is { } ns ? Math.Round(ns / 1_000_000, 3) : null;
}
