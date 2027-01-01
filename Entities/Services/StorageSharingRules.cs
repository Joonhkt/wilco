using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Same network share declared by two datacenters (NFS: server and export; CIFS: server, share and subfolder): an archive read
///     on this storage may have been written by the other datacenter. A same server written as a name on one side and as an address on the other is
///     compared by its addresses (<see cref="Compare" />); what cannot be compared is a doubt, never a "no". Pure core, tested.
/// </summary>
public static class StorageSharingRules
{
    /// <summary>Folder of the "local" storage of every node: its own disk, never a share.</summary>
    private const string _LocalPath = "/var/lib/vz";

    /// <summary>
    ///     Do these two storages, of two datacenters, hold the same files? <paramref name="sameHost" />: do these two server names designate the same
    ///     machine (null: cannot be known). A folder is only comparable when Proxmox says it is shared, or when it has the same path on both sides.
    /// </summary>
    public static StorageMatch Compare(StorageLocation mine, StorageLocation other, Func<string, string, bool?> sameHost)
    {
        ArgumentNullException.ThrowIfNull(mine);
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(sameHost);
        if (IsFolder(mine) || IsFolder(other))
            return Folder(mine, other);
        if (mine.Type is "nfs" or "cifs" && other.Type is "nfs" or "cifs")
            return Hosts(mine, other, sameHost, Place(mine, other));
        if (mine.Type != other.Type)
            return StorageMatch.Different;
        return mine.Type switch
        {
            "glusterfs" => Hosts(mine, other, sameHost, string.Equals(mine.Volume?.Trim(), other.Volume?.Trim(), StringComparison.Ordinal) ? StorageMatch.Same : StorageMatch.Different),
            "cephfs" => CephFs(mine, other, sameHost),
            // Storage type added by a plugin: nothing to compare it with.
            _ => mine.Shared && other.Shared && !_KnownElsewhere.Contains(mine.Type ?? "") ? StorageMatch.Unsure : StorageMatch.Different
        };
    }

    /// <summary>Types without archives or snippets, or compared elsewhere (PBS: datastore and namespace).</summary>
    private static readonly HashSet<string> _KnownElsewhere = new(StringComparer.Ordinal)
        { "pbs", "rbd", "lvm", "lvmthin", "zfspool", "zfs", "iscsi", "iscsidirect", "esxi" };

    private static bool IsFolder(StorageLocation storage) => storage.Type is "dir" or "btrfs";

    /// <summary>Default folder of the node, not marked as shared: its own disk, whatever the other datacenters declare.</summary>
    public static bool OnItsOwnDisk(StorageLocation storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return IsFolder(storage) && !storage.Shared && (Path(storage.Path) ?? _LocalPath) == _LocalPath;
    }

    /// <summary>A folder may be a mounted share, which its configuration only says by the "shared" option; same path on both sides: a doubt too.</summary>
    private static StorageMatch Folder(StorageLocation mine, StorageLocation other)
    {
        if (OnItsOwnDisk(mine) || OnItsOwnDisk(other))
            return StorageMatch.Different;
        if (IsFolder(mine) && IsFolder(other))
            return mine.Shared || other.Shared || Path(mine.Path) == Path(other.Path) ? StorageMatch.Unsure : StorageMatch.Different;
        var (folder, network) = IsFolder(mine) ? (mine, other) : (other, mine);
        return folder.Shared && IsNetwork(network) ? StorageMatch.Unsure : StorageMatch.Different;
    }

    private static bool IsNetwork(StorageLocation storage) => storage.Type is "nfs" or "cifs" or "cephfs" or "glusterfs";

    /// <summary>
    ///     A CephFS without a monitor address is that of its own cluster: two of them are never the same; against one with an address, the other
    ///     datacenter may be the client of this cluster.
    /// </summary>
    private static StorageMatch CephFs(StorageLocation mine, StorageLocation other, Func<string, string, bool?> sameHost)
    {
        if (mine.FsName?.Trim() is { Length: > 0 } a && other.FsName?.Trim() is { Length: > 0 } b && a != b)
            return StorageMatch.Different;
        var (first, second) = (Servers(mine), Servers(other));
        if (first.Count == 0 && second.Count == 0)
            return StorageMatch.Different;
        var place = Nested(Path(mine.Subdir) ?? "/", Path(other.Subdir) ?? "/", StringComparison.Ordinal);
        return first.Count > 0 && second.Count > 0 ? Hosts(mine, other, sameHost, place) : place == StorageMatch.Different ? place : StorageMatch.Unsure;
    }

    /// <summary>Verdict of the folder, corrected by the servers: none in common, different; not known, a doubt.</summary>
    private static StorageMatch Hosts(StorageLocation mine, StorageLocation other, Func<string, string, bool?> sameHost, StorageMatch place)
    {
        if (place == StorageMatch.Different)
            return place;
        var answers = Servers(mine).SelectMany(_ => Servers(other), (a, b) => string.Equals(a, b, StringComparison.Ordinal) ? true : sameHost(a, b)).ToList();
        return answers.Contains(true) ? place : answers.Count == 0 || answers.Contains(null) ? StorageMatch.Unsure : StorageMatch.Different;
    }

    /// <summary>Same export, or same share and subfolder; one inside the other, or the same folder through the other protocol: a doubt.</summary>
    private static StorageMatch Place(StorageLocation mine, StorageLocation other)
    {
        if (mine.Type != other.Type)
        {
            var (nfs, cifs) = mine.Type == "nfs" ? (mine, other) : (other, mine);
            var share = cifs.Share?.Trim() ?? "";
            return (Path(nfs.Export) ?? "").Split('/').Contains(share, StringComparer.OrdinalIgnoreCase) ? StorageMatch.Unsure : StorageMatch.Different;
        }

        if (mine.Type == "nfs")
            return Path(mine.Export) is { } a && Path(other.Export) is { } b ? Nested(a, b, StringComparison.Ordinal) : StorageMatch.Unsure;
        return string.Equals(mine.Share?.Trim(), other.Share?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? Nested(Path(mine.Subdir) ?? "/", Path(other.Subdir) ?? "/", StringComparison.OrdinalIgnoreCase)
            : StorageMatch.Different;
    }

    /// <summary>Same path; one under the other, or one that ends like the other (NFSv4 root): a doubt.</summary>
    private static StorageMatch Nested(string a, string b, StringComparison comparison)
    {
        if (string.Equals(a, b, comparison))
            return StorageMatch.Same;
        var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
        return longer.StartsWith(shorter.TrimEnd('/') + "/", comparison) || longer.EndsWith(shorter, comparison) ? StorageMatch.Unsure : StorageMatch.Different;
    }

    /// <summary>Servers of a storage, as written: name or address, in lower case, without the port ("monhost" may list several).</summary>
    public static IReadOnlyList<string> Servers(StorageLocation storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return
        [
            .. new[] { storage.Server, storage.Server2, storage.MonHost }.OfType<string>()
                .SelectMany(s => s.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Select(Host).Where(h => h.Length > 0).Distinct(StringComparer.Ordinal)
        ];
    }

    private static string Host(string value)
    {
        var host = value.ToLowerInvariant();
        if (host.StartsWith('['))
            return host[1..].Split(']')[0];
        // "10.0.0.1:6789": the port is left out; several ":" are an IPv6 address.
        return (host.Count(c => c == ':') == 1 ? host.Split(':')[0] : host).TrimEnd('.');
    }

    /// <summary>Path without trailing "/", always with a leading "/"; null if it is empty.</summary>
    private static string? Path(string? value) => value?.Trim() is { Length: > 0 } path ? "/" + path.Trim('/') : null;
}
