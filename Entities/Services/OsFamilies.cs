using Entities.Resources;

namespace Entities.Services;

/// <summary>System family of a VM or a container, for its small icon (monochrome, one per family).</summary>
public enum OsFamily
{
    Unknown,
    Linux,
    Windows,
    Debian,
    Ubuntu,
    Alma,
    Rocky,
    Rhel,
    Fedora,
    Alpine,
    Arch,
    OpenSuse,
    FreeBsd,
    Proxmox,
    TrueNas,
    PfSense,
    OpnSense
}

/// <summary>
///     System family according to the Proxmox ostype (VM: l26, win11…; container: the distribution) and, for a VM, the name given by
///     the QEMU agent (<c>get-osinfo</c>) if it has already been read (pure core, tested). A Windows is recognized from the ostype;
///     otherwise the agent's name, more precise, wins over the generic "Linux".
/// </summary>
public static class OsFamilies
{
    /// <param name="osType">Proxmox ostype.</param>
    /// <param name="agentName">Name read by the QEMU agent.</param>
    /// <param name="detail">Other system text (version label, kernel): "TrueNAS SCALE 24.10", "6.8.12-4-pve"; used to recognize a TrueNAS or a Proxmox that says it is Debian.</param>
    public static OsFamily Of(string? osType, string? agentName = null, string? detail = null)
    {
        var type = (osType ?? "").Trim().ToLowerInvariant();
        if (IsWindowsType(type))
            return OsFamily.Windows;
        if (Appliance(detail) is { } appliance && FromName(agentName) is not (OsFamily.Proxmox or OsFamily.TrueNas or OsFamily.PfSense or OsFamily.OpnSense))
            return appliance;
        if (FromName(agentName) is { } named)
            return named;
        return type switch
        {
            "l26" or "l24" or "gentoo" or "nixos" or "devuan" or "unmanaged" => OsFamily.Linux,
            "debian" => OsFamily.Debian,
            "ubuntu" => OsFamily.Ubuntu,
            "centos" => OsFamily.Rhel,
            "fedora" => OsFamily.Fedora,
            "alpine" => OsFamily.Alpine,
            "archlinux" => OsFamily.Arch,
            "opensuse" => OsFamily.OpenSuse,
            _ => OsFamily.Unknown
        };
    }

    /// <summary>System name as the agent writes it ("Debian GNU/Linux 12", "Microsoft Windows Server 2022"…); null if not recognized.</summary>
    public static OsFamily? FromName(string? name)
    {
        var text = (name ?? "").Trim();
        if (text.Length == 0)
            return null;
        // Derivatives before their parent: "Rocky Linux" before "Linux", "openSUSE" and "SUSE" before "Linux Enterprise".
        (string Needle, OsFamily Family)[] names =
        [
            ("proxmox", OsFamily.Proxmox), ("truenas", OsFamily.TrueNas), ("opnsense", OsFamily.OpnSense), ("pfsense", OsFamily.PfSense),
            ("windows", OsFamily.Windows), ("ubuntu", OsFamily.Ubuntu), ("debian", OsFamily.Debian), ("almalinux", OsFamily.Alma),
            ("alma linux", OsFamily.Alma), ("rocky", OsFamily.Rocky), ("red hat", OsFamily.Rhel), ("rhel", OsFamily.Rhel), ("centos", OsFamily.Rhel),
            ("oracle linux", OsFamily.Rhel), ("fedora", OsFamily.Fedora), ("alpine", OsFamily.Alpine), ("arch linux", OsFamily.Arch),
            ("archlinux", OsFamily.Arch), ("opensuse", OsFamily.OpenSuse), ("suse", OsFamily.OpenSuse),
            ("freebsd", OsFamily.FreeBsd)
        ];
        foreach (var (needle, family) in names)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return family;
        }

        return text.Contains("linux", StringComparison.OrdinalIgnoreCase) ? OsFamily.Linux : null;
    }

    /// <summary>Proxmox, TrueNAS, pfSense or OPNsense from a free text (label, "-pve" or "+truenas" kernel); null otherwise.</summary>
    private static OsFamily? Appliance(string? detail)
    {
        var text = (detail ?? "").Trim();
        if (text.Length == 0)
            return null;
        if (text.Contains("truenas", StringComparison.OrdinalIgnoreCase))
            return OsFamily.TrueNas;
        if (text.Contains("proxmox", StringComparison.OrdinalIgnoreCase) || text.Contains("-pve", StringComparison.OrdinalIgnoreCase))
            return OsFamily.Proxmox;
        if (text.Contains("opnsense", StringComparison.OrdinalIgnoreCase))
            return OsFamily.OpnSense;
        return text.Contains("pfsense", StringComparison.OrdinalIgnoreCase) ? OsFamily.PfSense : null;
    }

    /// <summary>Family name (no translation: they are proper names), "Unknown system" for the last one.</summary>
    public static string Label(OsFamily family) => family switch
    {
        OsFamily.Linux => "Linux",
        OsFamily.Windows => "Windows",
        OsFamily.Debian => "Debian",
        OsFamily.Ubuntu => "Ubuntu",
        OsFamily.Alma => "AlmaLinux",
        OsFamily.Rocky => "Rocky Linux",
        OsFamily.Rhel => "RHEL / CentOS",
        OsFamily.Fedora => "Fedora",
        OsFamily.Alpine => "Alpine",
        OsFamily.Arch => "Arch Linux",
        OsFamily.OpenSuse => "openSUSE",
        OsFamily.FreeBsd => "FreeBSD",
        OsFamily.Proxmox => "Proxmox VE",
        OsFamily.TrueNas => "TrueNAS",
        OsFamily.PfSense => "pfSense",
        OsFamily.OpnSense => "OPNsense",
        _ => Messages.Ui_Os_Unknown
    };

    /// <summary>Tooltip text: the name read by the agent if there is one, otherwise the system of the ostype, otherwise the family name.</summary>
    public static string Title(string? osType, string? agentName)
    {
        if (!string.IsNullOrWhiteSpace(agentName))
            return agentName.Trim();
        var family = Of(osType, agentName);
        return family == OsFamily.Unknown ? Label(family) : DisplayFormat.OsType(osType) is { Length: > 0 } text ? text : Label(family);
    }

    internal static bool IsWindowsType(string type) =>
        type.StartsWith("win", StringComparison.Ordinal) || type is "wvista" or "wxp" or "w2k" or "w2k3" or "w2k8";
}
