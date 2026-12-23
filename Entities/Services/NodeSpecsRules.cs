using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Memory module read through IPMI (Redfish Systems/{id}/Memory/{n}) or dmidecode: type, speed (MT/s), capacity (MiB), state, slot.</summary>
public sealed record MemoryModuleReading(string? DeviceType, int? SpeedMtPerSecond, long? CapacityMiB, string? State, string? Locator = null);

/// <summary>Disk read through IPMI (Redfish Drive): serial number, model, protocol (SATA, SAS, NVMe), media, capacity.</summary>
public sealed record DriveReading(string? Serial, string? Model, string? Protocol, string? MediaType, long? CapacityBytes);

/// <summary>
///     Hardware of a host for sizing an upgrade, pure core: nominal frequency read in the processor name, kind of a disk (NVMe,
///     SATA, SAS, HDD) according to Proxmox then IPMI, type and speed of the RAM according to the modules of the board. Absent: null.
/// </summary>
public static partial class NodeSpecsRules
{
    /// <summary>Kind of a disk that neither Proxmox nor the board can settle between SATA and SAS.</summary>
    public const string SataOrSas = "SATA ou SAS";

    [GeneratedRegex(@"@\s*(\d+(?:[.,]\d+)?)\s*GHz", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NominalGhz();

    /// <summary>Nominal frequency in MHz according to the model ("Intel(R) Xeon(R) Silver 4210 CPU @ 2.20GHz": 2200); null if the name has none.</summary>
    public static double? NominalMhz(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || NominalGhz().Match(model) is not { Success: true } match)
            return null;
        return double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ghz) && ghz > 0
            ? Math.Round(ghz * 1000, 0)
            : null;
    }

    /// <summary>Processor according to the node status (cpuinfo): current frequency read by Proxmox, nominal one taken from the model.</summary>
    public static NodeCpuSpecs Cpu(NodeStatusDto status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return new NodeCpuSpecs
        {
            Model = TextRules.NullIfBlank(status.CpuModel),
            Sockets = status.Sockets, Cores = status.Cores, Threads = status.Threads,
            NominalMhz = NominalMhz(status.CpuModel), CurrentMhz = status.Mhz
        };
    }

    /// <summary>"sda", "nvme0n1" (Proxmox's path without "/dev/").</summary>
    public static string DiskName(string devPath) =>
        devPath.StartsWith("/dev/", StringComparison.Ordinal) ? devPath["/dev/".Length..] : devPath;

    /// <summary>
    ///     Kind of a disk: path /dev/nvme* (or NVMe protocol from the board): "NVMe"; Proxmox type "hdd": "HDD"; otherwise the protocol
    ///     from the board ("SATA", "SAS"); failing that "SATA or SAS".
    /// </summary>
    public static string DiskKind(string devPath, string? type, DriveReading? drive)
    {
        var protocol = drive?.Protocol?.Trim();
        if (devPath.StartsWith("/dev/nvme", StringComparison.Ordinal) || Same(protocol, "NVMe") || Same(type, "nvme"))
            return "NVMe";
        if (Same(type, "hdd"))
            return "HDD";
        if (Same(protocol, "SATA"))
            return "SATA";
        if (Same(protocol, "SAS"))
            return "SAS";
        return Same(type, "usb") ? "USB" : SataOrSas;
    }

    /// <summary>
    ///     Disk of the board that matches Proxmox's: same serial number; otherwise same model, if all disks of that model report the
    ///     same protocol (an ambiguous model does not settle it).
    /// </summary>
    public static DriveReading? FindDrive(IReadOnlyList<DriveReading>? drives, string? serial, string? model)
    {
        if (drives is not { Count: > 0 })
            return null;
        if (!string.IsNullOrWhiteSpace(serial) && drives.FirstOrDefault(d => Same(d.Serial?.Trim(), serial.Trim())) is { } bySerial)
            return bySerial;
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var sameModel = drives.Where(d => Same(d.Model?.Trim(), model.Trim()) && !string.IsNullOrWhiteSpace(d.Protocol)).ToList();
        return sameModel.Count > 0 && sameModel.Select(d => d.Protocol!.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).Count() == 1 ? sameModel[0] : null;
    }

