using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>State of a host for the chosen fleecing folder.</summary>
public enum FleecingHostState
{
    /// <summary>The folder exists, enough space.</summary>
    Exists,

    /// <summary>The folder will be created by Proxmox, enough space.</summary>
    ToCreate,

    /// <summary>Less free space than the threshold in Settings.</summary>
    LowSpace,

    /// <summary>Network mount: not recommended.</summary>
    Network,

    /// <summary>Lecture impossible.</summary>
    Error
}

/// <summary>
///     Fleecing of a scheduled backup (pure core, tested, shared by front end and API): hosts concerned by the backup, storages present on
///     all these hosts (local first, shared ones not recommended), reading of the "dirs" answer (node SSH key), state of a host, paths of
///     the folder browser, form of the dir storage to create (POST /storage, limited to these nodes).
/// </summary>
public static class FleecingRules
{
    /// <summary>Suggested name for the created storage.</summary>
    public const string DefaultStorage = "fleecing";

    /// <summary>Folder opened first by the browser: that of Proxmox's local storages.</summary>
    public const string DefaultPath = "/var/lib/vz";

    /// <summary>System folders: never chosen for fleecing (neither them nor what they contain).</summary>
    private static readonly string[] _SystemPaths = ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/proc", "/run", "/sbin", "/sys", "/tmp", "/usr"];

    /// <summary>Network file systems.</summary>
    private static readonly string[] _NetworkFs = ["nfs", "nfs4", "cifs", "smb3", "smbfs", "ceph", "fuse.ceph-fuse", "glusterfs", "fuse.glusterfs", "fuse.sshfs", "9p"];

    /// <summary>Kernel or in-memory file systems: their folders are not shown.</summary>
    private static readonly string[] _PseudoFs =
    [
        "proc", "sysfs", "devtmpfs", "devpts", "tmpfs", "ramfs", "cgroup", "cgroup2", "securityfs", "debugfs", "tracefs", "efivarfs", "pstore", "bpf",
        "configfs", "fusectl", "mqueue", "hugetlbfs", "autofs", "binfmt_misc", "fuse", "overlay", "squashfs"
    ];

