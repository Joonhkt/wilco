using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>Kind of an ISO: Windows, VirtIO drivers, installation answers, Linux (or other recognized system), unknown.</summary>
public enum IsoKind
{
    Other,
    Linux,
    Windows,
    Drivers,
    Answers
}

/// <summary>ISO in plain words: readable name, badge (initial and major version of a Linux), kind.</summary>
public sealed record IsoLabel(string Label, string? Badge, IsoKind Kind);

/// <summary>
///     Readable name of an ISO derived from its file (ISO page): "debian-13.7.0-amd64-netinst.iso" → "Debian 13.7.0 · network
///     installation", "SWDVD9_WinSrvSTDCORE2025_…_French_…" → "Windows Server 2025 · Standard Core · French", "virtio-win.iso" → "VirtIO
///     drivers for Windows". Unknown: the file name without extension. Pure core, tested.
/// </summary>
public static partial class IsoNames
{
    [System.Text.RegularExpressions.GeneratedRegex(@"x86_64|amd64|arm64|aarch64|i[36]86|ppc64le|s390x", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ArchRegex();

    /// <summary>
    ///     Full name of a rename: the typed name followed by the extension fixed by the window, without doubling it if it is typed too
    ///     ("nav-vm-l.iso" + ".iso" gives "nav-vm-l.iso").
    /// </summary>
    public static string RenameTarget(string typed, string extension)
    {
        ArgumentNullException.ThrowIfNull(typed);
        ArgumentNullException.ThrowIfNull(extension);
        var name = typed;
        while (extension.Length > 0 && name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            name = name[..^extension.Length];
        return name + extension;
    }

    private static readonly (string Key, string Name)[] _Systems =
    [
        ("almalinux", "AlmaLinux"), ("rocky", "Rocky Linux"), ("debian", "Debian"), ("ubuntu", "Ubuntu"), ("centos", "CentOS"), ("fedora", "Fedora"),
        ("opensuse", "openSUSE"), ("alpine", "Alpine"), ("proxmox-ve", "Proxmox VE"), ("proxmox-backup-server", "Proxmox Backup Server"),
        ("truenas", "TrueNAS"), ("pfsense", "pfSense"), ("opnsense", "OPNsense"), ("rhel", "Red Hat Enterprise Linux"), ("oraclelinux", "Oracle Linux"),
        ("kali", "Kali Linux"), ("archlinux", "Arch Linux")
    ];

    private static readonly (string Key, string Text)[] _Variants =
    [
        ("netinst", "installation réseau"), ("minimal", "minimale"), ("live-server", "serveur"), ("server", "serveur"), ("desktop", "bureau"),
        ("dvd", "DVD complet"), ("boot", "démarrage"), ("live", "live")
    ];

    public static IsoLabel Describe(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName.Trim());
        var lower = stem.ToLowerInvariant();
        if (NewVmRules.IsDriversIso(stem))
        {
            var version = Version().Match(lower[Math.Min(lower.Length, "virtio-win".Length)..]);
            return new IsoLabel(Localization.Text.T("Pilotes VirtIO pour Windows") + (version.Success ? " " + version.Value : ""), "IO", IsoKind.Drivers);
        }

        if (lower.Contains("unattend", StringComparison.Ordinal))
        {
            var cut = lower.IndexOf("-unattend", StringComparison.Ordinal);
            var vm = lower.Contains("autounattend", StringComparison.Ordinal) || cut <= 0 ? null : stem[..cut];
            return new IsoLabel(vm is null ? Localization.Text.T("Réponses d'installation") : Localization.Text.T("Réponses d'installation de {0}", vm), null, IsoKind.Answers);
        }

        if (WindowsLabel(stem, lower) is { } windows)
            return new IsoLabel(windows, null, IsoKind.Windows);

        foreach (var (key, name) in _Systems)
        {
            if (!lower.Contains(key, StringComparison.Ordinal))
                continue;
            var rest = lower[(lower.IndexOf(key, StringComparison.Ordinal) + key.Length)..];
            // The architecture is not a version ("Fedora 86" read in "x86_64").
            var version = Version().Match(ArchRegex().Replace(rest, " "));
            var variant = _Variants.FirstOrDefault(v => rest.Contains(v.Key, StringComparison.Ordinal)).Text is { } text ? Localization.Text.T(text) : null;
            var label = $"{name}{(version.Success ? " " + version.Value : "")}{(variant is null ? "" : " · " + variant)}";
            var major = version.Success ? version.Value.Split('.')[0] : "";
            return new IsoLabel(label, char.ToUpperInvariant(name[0]) + major, IsoKind.Linux);
        }

        return new IsoLabel(stem, null, IsoKind.Other);
    }

    /// <summary>Windows: "Windows Server 2025 · Standard Core · French", "Windows 11"; null if it is not one.</summary>
    private static string? WindowsLabel(string stem, string lower)
    {
        var server = lower.Contains("winsrv", StringComparison.Ordinal) || lower.Contains("windows_server", StringComparison.Ordinal)
                     || lower.Contains("windows-server", StringComparison.Ordinal) || lower.Contains("winserver", StringComparison.Ordinal)
                     || (lower.Contains("win", StringComparison.Ordinal) && lower.Contains("server", StringComparison.Ordinal));
        var year = ServerYear().Match(stem);
        var desktop = DesktopVersion().Match(lower);
        if (!server && !desktop.Success && !lower.StartsWith("windows", StringComparison.Ordinal))
            return null;
        var parts = new List<string>
        {
            server ? "Windows Server" + (year.Success ? " " + year.Value : "")
            : desktop.Success ? "Windows " + desktop.Groups[1].Value
            : "Windows"
        };
        var upper = stem.ToUpperInvariant();
        if (upper.Contains("STDCORE", StringComparison.Ordinal) || upper.Contains("STANDARD_CORE", StringComparison.Ordinal))
            parts.Add("Standard Core");
        else if (upper.Contains("DCCORE", StringComparison.Ordinal))
            parts.Add("Datacenter Core");
        else if (upper.Contains("_STD", StringComparison.Ordinal) || upper.Contains("STANDARD", StringComparison.Ordinal))
            parts.Add("Standard");
        else if (upper.Contains("DATACENTER", StringComparison.Ordinal))
            parts.Add("Datacenter");
        if (lower.Contains("french", StringComparison.Ordinal) || lower.Contains("fr-fr", StringComparison.Ordinal) || lower.Contains("_fr_", StringComparison.Ordinal))
            parts.Add(Localization.Text.T("français"));
        else if (lower.Contains("english", StringComparison.Ordinal) || lower.Contains("en-us", StringComparison.Ordinal))
            parts.Add(Localization.Text.T("anglais"));
        return string.Join(" · ", parts);
    }

    /// <summary>Most recent first, then by name: rank of a kind in the list (Windows and drivers together, then Linux, then the rest).</summary>
    public static int Rank(IsoKind kind) => kind switch
    {
        IsoKind.Windows => 0,
        IsoKind.Drivers => 1,
        IsoKind.Answers => 2,
        IsoKind.Linux => 3,
        _ => 4
    };

    /// <summary>
    ///     Age in plain words, always relative: "today", "yesterday", "5 days ago", "1 month ago",
    ///     "6 months ago", "2 years ago".
    /// </summary>
    public static string Age(DateTimeOffset added, DateTimeOffset now)
    {
        var days = RelativeTime.CalendarDays(added, now);
        return days switch
        {
            <= 0 => Localization.Text.T("aujourd'hui"),
            1 => Localization.Text.T("hier"),
            < 30 => Localization.Text.T("il y a {0} jours", days),
            < 60 => Localization.Text.T("il y a 1 mois"),
            < 365 => Localization.Text.T("il y a {0} mois", days / 30),
            < 730 => Localization.Text.T("il y a 1 an"),
            _ => Localization.Text.T("il y a {0} ans", days / 365)
        };
    }

    /// <summary>
    ///     Windows installation ISOs of a storage (Templates › Windows from the ISO): excluding VirtIO drivers and wilco answer ISOs
    ///     ("*-unattend.iso"), those that look like Windows media (WS2025, Win_Server, SERVER_EVAL, x64FRE…) first, then by name.
    /// </summary>
    public static IReadOnlyList<string> WindowsInstallIsos(IEnumerable<string> volIds) =>
    [
        .. volIds.Distinct(StringComparer.Ordinal)
            .Select(v => (Volume: v, File: v[(v.LastIndexOf('/') + 1)..]))
            .Where(v => !NewVmRules.IsDriversIso(v.File) && Describe(v.File).Kind != IsoKind.Answers
                        && (v.File.Contains("win", StringComparison.OrdinalIgnoreCase) || v.File.Contains("server", StringComparison.OrdinalIgnoreCase)
                            || WindowsMedia().IsMatch(v.File)))
            .OrderByDescending(v => WindowsMedia().IsMatch(v.File) || Describe(v.File).Kind == IsoKind.Windows)
            .ThenBy(v => v.File, StringComparer.OrdinalIgnoreCase)
            .Select(v => v.Volume)
    ];

    [GeneratedRegex(@"(?:^|[^a-z])ws20\d\d|server_eval|x64fre|win_?server|windows|winsrv|win(?:10|11)", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsMedia();

    [GeneratedRegex(@"\d+(\.\d+)*")]
    private static partial Regex Version();

    [GeneratedRegex(@"20(16|19|22|25)")]
    private static partial Regex ServerYear();

    [GeneratedRegex(@"win(?:dows)?[-_ ]?(10|11)(?!\d)")]
    private static partial Regex DesktopVersion();
}
