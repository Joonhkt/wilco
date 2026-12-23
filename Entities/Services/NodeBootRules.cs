using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Boot and kernels of a node: reading of "boot-facts", room that a new
///     kernel requires, places where it is written, old kernels to purge (never the running one or the most recent) and UEFI defects. Pure core.
/// </summary>
public static class NodeBootRules
{
    /// <summary>Last line of "boot-facts": without it, the output is truncated and nothing is read.</summary>
    public const string EndMarker = "boot-facts-end";

    private const string _BootTarget = "/boot";

    /// <summary>
    ///     Disks of the VMs and CTs seen by the node (ZFS zvol, mapped RBD, nbd, loop): their EFI partitions are those of the guests, never of the node.
    /// </summary>
    private static readonly string[] _GuestDevices = ["/dev/zd", "/dev/rbd", "/dev/nbd", "/dev/loop"];

    /// <summary>
    ///     Output of "boot-facts"; null if it does not end with <see cref="EndMarker" /> or has no readable running kernel. The EFI partitions
    ///     of guest disks (zvol, rbd, nbd, loop) are discarded.
    /// </summary>
    public static NodeBootFacts? Parse(string node, string? output)
    {
        var lines = (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0 || lines[^1] != EndMarker)
            return null;
        string? running = null;
        bool efi = false, bootOwn = false, pbt = false, inEfibootmgr = false;
        long? bootFree = null, bootTotal = null;
        long kernelSize = 0;
        var kernels = new List<string>();
        var pins = new List<string>();
        var esps = new List<NodeEsp>();
        var efibootmgr = new List<string>();
        foreach (var line in lines)
        {
            if (line == "efibootmgr-begin" || line == "efibootmgr-end")
            {
                inEfibootmgr = line == "efibootmgr-begin";
                continue;
            }

            if (inEfibootmgr)
            {
                efibootmgr.Add(line);
                continue;
            }

            var (key, value) = Pair(line);
            switch (key)
            {
                case "running": running = value; break;
                case "efi": efi = value == "1"; break;
                case "boot-free": bootFree = Number(value); break;
                case "boot-total": bootTotal = Number(value); break;
                case "boot-own": bootOwn = value == "1"; break;
                case "kernel" when value.Length > 0: kernels.Add(value); break;
                case "kernel-size": kernelSize = Number(value) ?? 0; break;
                case "pin" when value.Length > 0: pins.Add(value); break;
                case "pbt": pbt = value == "1"; break;
                case "esp" when Esp(line) is var esp && !_GuestDevices.Any(d => esp.Device.StartsWith(d, StringComparison.Ordinal)): esps.Add(esp); break;
            }
        }

        // Unreadable running kernel ("?"): the purge would count it among the old ones.
        return running is null or "" or "?" ? null
            : new NodeBootFacts(node, running, efi, bootFree, bootTotal, bootOwn, kernels, kernelSize, pbt, esps, efibootmgr) { Pins = pins, Zfs = ZfsArcRules.Parse(output) };
    }

