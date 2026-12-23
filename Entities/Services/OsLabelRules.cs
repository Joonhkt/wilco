using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Single label of a VM's system: family, version, and for Debian the release name ("Debian 11 (bullseye)",
///     "Debian 12 (bookworm)", "Ubuntu 22.04", "Windows Server 2022", "AlmaLinux 9"…), never "Debian" alone. Falls back to the ostype
///     declared to Proxmox when the probe read nothing. Pure core, tested. End-of-support dates are never here: they come from
///     endoflife.date.
/// </summary>
public static class OsLabelRules
{
    /// <summary>Debian release names ("12" → "bookworm"), for systems whose probe did not give the name.</summary>
    private static readonly IReadOnlyDictionary<string, string> _Debian = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["8"] = "jessie", ["9"] = "stretch", ["10"] = "buster", ["11"] = "bullseye", ["12"] = "bookworm", ["13"] = "trixie", ["14"] = "forky"
    };

    /// <summary>"12" → "bookworm"; null: unknown version.</summary>
    public static string? DebianName(string? major) => major is not null && _Debian.TryGetValue(major.Trim(), out var name) ? name : null;

    /// <summary>
    ///     Version shown for a Debian read in os-release: "12 (bookworm)" (the name comes from the text "Debian GNU/Linux 12 (bookworm)"
    ///     or, failing that, from the table); the version alone if the name is unknown.
    /// </summary>
    public static string DebianVersion(string major, string? pretty)
    {
        ArgumentNullException.ThrowIfNull(major);
        var name = CodenameOf(pretty) ?? DebianName(major);
        return name is null ? major : $"{major} ({name})";
    }

    /// <summary>
    ///     Label of a system: text read in the VM ("Debian GNU/Linux 12 (bookworm)", "CentOS Linux 7 (Core)"), otherwise the Proxmox
    ///     ostype; null when nothing is known; <paramref name="kernel" />: kernel read, "-pve" gives Proxmox only for a VM
    ///     (<paramref name="isVm" />, agent read): a container keeps its os-release, its kernel being that of the node; a Proxmox Backup
    ///     Server VM (service <c>proxmox-backup…</c> among <paramref name="services" />) gives "Proxmox Backup Server", otherwise
    ///     "Proxmox VE" (services not read yet included), with the major version of the <c>pve-manager</c> or
    ///     <c>proxmox-backup-server</c> package if read. The "OS" filters offer each version separately with this label.
    /// </summary>
    public static string? Label(string? osText, string? osType, string? kernel = null, bool isVm = false, IEnumerable<string?>? services = null,
        IEnumerable<InstalledPackage>? packages = null)
    {
        var text = (osText ?? "").Trim();
        if (OsAppliances.Detect(text) is { } appliance)
            return $"{appliance.Name} {appliance.Version}";
        // A VM with a "-pve" kernel runs Proxmox; an LXC shares the node's kernel: os-release.
        if (isVm && kernel?.Contains("-pve", StringComparison.OrdinalIgnoreCase) == true)
            return ProxmoxLabel(services, packages);
        if (text.Length > 0 && OsMajorRules.Label(text) is { } label)
        {
            if (!label.StartsWith("Debian ", StringComparison.OrdinalIgnoreCase))
                return label;
            var major = label["Debian ".Length..];
            return major.Length > 0 && char.IsDigit(major[0]) ? $"Debian {DebianVersion(major, text)}" : label;
        }

        return DisplayFormat.OsType(osType);
    }

    /// <summary>"Proxmox Backup Server 4" if a <c>proxmox-backup…</c> service is running, otherwise "Proxmox VE 9"; without a version when the package is not read.</summary>
    private static string ProxmoxLabel(IEnumerable<string?>? services, IEnumerable<InstalledPackage>? packages)
    {
        var backup = services?.Any(s => s?.StartsWith("proxmox-backup", StringComparison.OrdinalIgnoreCase) == true) == true;
        var name = backup ? "Proxmox Backup Server" : "Proxmox VE";
        var package = packages?.FirstOrDefault(p => p.Name == (backup ? "proxmox-backup-server" : "pve-manager"));
        var major = package is null ? "" : SoftwareVersions.Prefix(package.Version, 1);
        return major.Length > 0 && char.IsDigit(major[0]) ? $"{name} {major}" : name;
    }

    /// <summary>
    ///     Can the label kept for a VM still be its own? No when the Proxmox ostype is of another family (Windows versus Linux): the VM
    ///     was deleted and its number reused. Ostype missing, "other" or anything else: yes.
    /// </summary>
    public static bool MatchesOsType(string? knownLabel, string? osType)
    {
        var windows = osType is "wxp" or "w2k" or "w2k3" or "w2k8" or "wvista" or "win7" or "win8" or "win10" or "win11";
        var linux = osType is "l24" or "l26";
        var knownWindows = knownLabel?.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) == true;
        return !(windows && !knownWindows) && !(linux && knownWindows);
    }

    /// <summary>The unique identifier of a VM: the <c>uuid=</c> value of its Proxmox smbios1 line, in lowercase; null without one.</summary>
    public static string? SmbiosUuid(string? smbios1)
    {
        foreach (var part in (smbios1 ?? "").Split(','))
        {
            var trimmed = part.Trim();
            if (trimmed.StartsWith("uuid=", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 5)
                return trimmed[5..].ToLowerInvariant();
        }

        return null;
    }

    /// <summary>Identity kept for a container with its system (a container has no unique identifier).</summary>
    public const string ContainerIdentity = "lxc";

    /// <summary>
    ///     Identity kept with the system of a VM (<see cref="SameVm" />): <see cref="ContainerIdentity" /> for a container, otherwise its
    ///     unique identifier (null as long as it is not read). A deleted container then a new VM under the same number are not the same
    ///     VM (never the container's "Debian 12 (bookworm)" on an AlmaLinux VM).
    /// </summary>
    public static string? Identity(string? uuid, GuestType? type) =>
        type == GuestType.Lxc ? ContainerIdentity : string.IsNullOrEmpty(uuid) ? null : uuid;

    /// <summary>
    ///     Is the kept system still that of this VM? No when its unique identifier has changed under the same number (VM deleted then
    ///     recreated). An identifier unknown on either side: yes (nothing proves otherwise).
    /// </summary>
    public static bool SameVm(string? knownUuid, string? currentUuid) =>
        string.IsNullOrEmpty(knownUuid) || string.IsNullOrEmpty(currentUuid) || knownUuid == currentUuid;

    /// <summary>The word in parentheses of an os-release text ("Debian GNU/Linux 12 (bookworm)" → "bookworm"), in lowercase; null without one.</summary>
    private static string? CodenameOf(string? pretty)
    {
        var text = pretty ?? "";
        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.IndexOf(')', open + 1);
        return open < 0 || close <= open + 1 ? null : text[(open + 1)..close].Trim().ToLower(CultureInfo.InvariantCulture);
    }
}
