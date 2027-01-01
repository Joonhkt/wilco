using Entities.Models;

namespace Entities.Services;

/// <summary>
///     What a restore over a container would erase (pure core, tested): Proxmox deletes every volume of the container, then only puts back
///     what the backup holds. A mount point without <c>backup=1</c> comes back empty, an unused volume does not come back.
/// </summary>
public static class ContainerRestoreRules
{
    /// <summary>Volumes of the container missing from the backup, named with their path in the container; empty: nothing is lost.</summary>
    /// <param name="current">Configuration of the container today.</param>
    /// <param name="backup">Configuration kept in the backup (vzdump/extractconfig text); null: unreadable, only the container is judged.</param>
    public static IReadOnlyList<string> Lost(IReadOnlyDictionary<string, string> current, string? backup)
    {
        ArgumentNullException.ThrowIfNull(current);
        var excluded = BackupExclusionRules.ExcludedDisks(GuestType.Lxc, current).ToHashSet(StringComparer.Ordinal);
        var saved = backup is null ? null : SavedPaths(backup);
        return
        [
            .. current.Where(kv => IsUnused(kv.Key) || excluded.Contains(kv.Key) || (saved is not null && IsVolumeMount(kv.Key, kv.Value) && !saved.Contains(MountPath(kv.Value))))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key} ({(IsUnused(kv.Key) ? kv.Value.Split(',')[0] : MountPath(kv.Value))})")
        ];
    }

    private static HashSet<string> SavedPaths(string backup)
    {
        var config = BackupConfigLines.Head(backup).Where(l => !l.StartsWith('#')).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.Ordinal);
        var excluded = BackupExclusionRules.ExcludedDisks(GuestType.Lxc, config).ToHashSet(StringComparer.Ordinal);
        return [.. config.Where(kv => IsVolumeMount(kv.Key, kv.Value) && !excluded.Contains(kv.Key)).Select(kv => MountPath(kv.Value))];
    }

    private static bool IsUnused(string key) => Numbered(key, "unused");

    // A host folder (bind) is not a volume: the restore does not erase it.
    private static bool IsVolumeMount(string key, string value) => Numbered(key, "mp") && !value.StartsWith('/') && value.Split(',')[0].Contains(':', StringComparison.Ordinal);

    private static bool Numbered(string key, string prefix) => key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.Ordinal) && key[prefix.Length..].All(char.IsAsciiDigit);

    private static string MountPath(string value) =>
        value.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("mp=", StringComparison.Ordinal))?[3..].TrimEnd('/') ?? value.Split(',')[0];
}