    /// <summary>Room that a new kernel requires (KB): the configured minimum, or the size of a kernel + 20% if it is larger.</summary>
    public static long NeededKb(NodeBootFacts facts, long minMb)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return Math.Max(minMb * 1024, facts.KernelSizeKb * 12 / 10);
    }

    /// <summary>
    ///     Places where a new kernel is written: with proxmox-boot-tool, each tracked EFI partition (and /boot if it is its own partition);
    ///     otherwise /boot only (grub keeps the kernels in /boot, the EFI partition mounted on /boot/efi only holds grub).
    /// </summary>
    public static IReadOnlyList<NodeBootTarget> KernelTargets(NodeBootFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var boot = new NodeBootTarget(_BootTarget, facts.BootFreeKb);
        if (!facts.ProxmoxBootTool)
            return [boot];
        var esps = facts.Esps.Where(e => e.Tracked).Select(e => new NodeBootTarget(e.Device, e.FreeKb));
        return facts.BootOwn ? [boot, .. esps] : [.. esps];
    }

    /// <summary>Places whose free space is known and smaller than <see cref="NeededKb" /> (unknown space: never "short").</summary>
    public static IReadOnlyList<NodeBootTarget> Short(NodeBootFacts facts, long minMb)
    {
        var needed = NeededKb(facts, minMb);
        return [.. KernelTargets(facts).Where(t => t.FreeKb is { } free && free < needed)];
    }

    /// <summary>A place has less than half of the required room: critical item.</summary>
    public static bool IsCritical(NodeBootFacts facts, long minMb)
    {
        var needed = NeededKb(facts, minMb);
        return Short(facts, minMb).Any(t => t.FreeKb < needed / 2);
    }

    /// <summary>Version of a kernel package: "proxmox-kernel-6.8.12-9-pve-signed" → "6.8.12-9-pve".</summary>
    public static string Version(string package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var version = package;
        foreach (var prefix in (string[])["proxmox-kernel-", "pve-kernel-"])
            if (version.StartsWith(prefix, StringComparison.Ordinal))
                version = version[prefix.Length..];
        return version.EndsWith("-signed", StringComparison.Ordinal) ? version[..^"-signed".Length] : version;
    }

    /// <summary>Compares two kernel versions by their numeric parts ("6.8.12-10" after "6.8.12-9").</summary>
    public static int CompareVersions(string left, string right)
    {
        var a = Numbers(left);
        var b = Numbers(right);
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            if (a[i] != b[i])
                return a[i].CompareTo(b[i]);
        return a.Count.CompareTo(b.Count);
    }

    /// <summary>Most recent version of the installed kernels; null without a kernel.</summary>
    public static string? Newest(NodeBootFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Kernels.Select(Version).Distinct(StringComparer.Ordinal).Order(Comparer<string>.Create(CompareVersions)).LastOrDefault();
    }

    /// <summary>
    ///     Kernel packages to purge: all except the running one, the most recent one and those pinned by proxmox-boot-tool (logic of
    ///     "kernel-purge"); none if a pin is unreadable (the purge then removes nothing).
    /// </summary>
    public static IReadOnlyList<string> Purgeable(NodeBootFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Pins.Contains("?", StringComparer.Ordinal))
            return [];
        var newest = Newest(facts);
        return [.. facts.Kernels.Where(k => Version(k) != facts.Running && !k.Contains("-" + facts.Running, StringComparison.Ordinal) && Version(k) != newest
                                            && !facts.Pins.Contains(Version(k), StringComparer.Ordinal))
            .OrderBy(Version, Comparer<string>.Create(CompareVersions))];
    }

    /// <summary>
    ///     Outcome of a purge: versions whose announced packages are all gone ("removed=" lines of the script) and versions that the
    ///     system kept (running kernel, required package).
    /// </summary>
    public static (IReadOnlyList<string> Purged, IReadOnlyList<string> Kept) PurgeOutcome(IReadOnlyList<string> announced, string? output)
    {
        ArgumentNullException.ThrowIfNull(announced);
        var removed = (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("removed=", StringComparison.Ordinal))
            .Select(l => l["removed=".Length..]).ToHashSet(StringComparer.Ordinal);
        var order = Comparer<string>.Create(CompareVersions);
        var kept = announced.Where(p => !removed.Contains(p)).Select(Version).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var purged = announced.Select(Version).Distinct(StringComparer.Ordinal).Where(v => !kept.Contains(v));
        return ([.. purged.Order(order)], [.. kept.Order(order)]);
    }

    /// <summary>Number of installed kernels (distinct versions: signed and unsigned package of a version = one kernel).</summary>
    public static int KernelCount(NodeBootFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Kernels.Select(Version).Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>More kernels installed than the configured maximum.</summary>
    public static bool TooMany(NodeBootFacts facts, int max) => KernelCount(facts) > max;

    /// <summary>
    ///     Boot defects of a UEFI node: /boot/efi not mounted without proxmox-boot-tool, EFI partition neither tracked nor mounted next to another
    ///     one kept up to date, current entry missing from the UEFI order. Unknown data: no defect.
    /// </summary>
    public static IReadOnlyList<NodeBootProblem> EspProblems(NodeBootFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var problems = new List<NodeBootProblem>();
        if (!facts.Efi)
            return problems;
        if (!facts.ProxmoxBootTool && facts.Esps.Count > 0 && !facts.Esps.Any(e => e.Mounted == "/boot/efi"))
            problems.Add(NodeBootProblem.EspNotMounted);
        var maintained = Maintained(facts);
        if (maintained > 0 && maintained < facts.Esps.Count)
            problems.Add(NodeBootProblem.EspNotMaintained);
        var current = Efi(facts, "BootCurrent:");
        var order = Efi(facts, "BootOrder:");
        if (current is { Length: > 0 } && order is not null
            && !order.Split(',', StringSplitOptions.TrimEntries).Contains(current, StringComparer.OrdinalIgnoreCase))
            problems.Add(NodeBootProblem.EntryNotInOrder);
        return problems;
    }

    /// <summary>Text of a boot defect (current language).</summary>
    public static string Text(NodeBootFacts facts, NodeBootProblem problem)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return problem switch
        {
            NodeBootProblem.EspNotMounted => Messages.Boot_EspNotMounted,
            NodeBootProblem.EspNotMaintained => string.Format(CultureInfo.CurrentCulture, Messages.Boot_EspNotMaintained, facts.Esps.Count, Maintained(facts)),
            _ => Messages.Boot_EntryNotInOrder
        };
    }

    /// <summary>
    ///     One line per place that is too small: "/dev/sda2: 58 MB free, a kernel requires 150 MB." (current language, one object
    ///     per line).
    /// </summary>
    public static string SpaceDetail(NodeBootFacts facts, long minMb)
    {
        var needed = InventoryFigures.Size(NeededKb(facts, minMb) * 1024);
        return ObjectList.Lines(Short(facts, minMb).Select(t =>
            string.Format(CultureInfo.CurrentCulture, Messages.Health_Boot_SpaceDetail, t.Name, InventoryFigures.Size((t.FreeKb ?? 0) * 1024), needed)));
    }

    /// <summary>EFI partitions kept up to date (tracked by proxmox-boot-tool or mounted).</summary>
    private static int Maintained(NodeBootFacts facts) => facts.Esps.Count(e => e.Tracked || e.Mounted is not null);

    private static string? Efi(NodeBootFacts facts, string key) =>
        facts.Efibootmgr.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal)) is { } line ? line[key.Length..].Trim() : null;

    private static (string Key, string Value) Pair(string line)
    {
        var equal = line.IndexOf('=', StringComparison.Ordinal);
        return equal < 0 ? (line, "") : (line[..equal], line[(equal + 1)..].Trim());
    }

    private static long? Number(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>"esp=/dev/x uuid=U total=T free=F|? mounted=P|- tracked=0|1".</summary>
    private static NodeEsp Esp(string line)
    {
        var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Pair).GroupBy(p => p.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        string Field(string key) => fields.GetValueOrDefault(key) ?? "";
        var mounted = Field("mounted");
        return new NodeEsp(Field("esp"), Field("uuid"), Number(Field("total")) ?? 0, Number(Field("free")), mounted is "" or "-" ? null : mounted,
            Field("tracked") == "1");
    }

    private static List<long> Numbers(string version)
    {
        var numbers = new List<long>();
        var current = -1L;
        foreach (var c in version)
        {
            if (char.IsAsciiDigit(c))
                current = (current < 0 ? 0 : current * 10) + (c - '0');
            else if (current >= 0)
            {
                numbers.Add(current);
                current = -1;
            }
        }

        if (current >= 0)
            numbers.Add(current);
        return numbers;
    }
}
