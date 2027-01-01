namespace Entities.Models;

/// <summary>Where a Proxmox storage keeps its files, as its configuration (GET /storage) says it.</summary>
public sealed record StorageLocation
{
    public string? Type { get; init; }

    /// <summary>NFS, CIFS and GlusterFS: name or address of the server.</summary>
    public string? Server { get; init; }

    /// <summary>GlusterFS: second server of the same volume.</summary>
    public string? Server2 { get; init; }

    public string? Export { get; init; }
    public string? Share { get; init; }
    public string? Subdir { get; init; }

    /// <summary>GlusterFS volume.</summary>
    public string? Volume { get; init; }

    /// <summary>CephFS of another cluster: its monitors; absent: the Ceph of the cluster itself.</summary>
    public string? MonHost { get; init; }

    public string? FsName { get; init; }

    /// <summary>Folder of a "dir" storage.</summary>
    public string? Path { get; init; }

    /// <summary>"shared" option: the administrator says that every node sees the same files.</summary>
    public bool Shared { get; init; }
}

/// <summary>Do two storages hold the same files? <see cref="Unsure" />: nothing says it, nothing rules it out.</summary>
public enum StorageMatch
{
    Different,
    Unsure,
    Same
}
