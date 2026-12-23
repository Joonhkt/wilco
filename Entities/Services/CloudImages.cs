using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Official cloud image: address of the latest version, QEMU agent in the image, usual account of the image (set as the template's
///     ciuser), Proxmox OS type.
/// </summary>
public sealed record CloudImage(string Id, string Label, string Url, bool Agent, string User, string OsType = "l26")
{
    public string Host => new Uri(Url).Host;

    /// <summary>Family of the image ("debian", "alma"), searched for in a template's name: the start of its identifier.</summary>
    public string Family => Id.Split('-')[0];

    public CloudImageDto ToDto() => new(Id, Label, Host, Agent);
}

/// <summary>
///     Cloud-init templates (pure core): official images offered, name of the imported file, template creation keys and checks of an
///     existing template (cloud-init drive, QEMU agent, serial console), keys that complete it.
/// </summary>
public static class CloudImages
{
    public static readonly IReadOnlyList<CloudImage> All =
    [
        new("debian-13", "Debian 13", "https://cloud.debian.org/images/cloud/trixie/latest/debian-13-genericcloud-amd64.qcow2", false, "debian"),
        new("debian-12", "Debian 12", "https://cloud.debian.org/images/cloud/bookworm/latest/debian-12-genericcloud-amd64.qcow2", false, "debian"),
        new("ubuntu-2404", "Ubuntu 24.04", "https://cloud-images.ubuntu.com/noble/current/noble-server-cloudimg-amd64.img", false, "ubuntu"),
        new("alma-9", "AlmaLinux 9", "https://repo.almalinux.org/almalinux/9/cloud/x86_64/images/AlmaLinux-9-GenericCloud-latest.x86_64.qcow2", true,
            "almalinux"),
        new("rocky-9", "Rocky 9", "https://dl.rockylinux.org/pub/rocky/9/images/x86_64/Rocky-9-GenericCloud-Base.latest.x86_64.qcow2", true, "rocky")
    ];

    /// <summary>cloudbase-init account of a Windows template.</summary>
    public const string WindowsUser = "Administrator";

    /// <summary>
    ///     Account suggested for changing a password through the QEMU agent: "root" on Linux; empty on Windows, where the name of the
    ///     administrator account follows the language of the VM ("Administrator", "Administrateur"), not that of wilco.
    /// </summary>
    public static string PasswordUser(string? osType) => IsWindows(osType) ? "" : "root";

    public static CloudImage? Find(string? id) => All.FirstOrDefault(i => i.Id == id);

    /// <summary>
    ///     Account suggested for a VM cloned from this template (not "debian" for tpl-alma9): Administrator for
    ///     Windows, otherwise the template's ciuser, otherwise the account of the image whose family is in its name (tpl-alma9 → almalinux), otherwise
    ///     <paramref name="fallback" /> (Settings).
    /// </summary>
    public static string TemplateUser(CloudTemplateDto template, string fallback) =>
        template.Windows ? WindowsUser
        : template.CloudInitUser is { Length: > 0 } user ? user
        : All.FirstOrDefault(i => template.Name.Contains(i.Family, StringComparison.OrdinalIgnoreCase))?.User ?? fallback;

    /// <summary>Imported file: "debian-13-20261013.qcow2" (one image per day, reused if it is already there).</summary>
    public static string ImportFileName(CloudImage image, DateOnly day) =>
        string.Create(CultureInfo.InvariantCulture, $"{image.Id}-{day:yyyyMMdd}.qcow2");

    /// <summary>Proxmox volume of the imported image ("cephfs:import/debian-13-20261013.qcow2").</summary>
    public static string ImportVolume(string storage, string fileName) => $"{storage}:import/{fileName}";

    /// <summary>
    ///     Template creation keys: disk imported from the image onto <paramref name="storage" />, cloud-init drive on the same storage,
    ///     QEMU agent, serial console, boot from the disk, usual account of the image (<paramref name="user" />, inherited by its clones);
    ///     neither a network card (set at cloning time, on the chosen VNet) nor a password. Disk with its options
    ///     (<see cref="DiskAddRules.Options" />), inherited by the clones.
    /// </summary>
    public static Dictionary<string, string?> CreateValues(int vmId, string name, string storage, string importVolume, string osType, int cores,
        int memoryMb, string user, DiskOptions diskOptions) => new()
    {
        ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
        ["name"] = name,
        ["ostype"] = osType,
        ["cores"] = cores.ToString(CultureInfo.InvariantCulture),
        ["memory"] = memoryMb.ToString(CultureInfo.InvariantCulture),
        ["cpu"] = NewVmRules.CpuType,
        ["scsihw"] = DiskAddRules.SingleScsiController,
        ["scsi0"] = $"{storage}:0,import-from={importVolume}" + DiskAddRules.Options("scsi0", DiskAddRules.SingleScsiController, diskOptions),
        ["ide2"] = $"{storage}:cloudinit",
        ["boot"] = "order=scsi0",
        ["serial0"] = "socket",
        ["vga"] = "serial0",
        ["agent"] = "enabled=1",
        ["ciuser"] = user
    };

    /// <summary>QEMU agent enabled in the configuration ("1", "enabled=1,fstrim_cloned_disks=1").</summary>
    public static bool AgentEnabled(string? agent) =>
        agent is { } a && a.Split(',', StringSplitOptions.TrimEntries) is var parts
                       && (parts[0] == "1" || parts.Contains("enabled=1", StringComparer.Ordinal));

    /// <summary>Serial console: a serial port as a socket.</summary>
    public static bool SerialConsole(IReadOnlyDictionary<string, string> config) =>
        config.Any(kv => kv.Key.StartsWith("serial", StringComparison.Ordinal) && kv.Value == "socket");

    /// <summary>Windows template (cloudbase-init): neither a serial console nor Linux cloud-init.</summary>
    public static bool IsWindows(string? osType) => osType?.StartsWith("win", StringComparison.Ordinal) == true;

    /// <summary>
    ///     Keys that complete a template: cloud-init drive on the storage of its disk, QEMU agent, serial console (Linux); empty if nothing
    ///     is missing.
    /// </summary>
    public static Dictionary<string, string?> FixValues(CloudTemplateDto template, string? freeIde)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!template.CloudInitDrive && template.Storage is { } storage && freeIde is not null)
            values[freeIde] = $"{storage}:cloudinit";
        if (!template.Agent)
            values["agent"] = "enabled=1";
        if (!template.Windows && !template.SerialConsole)
            values["serial0"] = "socket";
        return values;
    }

    /// <summary>First free IDE slot for the cloud-init drive (ide2 first, like Proxmox), null if all four are taken.</summary>
    public static string? FreeIde(IReadOnlyDictionary<string, string> config) => _IdeSlots.FirstOrDefault(key => !config.ContainsKey(key));

    private static readonly string[] _IdeSlots = ["ide2", "ide0", "ide1", "ide3"];
}
