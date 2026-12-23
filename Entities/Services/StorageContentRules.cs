using Entities.Models;

namespace Entities.Services;

/// <summary>Contents accepted by a Proxmox storage ("images,rootdir,iso…", comma-separated).</summary>
public static class StorageContentRules
{
    /// <summary>True if the storage accepts this content ("images", "iso", "backup"…), exact word.</summary>
    public static bool Accepts(this StorageSummary storage, string content) =>
        storage.Content.Split(',', StringSplitOptions.TrimEntries).Contains(content, StringComparer.Ordinal);
}
