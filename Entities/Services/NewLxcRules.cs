using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     "New LXC" (pure core, tested): accepted mount points, root access (password or keys), parameters of POST
///     /nodes/{node}/lxc (unprivileged container with nesting, fixed IP of the VNet).
/// </summary>
public static partial class NewLxcRules
{
    /// <summary>Start of the value of a repository template (to download, absent from the node) in the list of templates.</summary>
    public const string ApplianceMark = "dépôt:";

    /// <summary>File to download when the chosen template comes from the repository; null: template already on the node, or none.</summary>
    public static string? ApplianceFile(string? template) =>
        template is { } t && t.StartsWith(ApplianceMark, StringComparison.Ordinal) ? t[ApplianceMark.Length..] : null;

    /// <summary>RAM of an LXC: in steps of 512 MB (0.5 GB).</summary>
    public const int MemoryStepMb = 512;

    /// <summary>RAM of an LXC written the same everywhere (script card, window): in MB under 1 GB ("512 MB"), otherwise in GB ("1.5 GB").</summary>
    public static string MemoryText(int memoryMb) => DisplayFormat.MemoryMb(memoryMb);

    /// <summary>Disque racine minimal (Go).</summary>
    public const int MinRootGb = 2;

    /// <summary>Root password: at least 5 characters (Proxmox rule).</summary>
    public const int MinPasswordLength = 5;

    private static readonly string[] _SystemPaths = ["/", "/proc", "/sys", "/dev", "/run", "/etc", "/bin", "/sbin", "/lib", "/usr", "/boot", "/tmp", "/var"];

    /// <summary>
    ///     Repository template usable on the nodes (amd64): the Proxmox repository also lists arm64 templates ("debian-13-standard_13.6-1_arm64"),
    ///     which duplicated Debian 13 in the list and would not start.
    /// </summary>
    public static bool ForThisArchitecture(string template, string? architecture)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (architecture is { Length: > 0 })
            return architecture is "amd64" or "x86_64";
        var file = template.ToLowerInvariant();
        return !file.Contains("_arm64", StringComparison.Ordinal) && !file.Contains("_aarch64", StringComparison.Ordinal)
                                                                    && !file.Contains("_armhf", StringComparison.Ordinal);
    }

    /// <summary>Refused mount points: simple absolute path, outside the system folders, without duplicates; size within bounds; null: accepted.</summary>
    public static string? MountsRefusal(IReadOnlyList<NewLxcMountRequest> mounts)
    {
        ArgumentNullException.ThrowIfNull(mounts);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mount in mounts)
        {
            var path = (mount.Path ?? "").Trim().TrimEnd('/');
            // "." and "..": Proxmox refuses the path ("illegal character sequences"); the job failed after the IP reservation.
            if (!MountPath().IsMatch(path) || path.Split('/').Any(part => part is "." or "..") || _SystemPaths.Contains(path, StringComparer.Ordinal)
                || !seen.Add(path))
                return string.Format(CultureInfo.CurrentCulture, Messages.NewLxc_Refusal_MountPath, mount.Path);
            if (mount.SizeGb is < DiskAddRules.MinGb or > DiskAddRules.MaxGb)
                return string.Format(CultureInfo.CurrentCulture, Messages.Disk_SizeRange, DiskAddRules.MinGb, DiskAddRules.MaxGb);
            if (Validation.ProxmoxValidator.StorageId(mount.Storage) is { } storage)
                return storage;
        }

        return null;
    }

    /// <summary>Root access: a password of at least 5 characters, or at least one readable SSH key; null: accepted.</summary>
    public static string? AccessRefusal(string? password, IReadOnlyList<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Any(k => CloudInitRules.ParseKey(k) is null))
            return Messages.NewLxc_Refusal_Key;
        if (string.IsNullOrEmpty(password))
            return keys.Count > 0 ? null : Messages.NewLxc_Refusal_Access;
        return password.Length < MinPasswordLength || password.Contains('\n', StringComparison.Ordinal)
            ? string.Format(CultureInfo.CurrentCulture, Messages.NewLxc_Refusal_Password, MinPasswordLength)
            : null;
    }

    /// <summary>
    ///     Parameters of POST /nodes/{node}/lxc: template, host name, vCPU, RAM, root disk and mount points ("stockage:taille,mp=/data"),
    ///     eth0 NIC on the VNet with the fixed IP and the subnet gateway, unprivileged container with nesting (recent systemd),
    ///     root password or keys. Starting is a separate step.
    /// </summary>
    public static Dictionary<string, string?> CreateValues(int vmId, string name, string template, NewLxcRequest request, NewVmVnetDto? vnet)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (vnet is null && string.IsNullOrEmpty(request.Bridge))
            throw new ArgumentNullException(nameof(vnet));
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            ["hostname"] = name,
            ["ostemplate"] = template,
            ["cores"] = request.Cores.ToString(CultureInfo.InvariantCulture),
            ["memory"] = request.MemoryMb.ToString(CultureInfo.InvariantCulture),
            ["rootfs"] = string.Create(CultureInfo.InvariantCulture, $"{request.Storage}:{request.DiskGb}"),
            ["net0"] = vnet is null ? BridgeNet(request) : VnetNet(vnet, request.Octet),
            ["unprivileged"] = "1",
            ["features"] = "nesting=1"
        };
        for (var i = 0; i < request.Mounts.Count; i++)
        {
            var mount = request.Mounts[i];
            values[$"mp{i.ToString(CultureInfo.InvariantCulture)}"] =
                // backup=1: without it, vzdump excludes the mount point ("excluding volume mount point"), its data would never be backed up.
                string.Create(CultureInfo.InvariantCulture, $"{mount.Storage}:{mount.SizeGb},mp={mount.Path.Trim().TrimEnd('/')},backup=1");
        }

        if (!string.IsNullOrEmpty(request.Password))
            values["password"] = request.Password;
        if (request.SshKeys.Count > 0)
            values["ssh-public-keys"] = string.Join('\n', request.SshKeys.Select(k => k.Trim()));
        NewVmRules.AddPoolAndTags(values, request.Pool, request.Tags);
        return values;
    }

    private static string VnetNet(NewVmVnetDto vnet, int octet)
    {
        var (address, gateway) = NewVmRules.StaticAddress(vnet, octet);
        return $"name=eth0,bridge={vnet.Name},ip={address},gw={gateway}";
    }

    /// <summary>eth0 NIC on a node bridge: VLAN tag if there is one, fixed address (CIDR) with its gateway, otherwise dhcp.</summary>
    public static string BridgeNet(NewLxcRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var line = $"name=eth0,bridge={request.Bridge}";
        if (request.VlanTag is { } tag)
            line += string.Create(CultureInfo.InvariantCulture, $",tag={tag}");
        var ip = string.IsNullOrWhiteSpace(request.Ip) ? "dhcp" : request.Ip.Trim();
        line += $",ip={ip}";
        if (ip != "dhcp" && !string.IsNullOrWhiteSpace(request.Gateway))
            line += $",gw={request.Gateway.Trim()}";
        return line;
    }

    [GeneratedRegex(@"^(/[A-Za-z0-9._-]+)+\z")]
    private static partial Regex MountPath();
}