    /// <summary>
    ///     Hosts concerned: the imposed node, otherwise all nodes (all VMs), those of the chosen VMs, or those of the pool's VMs; sorted,
    ///     without duplicates.
    /// </summary>
    public static IReadOnlyList<string> Hosts(BackupSelection selection, IReadOnlyCollection<int> vmIds, string? pool, string? node,
        IEnumerable<GuestSummary> guests, IEnumerable<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(nodes);
        if (!string.IsNullOrWhiteSpace(node))
            return [node.Trim()];
        var hosts = selection switch
        {
            BackupSelection.All => nodes,
            BackupSelection.VmIds => guests.Where(g => vmIds.Contains(g.VmId)).Select(g => g.Node),
            BackupSelection.Pool when !string.IsNullOrWhiteSpace(pool) => guests.Where(g => string.Equals(g.Pool, pool, StringComparison.Ordinal)).Select(g => g.Node),
            _ => []
        };
        return [.. hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Active VM disk storages ("images" content), with the nodes where they are; shared if one of them says so.</summary>
    public static IReadOnlyList<FleecingStorageDto> Storages(IEnumerable<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(storages);
        return
        [
            .. storages.Where(s => s.Active && s.Accepts("images"))
                .GroupBy(s => s.Storage, StringComparer.Ordinal)
                .Select(g => new FleecingStorageDto
                {
                    Storage = g.Key, Type = g.First().Type, Shared = g.Any(s => s.Shared),
                    Nodes = [.. g.Select(s => s.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
                })
                .OrderBy(s => s.Storage, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     Storages present on all concerned hosts: local first, then shared (not recommended); without any host (pool still empty), all of
    ///     them.
    /// </summary>
    public static IReadOnlyList<FleecingStorageDto> Choices(IEnumerable<FleecingStorageDto> storages, IReadOnlyCollection<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(storages);
        ArgumentNullException.ThrowIfNull(hosts);
        return [.. storages.Where(s => hosts.All(h => s.Nodes.Contains(h, StringComparer.Ordinal))).OrderBy(s => s.Shared).ThenBy(s => s.Storage, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     Hosts of an active scheduled backup where its fleecing storage is missing (for example a host added later to the pool or the
    ///     datacenter): absent from the storage, or inactive on an online node (folder, mount); empty without fleecing, without a named storage
    ///     or for a disabled backup. Same hosts as the form (<see cref="Hosts" />).
    /// </summary>
    public static IReadOnlyList<FleecingGapDto> Gaps(BackupJobDto job, IEnumerable<GuestSummary> guests, IReadOnlyCollection<NodeSummary> nodes,
        IEnumerable<StorageSummary> storages)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(storages);
        if (!job.Enabled || string.IsNullOrWhiteSpace(job.FleecingStorage))
            return [];
        var entries = storages.Where(s => string.Equals(s.Storage, job.FleecingStorage, StringComparison.Ordinal))
            .GroupBy(s => s.Node, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Any(s => s.Active), StringComparer.Ordinal);
        var online = nodes.Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. Hosts(job.Selection, job.VmIds, job.Pool, job.Node, guests, nodes.Select(n => n.Name))
                .Where(h => !entries.TryGetValue(h, out var active) || (!active && online.Contains(h)))
                .Select(h => new FleecingGapDto(h, entries.ContainsKey(h)))
        ];
    }

    /// <summary>First free name: "fleecing", otherwise "fleecing2", "fleecing3"…</summary>
    public static string FreeStorageName(IEnumerable<string> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        var taken = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(DefaultStorage))
            return DefaultStorage;
        var n = 2;
        while (taken.Contains(DefaultStorage + n.ToString(CultureInfo.InvariantCulture)))
            n++;
        return DefaultStorage + n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>System folder (or inside one), or the root: never offered for fleecing.</summary>
    public static bool IsSystemPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var value = path.Length > 1 ? path.TrimEnd('/') : path;
        return value is "" or "/" || _SystemPaths.Any(s => value == s || value.StartsWith(s + "/", StringComparison.Ordinal));
    }

    /// <summary>Path of a subfolder.</summary>
    public static string Join(string path, string name)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.TrimEnd('/') + "/" + name;
    }

    /// <summary>Parent folder ("/" for the root and its folders).</summary>
    public static string Parent(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var value = path.TrimEnd('/');
        var slash = value.LastIndexOf('/');
        return slash <= 0 ? "/" : value[..slash];
    }

    /// <summary>Breadcrumb of the browser: the root, then each folder of the path with its full path.</summary>
    public static IReadOnlyList<(string Name, string Path)> Crumbs(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var crumbs = new List<(string, string)> { ("/", "/") };
        var current = "";
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + part;
            crumbs.Add((part, current));
        }

        return crumbs;
    }

    /// <summary>Disk according to the file system and the type read by the script (nvme, ssd, hdd, empty).</summary>
    public static HostDisk Disk(string? fsType, string? kind) =>
        _NetworkFs.Contains(fsType ?? "", StringComparer.Ordinal) ? HostDisk.Network
        : kind switch
        {
            "nvme" => HostDisk.Nvme,
            "ssd" => HostDisk.Ssd,
            "hdd" => HostDisk.Hdd,
            _ => HostDisk.Local
        };

    /// <summary>
    ///     "dirs" answer: "exists=0|1", "here=fs|free|disk" (the folder, or its closest existing parent), then one "dir=fs|free|disk|name" line
    ///     per subfolder; those on a kernel or in-memory file system are not kept, nor is a name that the script would refuse later.
    /// </summary>
    public static HostFoldersDto Parse(string node, string path, string output, long minFreeBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(output);
        var exists = false;
        long? free = null;
        var disk = HostDisk.Local;
        var folders = new List<HostFolderDto>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("exists=", StringComparison.Ordinal))
            {
                exists = line == "exists=1";
            }
            else if (line.StartsWith("here=", StringComparison.Ordinal))
            {
                var parts = line[5..].Split('|');
                free = parts.Length > 1 ? Bytes(parts[1]) : null;
                disk = Disk(parts[0], parts.Length > 2 ? parts[2] : null);
            }
            else if (line.StartsWith("dir=", StringComparison.Ordinal))
            {
                var parts = line[4..].Split('|', 4);
                if (parts.Length < 4 || _PseudoFs.Contains(parts[0], StringComparer.Ordinal) || NodeSshRules.DirsArgument(Join(path, parts[3])) is null)
                    continue;
                folders.Add(new HostFolderDto(parts[3], Disk(parts[0], parts[2]), Bytes(parts[1])));
            }
        }

        return new HostFoldersDto
        {
            Node = node, Path = path, Exists = exists, FreeBytes = free, Disk = disk, LowSpace = free is { } f && f < minFreeBytes,
            Folders = [.. folders.OrderBy(f => f.Name, StringComparer.Ordinal)]
        };
    }

    /// <summary>State of a host for the chosen folder: error, network, little space, then exists or to be created.</summary>
    public static FleecingHostState State(HostFoldersDto folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder.Error is not null ? FleecingHostState.Error
            : folder.Disk == HostDisk.Network ? FleecingHostState.Network
            : folder.LowSpace ? FleecingHostState.LowSpace
            : folder.Exists ? FleecingHostState.Exists
            : FleecingHostState.ToCreate;
    }

    /// <summary>
    ///     POST /storage form: dir storage, images content (the temporary fleecing disks), limited to the concerned nodes; Proxmox creates the
    ///     folder if it is missing.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Form(FleecingFolderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return
        [
            new("storage", request.Storage.Trim()), new("type", "dir"), new("path", NodeSshRules.DirsArgument(request.Path) ?? request.Path.Trim()),
            new("content", "images"), new("nodes", string.Join(',', request.Nodes.Order(StringComparer.Ordinal)))
        ];
    }

    /// <summary>
    ///     Already declared storage (GET /storage) identical to the requested folder: dir type, same path, same nodes, images content. A new
    ///     attempt after the backup was refused reuses it instead of refusing it as a name already taken.
    /// </summary>
    public static bool SameFolder(FleecingFolderRequest request, string? type, string? path, string? nodes, string? content)
    {
        ArgumentNullException.ThrowIfNull(request);
        static string[] List(string? value) =>
            [.. TextRules.CommaList(value).Order(StringComparer.Ordinal)];
        return type == "dir" && NodeSshRules.DirsArgument(path) is { } existing && existing == NodeSshRules.DirsArgument(request.Path)
               && List(nodes).SequenceEqual((request.Nodes ?? []).Order(StringComparer.Ordinal), StringComparer.Ordinal)
               && List(content).Contains("images", StringComparer.Ordinal);
    }

    private static long? Bytes(string text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
