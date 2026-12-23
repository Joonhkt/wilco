namespace Entities.Services;

/// <summary>Configuration of a backup (vzdump/extractconfig text): its lines before the snapshots.</summary>
public static class BackupConfigLines
{
    /// <summary>Lines without surrounding spaces, up to the first "[name]" section (not included).</summary>
    public static IEnumerable<string> Head(string? config) =>
        (config ?? "").Split('\n').Select(l => l.Trim()).TakeWhile(l => !l.StartsWith('['));
}
