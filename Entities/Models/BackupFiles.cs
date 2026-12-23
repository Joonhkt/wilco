namespace Entities.Models;

/// <summary>
///     Kind of an item in a browsed backup (Proxmox: file-restore/list, "type" field): disk or archive, partition (or LVM
///     volume, ZFS pool), folder, file, link, other (device, socket: neither opened nor downloaded).
/// </summary>
public enum BackupFileKind
{
    Disk,
    Partition,
    Directory,
    File,
    Link,
    Other
}

/// <summary>Limits of the search in a browsed backup (screen field and API).</summary>
public static class BackupFileLimits
{
    /// <summary>Maximum length of the search.</summary>
    public const int MaxQueryLength = 200;
}

/// <summary>An item of a folder in a backup: its path in the backup ("/drive-scsi0.img.fidx/part/2/inetpub"), its size, its date.</summary>
public sealed record BackupFileEntry
{
    public required string Path { get; init; }
    public required string Name { get; init; }
    public BackupFileKind Kind { get; init; }

    /// <summary>Size in bytes (null: not given, folder).</summary>
    public long? Size { get; init; }

    public DateTimeOffset? Modified { get; init; }
}

/// <summary>Content of a folder in a backup (the root: its disks).</summary>
public sealed record BackupFileListDto
{
    public required string Path { get; init; }
    public IReadOnlyList<BackupFileEntry> Entries { get; init; } = [];
}

/// <summary>Results of a search in the open folder and its subfolders; <see cref="Truncated" />: cap reached (folders read or results).</summary>
public sealed record BackupFileSearchDto
{
    public IReadOnlyList<BackupFileEntry> Results { get; init; } = [];
    public bool Truncated { get; init; }
}

/// <summary>
///     "The file already exists in the VM": alongside (".restauré" copy, the current one does not move) or in its place (the current one
///     copied to ".avant").
/// </summary>
public enum BackupFileRestoreMode
{
    Beside,
    Replace
}

/// <summary>Restore a file from a backup into the VM, through the guest agent (60 KB at most).</summary>
public sealed record BackupFileRestoreRequest
{
    public required string Volume { get; init; }
    public required string Path { get; init; }

    /// <summary>Folder of the VM where to put it back ("C:\inetpub\wwwroot\", "/etc/nginx").</summary>
    public required string TargetDirectory { get; init; }

    public BackupFileRestoreMode Mode { get; init; } = BackupFileRestoreMode.Beside;
}

/// <summary>File put back in the VM: where it is written, the current one kept ("in its place"), read back and compared.</summary>
public sealed record BackupFileRestoreResult
{
    public required string WrittenPath { get; init; }

    /// <summary>"Instead": copy of the old file (".avant"); null if there was none.</summary>
    public string? KeptPath { get; init; }

    public long Size { get; init; }

    /// <summary>Read back by the agent after writing, identical to the file in the backup.</summary>
    public bool Verified { get; init; }

    public string? OperationNumber { get; init; }
}