    /// <summary>
    ///     Physical disk according to Proxmox (<paramref name="devPath" />, <paramref name="type" />, <paramref name="model" />, <paramref name="serial" />,
    ///     <paramref name="size" /> in bytes) and the disks of the board (<paramref name="drives" />, null: board absent or unreadable).
    /// </summary>
    public static NodeDiskSpecs Disk(string devPath, string? type, string? model, string? serial, long size, IReadOnlyList<DriveReading>? drives)
    {
        var drive = FindDrive(drives, serial, model);
        return new NodeDiskSpecs
        {
            Name = DiskName(devPath), Model = TextRules.NullIfBlank(model), SizeBytes = size,
            Kind = DiskKind(devPath, type, drive)
        };
    }

    /// <summary>
    ///     Memory: total from Proxmox; type, speed and number of modules from those the board reports as present (state Enabled or not
    ///     given, capacity known). <paramref name="modules" /> null (no board, or unreadable) or without a present module: total only.
    /// </summary>
    public static NodeRamSpecs Ram(long totalBytes, IReadOnlyList<MemoryModuleReading>? modules, string? source = null)
    {
        var present = (modules ?? []).Where(Present).ToList();
        var slots = modules is { Count: > 0 } ? Slots(modules) : null;
        var origin = slots is null ? null : source;
        if (present.Count == 0)
            return new NodeRamSpecs { TotalBytes = totalBytes, Slots = slots, SlotsTotal = slots?.Count, Source = origin };
        return new NodeRamSpecs
        {
            TotalBytes = totalBytes,
            Slots = slots,
            SlotsTotal = slots?.Count,
            Source = origin,
            Type = Common(present.Select(m => m.DeviceType?.Trim()).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!), StringComparer.OrdinalIgnoreCase),
            SpeedMtPerSecond = present.Select(m => m.SpeedMtPerSecond ?? 0).Common(),
            Modules = present.Count
        };
    }

    /// <summary>One slot per module read, in order: name read, otherwise "Slot n"; empty when it is not present.</summary>
    public static IReadOnlyList<NodeRamSlot> Slots(IReadOnlyList<MemoryModuleReading> modules) =>
        [.. modules.Select((m, i) => new NodeRamSlot
        {
            Locator = string.IsNullOrWhiteSpace(m.Locator) ? $"Slot {i + 1}" : m.Locator.Trim(),
            Populated = Present(m),
            SizeBytes = Present(m) ? m.CapacityMiB * 1024 * 1024 : null,
            Type = Present(m) && !string.IsNullOrWhiteSpace(m.DeviceType) ? m.DeviceType.Trim() : null,
            SpeedMtPerSecond = Present(m) ? m.SpeedMtPerSecond : null
        })];

    /// <summary>Present module: state Enabled (or not given) and capacity known; "Absent" (empty slot) and the other states are ignored.</summary>
    public static bool Present(MemoryModuleReading module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.CapacityMiB is > 0 && (string.IsNullOrWhiteSpace(module.State) || Same(module.State.Trim(), "Enabled"));
    }

    /// <summary>Hardware of a host: all parts are optional (null: not read).</summary>
    public static NodeHardwareSpecs Build(NodeStatusDto? status, IReadOnlyList<PveDiskReading>? disks, IReadOnlyList<MemoryModuleReading>? modules,
        IReadOnlyList<DriveReading>? drives, NodePowerSpecs? power = null, bool cardUnread = false, string? memorySource = null) => new()
    {
        Power = power,
        CardUnread = cardUnread,
        Cpu = status is null ? null : Cpu(status),
        Ram = status is null ? null : Ram(status.MemTotal, modules, memorySource),
        Disks = disks?.Select(d => Disk(d.DevPath, d.Type, d.Model, d.Serial, d.Size, drives)).OrderBy(d => d.Name, StringComparer.Ordinal).ToList()
    };

    private static bool Same(string? a, string? b) => a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Most frequent value (on a tie, the first in alphabetical order); null if there is none.</summary>
    private static string? Common(IEnumerable<string> values, StringComparer comparer) =>
        values.GroupBy(v => v, comparer).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();

    private static int? Common(this IEnumerable<int> values) =>
        values.Where(v => v > 0).GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (int?)g.Key).FirstOrDefault();
}

/// <summary>Proxmox disk (disks/list) reduced to what <see cref="NodeSpecsRules" /> reads: path, type, model, serial, size in bytes.</summary>
public sealed record PveDiskReading(string DevPath, string? Type, string? Model, string? Serial, long Size);
