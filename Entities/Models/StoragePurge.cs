namespace Entities.Models;

/// <summary>
///     "Prune according to the rule" of a storage (Storage tab of the datacenter): the Proxmox dry run
///     (GET …/prunebackups), counted, before any deletion.
/// </summary>
public sealed record StoragePurgePreviewDto
{
    public required string Storage { get; init; }

    /// <summary>"prune-backups" rule of the storage, as Proxmox keeps it (empty: none, everything is kept).</summary>
    public string Rule { get; init; } = "";

    /// <summary>The rule in plain words ("keep last 3, 7 daily").</summary>
    public string RuleText { get; init; } = "";

    /// <summary>Nodes read (one for a shared storage, each one for a local storage).</summary>
    public IReadOnlyList<string> Nodes { get; init; } = [];

    public int BackupCount { get; init; }
    public long BackupBytes { get; init; }
    public int RemoveCount { get; init; }
    public long RemoveBytes { get; init; }

    /// <summary>Protected backups, always kept.</summary>
    public int ProtectedCount { get; init; }

    /// <summary>VMs that lose backups, those losing the most first.</summary>
    public IReadOnlyList<StoragePurgeVmDto> Vms { get; init; } = [];

    /// <summary>Reason that prevents the prune (no rule, nothing to delete…); null: the prune can start.</summary>
    public string? Refusal { get; init; }

    /// <summary>The backups the rule removes, one by one: only these can be deleted by the prune started from this preview.</summary>
    public IReadOnlyList<StoragePurgeVolumeDto> RemoveVolumes { get; init; } = [];

    /// <summary>Identifier of this preview, kept on the server side with <see cref="RemoveVolumes" /> (null: nothing to prune).</summary>
    public string? PreviewId { get; init; }
}

/// <summary>A VM in the prune preview.</summary>
public sealed record StoragePurgeVmDto
{
    public int VmId { get; init; }
    public string? Name { get; init; }
    public int RemoveCount { get; init; }
    public long RemoveBytes { get; init; }
    public int ProtectedCount { get; init; }
}

/// <summary>A backup the prune removes: node that reads it (local storage: each its own) and volid.</summary>
public sealed record StoragePurgeVolumeDto(string Node, string VolId);

/// <summary>
///     Confirmed prune: the storage name retyped and the preview shown (<see cref="StoragePurgePreviewDto.PreviewId" />, kept on the server side with
///     the backups it showed): the prune only deletes those, if still removed by the rule, never another one. Without a preview: refused.
/// </summary>
public sealed record StoragePurgeRequest
{
    public string Confirm { get; init; } = "";

    /// <summary>Preview shown (identifier returned by the preview); required.</summary>
    public string? PreviewId { get; init; }
}
